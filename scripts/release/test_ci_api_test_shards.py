"""Pure protocol checks. Never starts an API/testhost or touches PostgreSQL."""
import copy
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch, Mock
import xml.etree.ElementTree as ET

import api_test_shards as shards


def discoveries():
    xunit, vstest = [], []
    for i in range(8):
        x = dict(id=f"x{i}", collection=f"collection{i // 2}", className=f"C{i // 2}", method="Theory",
                 display=f"C{i // 2}.Theory(value: {i})", kind="Xunit.Sdk.XunitTestCase", skip=None,
                 caseIsolatable=True)
        v = dict(id=f"v{i}", xunitId=x["id"], className=x["className"], method=x["method"], display=x["display"],
                 fqn=x["className"] + "." + x["method"])
        xunit.append(x)
        vstest.append(v)
    return xunit, vstest


class ProtocolTests(unittest.TestCase):
    def test_dotnet_heap_budget_stays_below_process_group_rss_limit(self):
        self.assertEqual(5 * 1024 ** 3 // 2, shards.DOTNET_GC_HEAP_HARD_LIMIT)
        self.assertEqual("0xa0000000", shards.DOTNET_GC_HEAP_HARD_LIMIT_ENV)
        self.assertLess(shards.DOTNET_GC_HEAP_HARD_LIMIT, shards.RSS_LIMIT)
        environment = shards.dotnet_process_environment({"KEEP": "value"}, Path("/dotnet"))
        self.assertEqual("/dotnet", environment["DOTNET_ROOT"])
        self.assertEqual("0xa0000000", environment["DOTNET_GCHeapHardLimit"])
        self.assertEqual("value", environment["KEEP"])

    def test_vstest_helper_serializes_xunit_collections_within_the_rss_bound(self):
        helper = Path(__file__).with_name("api-test-shards") / "VsDiscover.cs"
        source = helper.read_text(encoding="utf-8")
        self.assertIn("<MaxCpuCount>1</MaxCpuCount>", source)
        self.assertIn("<ParallelizeTestCollections>false</ParallelizeTestCollections>", source)

    def test_exact_rows_and_fixture_groups_deterministic(self):
        x, v = discoveries()
        rows = shards.inventory(x, v)
        for row in x:
            row["collection"] += "-another-process"
        self.assertEqual(rows, shards.inventory(list(reversed(x)), list(reversed(v))))
        assignments = shards.partition(rows)
        self.assertEqual(sorted(i for a in assignments for i in a), sorted(r["id"] for r in rows))
        for assignment in assignments:
            self.assertEqual(len({r["collection"] for r in rows if r["id"] in assignment}),
                             shards.MAX_COLLECTIONS)
        for collection in {r["collection"] for r in rows}:
            ids = {r["id"] for r in rows if r["collection"] == collection}
            self.assertEqual(sum(ids.issubset(a) for a in map(set, assignments)), 1)

    def test_fail_closed_discovery_variants(self):
        mutations = [lambda x, v: x.clear(), lambda x, v: v.pop(), lambda x, v: x.append(x[0]),
                     lambda x, v: v.append(v[0]), lambda x, v: x[0].update(kind="Xunit.Sdk.XunitTheoryTestCase"),
                     lambda x, v: x[0].update(skip="skip"), lambda x, v: v[0].update(display="wrong"),
                     lambda x, v: x[0].update(caseIsolatable=None),
                     lambda x, v: v[0].update(xunitId="unknown"), lambda x, v: x[0].update(collection="")]
        for mutate in mutations:
            with self.subTest(mutation=mutate):
                x, v = discoveries()
                mutate(x, v)
                with self.assertRaises(ValueError):
                    shards.inventory(x, v)

    def test_oversized_collection_never_split(self):
        with self.assertRaises(ValueError):
            shards.partition([{"id": str(i), "collection": "one"} for i in range(shards.MAX_ROWS + 1)])
        rows = [{"id": str(i), "collection": str(i // 7)} for i in range(35)]
        assignments = shards.partition(rows)
        self.assertEqual([len(s) for s in assignments], [7, 7, 7, 7, 7])
        self.assertEqual([len(s) for s in shards.partition([{"id": str(i), "collection": str(i)} for i in range(5)])], [1, 1, 1, 1, 1])
        with self.assertRaises(ValueError):
            shards.partition([])

    def test_measured_memory_sensitive_collections_are_isolated_without_losing_cases(self):
        api = "AuditSphereOps.Api.Tests."
        rows = [
            {"id": "ordinary1", "collection": "a", "className": "Ordinary"},
            {"id": "accounting", "collection": "b", "className": api + "AccountingAnalysisReviewApiTests"},
            {"id": "fixturePeer", "collection": "b", "className": "FixturePeer"},
            {"id": "ordinary2", "collection": "c", "className": "Ordinary2"},
            {"id": "ledger", "collection": "d", "className": api + "GeneralLedgerCompletenessApiTests"},
            {"id": "migration", "collection": "e", "className": api + "GeneralLedgerCompletenessMigrationApiTests"},
            {"id": "statement", "collection": "f", "className": api + "StatementReviewApiTests"},
            {"id": "variance", "collection": "g", "className": api + "CompletionVarianceCommandsApiTests"},
            {"id": "budget", "collection": "h", "className": api + "BudgetApprovalReviewApiTests"},
            {"id": "workpaper", "collection": "i", "className": api + "WorkpaperCommandReceiptApiTests"},
            {"id": "pbc", "collection": "j", "className": api + "PbcHttpTests"},
        ]
        expected = [["ordinary1"], ["ordinary2"], ["accounting", "fixturePeer"], ["ledger"], ["migration"],
                    ["statement"], ["variance"], ["budget"], ["workpaper"], ["pbc"]]
        self.assertEqual(expected, shards.partition(rows))
        self.assertEqual(expected, shards.partition(list(reversed(rows))))
        self.assertEqual(sorted(r["id"] for r in rows), sorted(x for group in expected for x in group))

    def test_verified_heavy_cases_get_fresh_processes_without_splitting_fixtures(self):
        rows = [dict(id=f"case-{i:02}", collection=f"collection-{case[0]}", className=case[0],
                     method=case[1], display=case[2], caseIsolatable=True)
                for i, case in enumerate(sorted(shards.ISOLATED_API_CASES))]
        assignments = shards.partition(rows)
        self.assertEqual(len(shards.ISOLATED_API_CASES), len(assignments))
        self.assertTrue(all(len(assignment) == 1 for assignment in assignments))
        self.assertEqual(sorted(row["id"] for row in rows), sorted(case for assignment in assignments for case in assignment))

        with self.assertRaisesRegex(ValueError, "inventory changed"):
            shards.partition(rows[:-1])
        with self.assertRaisesRegex(ValueError, "inventory changed"):
            shards.partition([], require_case_inventory=True)
        with self.assertRaisesRegex(ValueError, "collection fixtures"):
            shards.partition([{**row, "caseIsolatable": False} for row in rows])
        with self.assertRaisesRegex(ValueError, "includes another class"):
            shards.partition(rows + [dict(id="peer", collection=rows[0]["collection"], className="FixturePeer",
                                          method="Shared", display="FixturePeer.Shared", caseIsolatable=True)])

    def test_dotnet11_memory_stop_collections_stay_intact_and_separate(self):
        api = "AuditSphereOps.Api.Tests."
        classes = (
            "DirectoryContinuationTests", "StandaloneApiHostTests", "GraphDirectoryReaderTests",
            "TenantOperationsApiTests", "RequestCorrelationTests",
            "AccountingPreparationCreationApiTests", "AdjustmentPlanReviewApiTests",
            "AdministrationAccessInvitationApiTests", "AngularRoutingContractTests",
            "TenantConsentRedirectTests", "UiContractTests",
        )
        rows = [{"id": "ordinary", "collection": "ordinary", "className": "Ordinary"}]
        expected = [["ordinary"]]
        for i, class_name in enumerate(classes):
            key = f"fixture-{i:02d}"
            rows.extend([
                {"id": key, "collection": key, "className": api + class_name},
                {"id": key + "-peer", "collection": key, "className": "OtherFixtureMember"},
            ])
            expected.append([key, key + "-peer"])
        self.assertEqual(expected, shards.partition(rows))
        self.assertEqual(expected, shards.partition(list(reversed(rows))))
        self.assertEqual(3 * 1024 ** 3, shards.RSS_LIMIT)

    def test_trx_and_runner_reconciliation_fail_closed(self):
        rows = shards.inventory(*discoveries())[:2]
        ids = [r["id"] for r in rows]
        namespace = shards.NS["t"]
        def element(parent, tag, **attrs):
            return ET.SubElement(parent, "{" + namespace + "}" + tag, attrs)
        root = ET.Element("{" + namespace + "}TestRun")
        results = element(root, "Results")
        definitions = element(root, "TestDefinitions")
        entries = element(root, "TestEntries")
        for row in rows:
            element(results, "UnitTestResult", testId=row["id"], testName=row["display"], outcome="Passed", executionId=row["id"])
            definition = element(definitions, "UnitTest", id=row["id"], name=row["display"])
            element(definition, "Execution", id=row["id"])
            element(definition, "TestMethod", className=row["className"], name=row["method"])
            element(entries, "TestEntry", testId=row["id"], executionId=row["id"])
        summary = element(root, "ResultSummary", outcome="Completed")
        element(summary, "Counters", total="2", executed="2", passed="2", failed="0", notExecuted="0")
        events = dict(complete=True, errors=[], total=2, results=[dict(id=i, outcome="Passed") for i in ids])
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "results.trx"
            def check(tree, event):
                ET.ElementTree(tree).write(path)
                path.with_name("events.json").write_text(json.dumps(event))
                shards.reconcile(path, ids, rows)
            check(root, events)
            mutations = [lambda r, e: e.update(complete=False), lambda r, e: e["errors"].append("crash"),
                         lambda r, e: e["results"].pop(), lambda r, e: e["results"][0].update(outcome="Skipped"),
                         lambda r, e: r[0][0].set("outcome", "Failed"), lambda r, e: r[0].remove(r[0][0]),
                         lambda r, e: r[0].append(copy.deepcopy(r[0][0])), lambda r, e: r[0][0].set("testId", "unexpected"),
                         lambda r, e: r[1][0][1].set("name", "wrong"), lambda r, e: r[3].set("outcome", "Aborted"),
                         lambda r, e: r[3][0].set("notExecuted", "1"), lambda r, e: r[1].remove(r[1][0]),
                         lambda r, e: r[0][0].attrib.pop("executionId"), lambda r, e: r[0][0].set("executionId", "v1"),
                         lambda r, e: r[2].remove(r[2][0]), lambda r, e: r.append(copy.deepcopy(r[3])),
                         lambda r, e: r[3].append(copy.deepcopy(r[3][0])), lambda r, e: e.update(complete="true"),
                         lambda r, e: e.update(total=True)]
            for mutate in mutations:
                with self.subTest(mutation=mutate):
                    tree, event = copy.deepcopy(root), copy.deepcopy(events)
                    mutate(tree, event)
                    with self.assertRaises(ValueError):
                        check(tree, event)

    def test_proc_group_entry_ignores_name_and_other_groups(self):
        suffix = " ".join(["S", "1", "42"] + ["0"] * 18 + ["123", "0"])
        entry = "42 (name with ) and spaces) " + suffix
        self.assertEqual((503808, True), shards.process_group_entry(entry, 42, 4096))
        self.assertIsNone(shards.process_group_entry(entry, 43, 4096))
        zombie = entry.replace(") S ", ") Z ")
        self.assertEqual((503808, False), shards.process_group_entry(zombie, 42, 4096))

    def test_owned_cleanup_on_success_timeout_rss_and_signal(self):
        for branch in ("success", "timeout", "rss", "signal", "proc-error", "drain-error"):
            with self.subTest(branch=branch), tempfile.TemporaryDirectory() as folder:
                process = Mock(pid=1234, returncode=0)
                process.poll.side_effect = [0] if branch == "success" else [None, 0]
                state = [(0, []), (0, [])]
                if branch == "rss":
                    state = [(shards.RSS_LIMIT + 1, [1234]), (0, [])]
                if branch == "signal":
                    state = [InterruptedError("Signal 15"), (0, [])]
                def sample_state(pgid, sample=None):
                    outcome = state.pop(0)
                    if isinstance(outcome, Exception):
                        raise outcome
                    if branch == "rss" and sample is not None:
                        sample.extend({"pid": 1234 + i, "rssBytes": 1 if i else shards.RSS_LIMIT - 8,
                                       "leader": i == 0} for i in range(10))
                    return outcome
                if branch == "proc-error":
                    state = [PermissionError("proc"), (0, [])]
                if branch == "drain-error":
                    state = [(0, []), PermissionError("drain")]
                with patch.object(shards.Path, "exists", return_value=True), patch.object(shards.subprocess, "Popen", return_value=process), \
                     patch.object(shards, "group_state", side_effect=sample_state), patch.object(shards.os, "killpg") as kill, \
                     patch.object(shards.time, "sleep"), patch.object(shards.signal, "signal"):
                    log = Path(folder) / "command.log"
                    if branch == "success":
                        shards.bounded(["fake"], log, 1, {})
                    else:
                        with self.assertRaises((ValueError, InterruptedError, PermissionError)):
                            shards.bounded(["fake"], log, -1 if branch == "timeout" else 1, {})
                    kill.assert_called_once_with(1234, shards.signal.SIGKILL)
                    evidence = json.loads(log.with_suffix(".exit.json").read_text())
                    self.assertEqual(evidence["groupDrained"], branch != "drain-error")
                    if branch == "rss":
                        sample = evidence["memoryBreakdown"]
                        self.assertEqual(10, sample["processCount"])
                        self.assertEqual(8, len(sample["topProcesses"]))
                        self.assertEqual({"pid": 1234, "rssBytes": shards.RSS_LIMIT - 8, "leader": True},
                                         sample["topProcesses"][0])
                    else:
                        self.assertNotIn("memoryBreakdown", evidence)


if __name__ == "__main__":
    unittest.main()
