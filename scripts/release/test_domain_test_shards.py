"""Domain shard assignment and fail-closed evidence tests, without a database."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import xml.etree.ElementTree as ET

from api_test_shards import NS, digest, inventory, write
from domain_test_shards import SHARD_COUNT, aggregate, assignments, load, load_profile
from test_ci_api_test_shards import discoveries


class DomainShardTests(unittest.TestCase):
    def fixture(self, root):
        xunit, vstest = discoveries()
        rows = inventory(xunit, vstest, allow_duplicate_display=True)
        ns = "{" + NS["t"] + "}"
        for i, ids in enumerate(assignments(rows, load_profile())):
            folder = root / f"domain-shard-{i}"
            folder.mkdir()
            for name, value in (("xunit", xunit), ("vstest", vstest), ("ids", ids),
                                ("events", dict(complete=True, total=len(ids), errors=[],
                                                results=[dict(id=id_, outcome="Passed") for id_ in ids]))):
                write(folder / f"{name}.json", value)
            tree = ET.Element(ns + "TestRun")
            results, definitions, entries, summary = (ET.SubElement(tree, ns + tag) for tag in
                                                       ("Results", "TestDefinitions", "TestEntries", "ResultSummary"))
            summary.set("outcome", "Completed")
            ET.SubElement(summary, ns + "Counters", total=str(len(ids)), executed=str(len(ids)),
                          passed=str(len(ids)), failed="0", error="0", timeout="0", aborted="0")
            for row in (r for r in rows if r["id"] in ids):
                id_ = row["id"]
                ET.SubElement(results, ns + "UnitTestResult", testId=id_, testName=row["display"],
                              outcome="Passed", executionId=id_)
                definition = ET.SubElement(definitions, ns + "UnitTest", id=id_, name=row["display"])
                ET.SubElement(definition, ns + "Execution", id=id_)
                ET.SubElement(definition, ns + "TestMethod", className=row["className"], name=row["method"])
                ET.SubElement(entries, ns + "TestEntry", testId=id_, executionId=id_)
            ET.ElementTree(tree).write(folder / "results.trx")
            write(folder / "receipt.json", dict(source="a"*40, repository="owner/repo", runId=10, attempt=1,
                  shard=i, assemblySha256="b"*64, trxSha256=digest(folder / "results.trx"),
                  eventsSha256=digest(folder / "events.json")))

    def test_exact_collection_partition_and_valid_aggregate(self):
        rows = inventory(*discoveries(), allow_duplicate_display=True)
        shards = assignments(rows, load_profile())
        self.assertEqual(shards, assignments(list(reversed(rows)), load_profile()))
        self.assertEqual(sorted(r["id"] for r in rows), sorted(i for shard in shards for i in shard))
        for collection in {r["collection"] for r in rows}:
            ids = {r["id"] for r in rows if r["collection"] == collection}
            self.assertEqual(1, sum(ids <= set(shard) for shard in shards))
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            self.fixture(root)
            aggregate(root, root / "verified", "a"*40, "owner/repo", 10, 1)
            self.assertEqual(SHARD_COUNT, len(list((root / "verified").glob("*.trx"))))

    def test_rejects_unbound_or_incomplete_evidence(self):
        for fault in ("source", "digest", "assignment", "failed", "missing"):
            with self.subTest(fault=fault), TemporaryDirectory() as tmp:
                root = Path(tmp)
                self.fixture(root)
                shard = root / "domain-shard-0"
                receipt = load(shard / "receipt.json")
                if fault == "source":
                    receipt["source"] = "c"*40
                elif fault == "digest":
                    receipt["trxSha256"] = "c"*64
                elif fault == "assignment":
                    write(shard / "ids.json", [])
                elif fault == "failed":
                    events = load(shard / "events.json")
                    events["results"][0]["outcome"] = "Failed"
                    write(shard / "events.json", events)
                    receipt["eventsSha256"] = digest(shard / "events.json")
                else:
                    shard.rename(root / "missing")
                if shard.exists():
                    write(shard / "receipt.json", receipt)
                with self.assertRaises(ValueError):
                    aggregate(root, root / "verified", "a"*40, "owner/repo", 10, 1)
                self.assertFalse((root / "verified").exists())

    def test_duplicate_display_preserves_distinct_ids(self):
        xunit, vstest = discoveries()
        for row in (xunit[1], vstest[1]):
            row["display"] = xunit[0]["display"]
        with self.assertRaisesRegex(ValueError, "Ambiguous"):
            inventory(xunit, vstest)
        rows = inventory(xunit, vstest, allow_duplicate_display=True)
        self.assertEqual(len(xunit), len({r["id"] for r in rows}))


if __name__ == "__main__":
    unittest.main()
