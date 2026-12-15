"""Pure protocol checks. Never starts an API/testhost or touches PostgreSQL."""
import copy
import json
from pathlib import Path
import shutil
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
    def test_dotnet_gc_heap_hard_limit_remains_configured(self):
        self.assertEqual(5 * 1024 ** 3 // 2, shards.DOTNET_GC_HEAP_HARD_LIMIT)
        self.assertEqual("0xa0000000", shards.DOTNET_GC_HEAP_HARD_LIMIT_ENV)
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
        self.assertTrue({
            "AuditSphereOps.Api.Tests.AnalyticalPreparationApiTests.PeriodScopeAndClosedOrRevokedSessionsFailClosed",
            "AuditSphereOps.Api.Tests.AnalyticalPreparationApiTests.ReviewedAnalyticalPreparationIsScopedIdempotentAndKeepsIndependentReviewWritable",
            "AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests.DisabledExperienceDoesNotExposePrerequisiteOrReceiptRoutes",
            "AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests.ApplicabilityBoundaryPreservesExactInt64CookieCsrfScopeAndMandatoryTaskProtection",
            "AuditSphereOps.Api.Tests.WorkflowEvidenceApiTests.EvidenceChangesRequireCookieCsrfManagerScopeAndCurrentRevisionAndRecoverOnlyTheOwnersReceipt",
        }.issubset({case[2] for case in shards.ISOLATED_API_CASES}))
        self.assertEqual({
            "AuditSphereOps.Api.Tests.RemeasurementApiTests.ExactScope_ExpiredWiderGrant_GuessedIds_AndEpochRevocation_DoNotDiscloseInputs",
            "AuditSphereOps.Api.Tests.RemeasurementApiTests.ReviewedPreparation_IsExact_Idempotent_AndRequiresIndependentCurrentApproval",
            "AuditSphereOps.Api.Tests.RemeasurementApiTests.HistoricalMissingGlLineage_IsReadable_WithoutInventingApprovalEligibility",
            "AuditSphereOps.Api.Tests.RemeasurementApiTests.SourceChanges_InvalidateReviewedPreparation_AndPersistStaleApprovalOutcome",
        }, {case[2] for case in shards.ISOLATED_API_CASES
            if case[0] == "AuditSphereOps.Api.Tests.RemeasurementApiTests"})
        self.assertEqual({
            "AuditSphereOps.Api.Tests.MappingApprovalApiTests.ChangedSourceGenerationTaxonomyChartAndClosedBookRefuseTheReviewedSnapshot",
            "AuditSphereOps.Api.Tests.MappingApprovalApiTests.SelfReviewHiddenScopeNullAssentAndRevocationFailClosed",
            "AuditSphereOps.Api.Tests.MappingApprovalApiTests.LateEpochChangeRollsBackApprovalAndInputGeneration",
            "AuditSphereOps.Api.Tests.MappingApprovalApiTests.UnsealedSourceCannotBecomeAnApprovedMapping",
            "AuditSphereOps.Api.Tests.MappingApprovalApiTests.ImmutableAllocationUpdatesAreRefusedAndNewInvalidSplitsStaleTheReview",
            "AuditSphereOps.Api.Tests.MappingApprovalApiTests.FreshIndependentReviewSerializesConcurrentApprovalAndPreservesAllocations",
        }, {case[2] for case in shards.ISOLATED_API_CASES
            if case[0] == "AuditSphereOps.Api.Tests.MappingApprovalApiTests"})
        self.assertEqual({
            "AuditSphereOps.Api.Tests.ValuationPreparationApiTests.MissingUnsupportedStaleClosedAndRevokedInputsNeverCreateValuations",
            "AuditSphereOps.Api.Tests.ValuationPreparationApiTests.SourceOnlyReconciliationBlocksValuationPreparationForBothMethods",
            "AuditSphereOps.Api.Tests.ValuationPreparationApiTests.CurrentPreparationSchemaCannotBeDowngradedAndSourceRemainsUnchanged",
        }, {case[2] for case in shards.ISOLATED_API_CASES
            if case[0] == "AuditSphereOps.Api.Tests.ValuationPreparationApiTests"})
        rows = [dict(id=f"case-{i:02}", collection=f"collection-{case[0]}", className=case[0],
                     method=case[1], display=case[2], caseIsolatable=True)
                for i, case in enumerate(sorted(shards.ISOLATED_API_CASES))]
        assignments = shards.partition(rows)
        self.assertEqual(len(shards.ISOLATED_API_CASES), len(assignments))
        self.assertTrue(all(len(assignment) == 1 for assignment in assignments))
        self.assertEqual(sorted(row["id"] for row in rows), sorted(case for assignment in assignments for case in assignment))
        warmup_case = next(case for case in shards.ISOLATED_API_CASES
                           if case[0] == "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests")
        warmup_id = next(row["id"] for row in rows if row["display"] == warmup_case[2])
        self.assertEqual(1, sum(assignment.count(warmup_id) for assignment in assignments))

        with self.assertRaisesRegex(ValueError, "inventory changed"):
            shards.partition(rows[:-1])
        with self.assertRaisesRegex(ValueError, "inventory changed"):
            shards.partition([], require_case_inventory=True)
        with self.assertRaisesRegex(ValueError, "collection fixtures"):
            shards.partition([{**row, "caseIsolatable": False} for row in rows])
        with self.assertRaisesRegex(ValueError, "includes another class"):
            shards.partition(rows + [dict(id="peer", collection=rows[0]["collection"], className="FixturePeer",
                                          method="Shared", display="FixturePeer.Shared", caseIsolatable=True)])

    def test_memory_sensitive_collections_stay_intact_and_separate(self):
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

    def test_api_rss_threshold_is_warning_only_and_template_warmup_stays_hard_capped(self):
        self.assertEqual(3 * 1024 ** 3, shards.RSS_LIMIT)
        self.assertEqual("warning-only", shards.API_TEST_SHARD_RSS_POLICY)
        self.assertEqual(3 * 1024 ** 3, shards.API_TEMPLATE_WARMUP_RSS_LIMIT)
        self.assertEqual(9 * 1024 ** 3, shards.API_TEMPLATE_WARMUP_MIN_AVAILABLE)
        self.assertEqual(1, sum(case[0] == "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests"
                                for case in shards.ISOLATED_API_CASES))
        self.assertIn((
            "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests",
            "CompleteMigrationTemplateClonesAllAppliedMigrations",
            "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests.CompleteMigrationTemplateClonesAllAppliedMigrations",
        ), shards.ISOLATED_API_CASES)

    def test_template_setup_evidence_is_separate_from_exact_test_assignment(self):
        identity = (
            "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests",
            "CompleteMigrationTemplateClonesAllAppliedMigrations",
            "AuditSphereOps.Api.Tests.ApiTestDatabaseTemplateWarmupTests.CompleteMigrationTemplateClonesAllAppliedMigrations",
        )
        row = dict(id="template-test-id", className=identity[0], method=identity[1], display=identity[2],
                   fqn=identity[0] + "." + identity[1], xunitId="template-xunit-id",
                   caseIsolatable=True, collection="template-collection")
        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder) / "api-shards"
            output.mkdir()

            def make_evidence(group):
                artifact = "template-warmup-all" if group is None else f"template-warmup-group-{group}"
                directory = output / artifact
                directory.mkdir()
                setup = {"status": "PASSED", "migrationCount": 1, "migrationSetSha256": "a" * 64}
                setup_path = directory / "setup.json"
                shards.write(setup_path, setup)
                peak = 2 * 1024 ** 3
                exit_evidence = {"exit": 0, "reason": None, "groupDrained": True,
                                 "rssLimitBytes": shards.API_TEMPLATE_WARMUP_RSS_LIMIT,
                                 "processGroup": 123,
                                 "rssEnforced": True,
                                 "peakRssBytes": peak}
                shards.write(output / (artifact + ".exit.json"), exit_evidence)
                return {
                    "artifact": artifact,
                    "regressionTestId": row["id"],
                    "runnerGroup": group,
                    "seconds": 2.5,
                    "peakRssBytes": peak,
                    "rssLimitBytes": shards.API_TEMPLATE_WARMUP_RSS_LIMIT,
                    "groupDrained": True,
                    "migrationCount": setup["migrationCount"],
                    "migrationSetSha256": setup["migrationSetSha256"],
                    "setupSha256": shards.digest(setup_path),
                }

            first_group = make_evidence(0)
            second_group = make_evidence(1)
            standalone = make_evidence(None)
            self.assertEqual(set(), shards.validate_template_warmups(output, [first_group], [row], group=0))
            self.assertEqual(set(), shards.validate_template_warmups(
                output, [first_group, second_group], [row]))
            self.assertEqual(set(), shards.validate_template_warmups(output, [standalone], [row]))

            with self.assertRaisesRegex(ValueError, "Incomplete PostgreSQL template warmup evidence"):
                shards.validate_template_warmups(output, [first_group], [row])
            stale_digest = copy.deepcopy(second_group)
            stale_digest["setupSha256"] = "0" * 64
            with self.assertRaisesRegex(ValueError, "setup result/digest differs"):
                shards.validate_template_warmups(output, [first_group, stale_digest], [row])

            # Exercise canonical reconciliation with a separately assigned test result.
            for group in (0, 1):
                shutil.rmtree(output / f"template-warmup-group-{group}")
                (output / f"template-warmup-group-{group}.exit.json").unlink()
            (output / "shard-000").mkdir()
            shard = output / "shard-000"
            shards.write(shard / "ids.json", [row["id"]])
            namespace = shards.NS["t"]
            def element(parent, tag, **attributes):
                return ET.SubElement(parent, "{" + namespace + "}" + tag, attributes)
            root = ET.Element("{" + namespace + "}TestRun")
            results = element(root, "Results")
            definitions = element(root, "TestDefinitions")
            entries = element(root, "TestEntries")
            execution_id = "execution-test"
            element(results, "UnitTestResult", testId=row["id"], testName=row["display"],
                    outcome="Passed", executionId=execution_id)
            definition = element(definitions, "UnitTest", id=row["id"], name=row["display"])
            element(definition, "Execution", id=execution_id)
            element(definition, "TestMethod", className=row["className"], name=row["method"])
            element(entries, "TestEntry", testId=row["id"], executionId=execution_id)
            summary = element(root, "ResultSummary", outcome="Completed")
            element(summary, "Counters", total="1", executed="1", passed="1")
            ET.ElementTree(root).write(shard / "results.trx", encoding="utf-8", xml_declaration=True)
            shards.write(shard / "events.json", {"complete": True, "errors": [], "total": 1,
                                                  "results": [{"id": row["id"], "outcome": "Passed"}]})
            shard_trx = shard / "results.trx"
            shard_events = shard / "events.json"
            shard_peak = 2 * 1024 ** 2
            shards.write(output / "shard-000.exit.json", {
                "exit": 0, "reason": None, "groupDrained": True,
                "peakRssBytes": shard_peak, "rssLimitBytes": shards.RSS_LIMIT,
                "processGroup": 123, "rssPolicy": shards.API_TEST_SHARD_RSS_POLICY, "rssEnforced": False,
                "rssThresholdExceeded": False,
                "memoryBreakdown": {"processCount": 1,
                                    "topProcesses": [{"pid": 123, "rssBytes": shard_peak, "leader": True}]},
                "seconds": 1.5,
            })
            source_sha = "a" * 40
            source = {
                "schemaVersion": 1, "repository": "nirzaf/AuditSphere", "resolvedCommit": source_sha,
                "runId": 77, "runAttempt": 1,
                "artifactName": f"release-verification-test-build-{source_sha}-77-api",
                "project": "tests/AuditSphereOps.Api.Tests/AuditSphereOps.Api.Tests.csproj",
                "assembly": "AuditSphereOps.Api.Tests", "configuration": "Release",
                "targetFramework": "net11.0", "operatingSystem": "Linux", "dotnetSdk": "11.0.101",
            }
            shards.write(output / "source.json", source)
            shards.write(output / "inventory.json", [row])
            assignments = [[row["id"]]]
            shards.write(output / "assignments.json", assignments)
            shards.write(output / "xunit.json", {})
            shards.write(output / "vstest.json", {})
            binary_hashes = {
                "AuditSphereOps.Api.Tests" + suffix: "b" * 64
                for suffix in (".dll", ".pdb", ".deps.json", ".runtimeconfig.json")
            }
            binary_hashes["xunit.runner.json"] = "c" * 64
            binary_manifest = output / "binary-hashes.json"
            shards.write(binary_manifest, binary_hashes)
            helper_directory = output / "helper-source"
            helper_directory.mkdir()
            helper_hashes = {}
            for name in ("Discover.cs", "VsDiscover.cs"):
                helper = helper_directory / name
                helper.write_text(name, encoding="utf-8")
                helper_hashes[name] = shards.digest(helper)
            supervisor_directory = output / "supervisor-checks"
            supervisor_directory.mkdir()
            for name, reason in (("deadline", "Deadline"), ("cancel", "Synthetic cancellation"),
                                 ("leader-exit", None)):
                shards.write(supervisor_directory / f"{name}.exit.json", {
                    "exit": 1 if reason else 0, "reason": reason,
                    "groupDrained": True, "seconds": 0.1,
                })
            coverage = {
                "status": "PASSED", "source": source_sha, "sdk": "11.0.101",
                "targetFramework": "net11.0",
                "discovered": 1, "collections": 1, "concurrency": 1,
                "maxRowsPerShard": shards.MAX_ROWS,
                "maxCollectionsPerShard": shards.MAX_COLLECTIONS,
                "rssLimitBytes": shards.RSS_LIMIT,
                "testShardRssPolicy": shards.API_TEST_SHARD_RSS_POLICY,
                "templateWarmupRssPolicy": "enforced",
                "caseIsolatedCases": len(shards.ISOLATED_API_CASES),
                "dotnetGcHeapHardLimitBytes": shards.DOTNET_GC_HEAP_HARD_LIMIT,
                "shards": [{"index": 0, "passed": 1,
                            "trxSha256": shards.digest(shard_trx),
                            "eventsSha256": shards.digest(shard_events),
                            "peakRssBytes": shard_peak, "rssLimitBytes": shards.RSS_LIMIT,
                            "rssPolicy": shards.API_TEST_SHARD_RSS_POLICY,
                            "rssThresholdExceeded": False}],
                "templateWarmups": [standalone],
                "binaryManifestSha256": shards.digest(binary_manifest),
                "helpers": helper_hashes,
            }
            shards.write(output / "coverage.json", coverage)
            with patch.object(shards, "inventory", return_value=[row]), \
                 patch.object(shards, "partition", return_value=assignments), \
                 patch.object(shards, "reconcile"):
                self.assertEqual(1, shards.retained_count(
                    Path(folder), "nirzaf/AuditSphere", source_sha, 77, 1,
                    expected_sdk="11.0.101", expected_target_framework="net11.0"))

                # Release verification's schema-2 build manifest adds exact host-output digests.
                source.update(schemaVersion=2, hostArtifacts=[], hostOutputSha256={})
                shards.write(output / "source.json", source)
                self.assertEqual(1, shards.retained_count(
                    Path(folder), "nirzaf/AuditSphere", source_sha, 77, 1,
                    expected_sdk="11.0.101", expected_target_framework="net11.0"))

                # Crossing the API-shard threshold is retained telemetry, not a
                # test result. Full exact assignment/result reconciliation still passes.
                threshold_exit = output / "shard-000.exit.json"
                exit_evidence = json.loads(threshold_exit.read_text())
                exit_evidence.update(peakRssBytes=shards.RSS_LIMIT + 1,
                                     rssThresholdExceeded=True,
                                     memoryBreakdown={"processCount": 1,
                                                      "topProcesses": [{"pid": 123, "rssBytes": shards.RSS_LIMIT + 1,
                                                                        "leader": True}]})
                shards.write(threshold_exit, exit_evidence)
                coverage["shards"][0].update(peakRssBytes=shards.RSS_LIMIT + 1,
                                              rssThresholdExceeded=True)
                shards.write(output / "coverage.json", coverage)
                self.assertEqual(1, shards.retained_count(
                    Path(folder), "nirzaf/AuditSphere", source_sha, 77, 1,
                    expected_sdk="11.0.101", expected_target_framework="net11.0"))

                # A nonzero exit remains fatal even when its RSS crossing is telemetry-only.
                exit_evidence["exit"] = -9
                shards.write(threshold_exit, exit_evidence)
                with self.assertRaisesRegex(ValueError, "Shard execution/cleanup/resource telemetry evidence"):
                    shards.retained_count(Path(folder), "nirzaf/AuditSphere", source_sha, 77, 1,
                                          expected_sdk="11.0.101", expected_target_framework="net11.0")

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
                    rss_limit = shards.API_TEMPLATE_WARMUP_RSS_LIMIT if branch == "success" else shards.RSS_LIMIT
                    if branch == "success":
                        shards.bounded(["fake"], log, 1, {}, rss_limit=rss_limit)
                    else:
                        with self.assertRaises((ValueError, InterruptedError, PermissionError)):
                            shards.bounded(["fake"], log, -1 if branch == "timeout" else 1, {})
                    kill.assert_called_once_with(1234, shards.signal.SIGKILL)
                    evidence = json.loads(log.with_suffix(".exit.json").read_text())
                    self.assertEqual(rss_limit, evidence["rssLimitBytes"])
                    self.assertEqual(evidence["groupDrained"], branch != "drain-error")
                    self.assertTrue(evidence["rssEnforced"])
                    if branch == "rss":
                        self.assertTrue(evidence["rssThresholdExceeded"])
                        sample = evidence["memoryBreakdown"]
                        self.assertEqual(10, sample["processCount"])
                        self.assertEqual(8, len(sample["topProcesses"]))
                        self.assertEqual({"pid": 1234, "rssBytes": shards.RSS_LIMIT - 8, "leader": True},
                                         sample["topProcesses"][0])
                    if branch == "timeout":
                        self.assertEqual("Deadline", evidence["reason"])

    def test_api_test_shard_rss_threshold_warns_and_continues(self):
        with tempfile.TemporaryDirectory() as folder:
            process = Mock(pid=1234, returncode=0)
            process.poll.side_effect = [None, None, 0]
            state = [(shards.RSS_LIMIT + 1, [1234]), (shards.RSS_LIMIT, [1234]), (0, [])]

            def sample_state(pgid, sample=None):
                rss, alive = state.pop(0)
                if sample is not None and rss:
                    sample.append({"pid": 1234, "rssBytes": rss, "leader": True})
                return rss, alive

            with patch.object(shards.Path, "exists", return_value=True), \
                 patch.object(shards.subprocess, "Popen", return_value=process), \
                 patch.object(shards, "group_state", side_effect=sample_state), \
                 patch.object(shards.os, "killpg") as kill, \
                 patch.object(shards.time, "sleep"), \
                 patch.object(shards.signal, "signal"), \
                 patch("builtins.print") as warning:
                log = Path(folder) / "shard.log"
                shards.bounded(["fake"], log, 10, {}, enforce_rss=False,
                               rss_policy=shards.API_TEST_SHARD_RSS_POLICY)

            evidence = json.loads(log.with_suffix(".exit.json").read_text())
            self.assertEqual(0, evidence["exit"])
            self.assertIsNone(evidence["reason"])
            self.assertTrue(evidence["groupDrained"])
            self.assertEqual(shards.RSS_LIMIT + 1, evidence["peakRssBytes"])
            self.assertEqual(shards.API_TEST_SHARD_RSS_POLICY, evidence["rssPolicy"])
            self.assertFalse(evidence["rssEnforced"])
            self.assertTrue(evidence["rssThresholdExceeded"])
            self.assertEqual(1, evidence["memoryBreakdown"]["processCount"])
            self.assertIn("continuing with full test/result gates", log.read_text())
            warning.assert_called_once()
            kill.assert_called_once_with(1234, shards.signal.SIGKILL)

    def test_template_warmup_rss_limit_remains_enforced(self):
        with tempfile.TemporaryDirectory() as folder:
            process = Mock(pid=1234, returncode=-9)
            process.poll.side_effect = [None, 0]
            state = [(shards.API_TEMPLATE_WARMUP_RSS_LIMIT + 1, [1234]), (0, [])]
            with patch.object(shards.Path, "exists", return_value=True), \
                 patch.object(shards.subprocess, "Popen", return_value=process), \
                 patch.object(shards, "group_state", side_effect=lambda *_: state.pop(0)), \
                 patch.object(shards.os, "killpg"), patch.object(shards.time, "sleep"), \
                 patch.object(shards.signal, "signal"):
                log = Path(folder) / "warmup.log"
                with self.assertRaisesRegex(ValueError, "RSS limit"):
                    shards.bounded(["fake"], log, 10, {}, rss_limit=shards.API_TEMPLATE_WARMUP_RSS_LIMIT)
            evidence = json.loads(log.with_suffix(".exit.json").read_text())
            self.assertEqual("RSS limit", evidence["reason"])
            self.assertTrue(evidence["rssEnforced"])
            self.assertTrue(evidence["rssThresholdExceeded"])


if __name__ == "__main__":
    unittest.main()
