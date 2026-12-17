"""Browser shard coverage protocol tests; no browser or database is started."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import xml.etree.ElementTree as ET

from api_test_shards import NS, digest, inventory, write
from e2e_test_shards import DURATION_PROFILE, aggregate, assignments, load, load_duration_profile, profile_from_artifacts, SHARD_COUNT
from test_ci_api_test_shards import discoveries as base_discoveries


def discoveries():
    # Eight independent collections, each containing two cases.
    xunit, vstest = [], []
    for batch in range(2):
        xs, vs = base_discoveries()
        for x, v in zip(xs, vs):
            x = {k: (f"{batch}-{value}" if k in ("id", "collection", "className", "display") else value)
                 for k, value in x.items()}
            v = {**v, "id": f"{batch}-{v['id']}", "xunitId": x["id"],
                 "className": x["className"], "display": x["display"],
                 "fqn": x["className"] + "." + x["method"]}
            xunit.append(x)
            vstest.append(v)
    return xunit, vstest


class BrowserCoverageTests(unittest.TestCase):
    def test_balanced_stable_partition_does_not_split_collections(self):
        rows = inventory(*discoveries())
        shards = assignments(rows)
        self.assertEqual([2] * SHARD_COUNT, [len(shard) for shard in shards])
        self.assertEqual(shards, assignments(list(reversed(rows))))
        self.assertEqual(sorted(r["id"] for r in rows), sorted(i for s in shards for i in s))
        for collection in {r["collection"] for r in rows}:
            ids = {r["id"] for r in rows if r["collection"] == collection}
            self.assertEqual(1, sum(ids <= set(s) for s in shards))
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            assignments(rows[:2])
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            assignments(rows + [rows[0]])

    def test_duration_profile_requires_source_bound_measurements(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / "profile.json"
            write(path, dict(schemaVersion=1, fallbackSecondsPerTest=1,
                             secondsPerTestByClass={"Example": dict(testCount=1, seconds=1)},
                             observations=[dict(runId=1, sourceSha="not-a-commit", conclusion="success",
                                                testCount=1)]))
            with self.assertRaisesRegex(ValueError, "provenance"):
                load_duration_profile(path)

    def test_failed_but_complete_timings_inform_profile_without_passing_release_gate(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            artifacts = root / "artifacts"
            artifacts.mkdir()
            self.fixture(artifacts)
            shard = artifacts / "browser-e2e-shard-0"
            events = load(shard / "events.json")
            events["errors"] = ["Synthetic assertion failure"]
            events["results"][0]["outcome"] = "Failed"
            write(shard / "events.json", events)

            tree = ET.parse(shard / "results.trx")
            ns = "{" + NS["t"] + "}"
            result = tree.getroot().find(".//" + ns + "UnitTestResult")
            result.set("outcome", "Failed")
            result.set("duration", "00:00:05.000")
            counters = tree.getroot().find(".//" + ns + "Counters")
            counters.set("passed", str(int(counters.get("passed")) - 1))
            counters.set("failed", "1")
            tree.getroot().find(".//" + ns + "ResultSummary").set("outcome", "Failed")
            tree.write(shard / "results.trx")

            receipt = load(shard / "receipt.json")
            receipt["eventsSha256"] = digest(shard / "events.json")
            receipt["trxSha256"] = digest(shard / "results.trx")
            write(shard / "receipt.json", receipt)

            profile = profile_from_artifacts(artifacts, "a" * 40, 10, DURATION_PROFILE)
            profile_path = root / "measured-profile.json"
            write(profile_path, profile)
            observation = load_duration_profile(profile_path)["observations"][0]
            self.assertEqual("completed_with_failures", observation["conclusion"])
            self.assertTrue(observation["exactAssignmentComplete"])
            self.assertFalse(observation["fullRegressionPassed"])
            self.assertEqual(16, observation["testCount"])

            with self.assertRaisesRegex(ValueError, "Non-passing TRX outcome"):
                aggregate(artifacts, root / "release-gate", "a" * 40, "owner/repo", 10, 1)
            self.assertFalse((root / "release-gate").exists())

    def test_duration_weighting_balances_measured_work_without_splitting_collections(self):
        weights = [1000, 900, 800, 700, 600, 500, 400, 300, 10, 10, 10, 10, 10, 10, 10, 10]
        rows = [dict(id=f"test{i}", collection=f"collection{i}", className=f"Class{i}")
                for i in range(len(weights))]
        profile = dict(schemaVersion=1, fallbackSecondsPerTest=1.0, observations=[],
                       secondsPerTestByClass={
                           f"Class{i}": dict(testCount=1, seconds=weight)
                           for i, weight in enumerate(weights)
                       })
        shards = assignments(rows, profile)
        self.assertEqual(shards, assignments(list(reversed(rows)), profile))
        weighted_loads = [sum(weights[int(test_id.removeprefix("test"))] for test_id in shard)
                          for shard in shards]
        count_balanced_loads = [weights[i] + weights[i + 8] for i in range(8)]
        self.assertLess(max(weighted_loads), max(count_balanced_loads))
        self.assertEqual(sorted(row["id"] for row in rows), sorted(i for shard in shards for i in shard))
        for collection in {row["collection"] for row in rows}:
            ids = {row["id"] for row in rows if row["collection"] == collection}
            self.assertEqual(1, sum(ids <= set(shard) for shard in shards))

    def fixture(self, root):
        xunit, vstest = discoveries()
        rows = inventory(xunit, vstest)
        ns = "{" + NS["t"] + "}"
        for i, ids in enumerate(assignments(rows)):
            folder = root / f"browser-e2e-shard-{i}"
            folder.mkdir()
            write(folder / "xunit.json", xunit)
            write(folder / "vstest.json", vstest)
            write(folder / "ids.json", ids)
            write(folder / "events.json", dict(complete=True, total=len(ids), errors=[],
                                               results=[dict(id=id_, outcome="Passed") for id_ in ids]))
            tree = ET.Element(ns + "TestRun")
            results, definitions, entries, summary = (ET.SubElement(tree, ns + tag) for tag in
                                                       ("Results", "TestDefinitions", "TestEntries", "ResultSummary"))
            summary.set("outcome", "Completed")
            ET.SubElement(summary, ns + "Counters", {
                "total": str(len(ids)), "executed": str(len(ids)), "passed": str(len(ids)),
                "failed": "0", "error": "0", "timeout": "0", "aborted": "0",
            })
            for row in (row for row in rows if row["id"] in ids):
                id_ = row["id"]
                ET.SubElement(results, ns + "UnitTestResult", testId=id_, testName=row["display"],
                              outcome="Passed", executionId=id_, duration="00:00:01.000")
                definition = ET.SubElement(definitions, ns + "UnitTest", id=id_, name=row["display"])
                ET.SubElement(definition, ns + "Execution", id=id_)
                ET.SubElement(definition, ns + "TestMethod", className=row["className"], name=row["method"])
                ET.SubElement(entries, ns + "TestEntry", testId=id_, executionId=id_)
            ET.ElementTree(tree).write(folder / "results.trx")
            write(folder / "receipt.json", dict(source="a"*40, repository="owner/repo", runId=10,
                  attempt=1, shard=i, assemblySha256="b"*64, trxSha256=digest(folder/"results.trx"),
                  eventsSha256=digest(folder/"events.json")))

    def test_complete_aggregate_passes_and_partial_rerun_can_use_same_run_evidence(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            src = root / "input"
            src.mkdir()
            self.fixture(src)
            output = root / "verified"
            aggregate(src, output, "a"*40, "owner/repo", 10, 2)
            self.assertEqual(SHARD_COUNT, len(list(output.glob("*.trx"))))
            coverage = load(output / "coverage.json")
            profile = load_duration_profile()
            self.assertEqual(16, coverage["passed"])
            self.assertEqual(profile["observations"][0]["runId"], coverage["durationProfileRunId"])
            self.assertEqual(profile["observations"][0]["sourceSha"], coverage["durationProfileSourceSha"])
            self.assertEqual(SHARD_COUNT, len(coverage["estimatedSecondsByShard"]))
            self.assertTrue(all(seconds > 0 for seconds in coverage["estimatedSecondsByShard"]))

    def test_aggregate_refuses_missing_failed_repeated_or_mismatched_evidence(self):
        for fault in ("missing", "failure", "wrong assignment", "wrong source", "wrong binary", "wrong digest"):
            with self.subTest(fault=fault), TemporaryDirectory() as folder:
                root = Path(folder)
                src = root / "input"
                src.mkdir()
                self.fixture(src)
                shard = src / "browser-e2e-shard-1"
                receipt = load(shard / "receipt.json")
                if fault == "missing":
                    shard.rename(src / "old-shard")
                elif fault == "failure":
                    events = load(shard / "events.json")
                    events["results"][0]["outcome"] = "Failed"
                    write(shard / "events.json", events)
                    receipt["eventsSha256"] = digest(shard / "events.json")
                elif fault == "wrong assignment":
                    write(shard / "ids.json", load(src / "browser-e2e-shard-0" / "ids.json"))
                elif fault == "wrong source":
                    receipt["source"] = "c"*40
                elif fault == "wrong binary":
                    receipt["assemblySha256"] = "c"*64
                elif fault == "wrong digest":
                    receipt["trxSha256"] = "c"*64
                if shard.exists():
                    write(shard / "receipt.json", receipt)
                with self.assertRaises(ValueError):
                    aggregate(src, root / "verified", "a"*40, "owner/repo", 10, 1)
                self.assertFalse((root / "verified").exists())
