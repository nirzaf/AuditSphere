#!/usr/bin/env python3
"""Run complete Domain collections on isolated runners and reconcile exact results."""
import argparse
from collections import Counter, defaultdict
import math
import os
from pathlib import Path
import shutil
import subprocess

from api_test_shards import NS, digest, inventory, reconcile, require, write
from e2e_test_shards import discover, load

SHARD_COUNT = 4
PROFILE = Path(__file__).with_name("domain_test_collection_duration_profile.json")


def load_profile():
    profile = load(PROFILE)
    require(profile.get("schemaVersion") == 1 and type(profile.get("runId")) is int and
            profile["runId"] > 0 and isinstance(profile.get("sourceSha"), str) and
            len(profile["sourceSha"]) == 40 and all(c in "0123456789abcdef" for c in profile["sourceSha"]),
            "Invalid Domain profile provenance")
    weights = profile.get("secondsPerTestByClass")
    require(isinstance(weights, dict) and weights and
            all(type(v.get("testCount")) is int and v["testCount"] > 0 and
                type(v.get("seconds")) in (int, float) and math.isfinite(v["seconds"]) and v["seconds"] > 0
                for v in weights.values()) and
            sum(v["testCount"] for v in weights.values()) == profile["testCount"],
            "Invalid Domain profile measurements")
    fallback = profile.get("fallbackSecondsPerTest")
    require(type(fallback) in (int, float) and math.isfinite(fallback) and fallback > 0,
            "Invalid Domain fallback")
    return profile


def assignments(rows, profile):
    require(len({r["id"] for r in rows}) == len(rows), "Duplicate Domain test ID")
    groups = defaultdict(list)
    for row in rows:
        groups[row["collection"]].append(row)
    weights = profile["secondsPerTestByClass"]
    work = {key: sum(weights.get(r["className"], {}).get("seconds", profile["fallbackSecondsPerTest"])
                     for r in members) for key, members in groups.items()}
    shards, loads = [[] for _ in range(SHARD_COUNT)], [0.0] * SHARD_COUNT
    for key in sorted(groups, key=lambda k: (-work[k], k)):
        i = min(range(SHARD_COUNT), key=lambda j: (loads[j], len(shards[j]), j))
        shards[i].extend(r["id"] for r in groups[key])
        loads[i] += work[key]
    require(all(shards) and Counter(i for s in shards for i in s) == Counter(r["id"] for r in rows),
            "Incomplete Domain partition")
    return [sorted(s) for s in shards]


def run(args):
    require(subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() == args.source, "Source differs")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    assembly = args.assembly.resolve()
    fingerprint = digest(assembly)
    command = discover(assembly, output)
    # Parameterized tests can have identical truncated display text. IDs remain unique,
    # and the runner and TRX must match every exact ID and definition.
    rows = inventory(load(output / "xunit.json"), load(output / "vstest.json"), allow_duplicate_display=True)
    ids = assignments(rows, load_profile())[args.shard]
    write(output / "ids.json", ids)
    subprocess.run(command + [str(output / "ids.json"), str(output), "8400000", "domain-parallel"],
                   check=True, timeout=8700)
    reconcile(output / "results.trx", ids, rows)
    require(digest(assembly) == fingerprint, "Domain assembly changed during execution")
    write(output / "receipt.json", dict(source=args.source, repository=os.environ["GITHUB_REPOSITORY"],
          runId=int(os.environ["GITHUB_RUN_ID"]), attempt=int(os.environ["GITHUB_RUN_ATTEMPT"]),
          shard=args.shard, assemblySha256=fingerprint, trxSha256=digest(output / "results.trx"),
          eventsSha256=digest(output / "events.json")))
    print(f"Domain shard {args.shard + 1}/{SHARD_COUNT}: {len(ids)} passing tests.")


def aggregate(root, output, source, repository, run_id, attempt):
    require({p.name for p in root.iterdir()} == {f"domain-shard-{i}" for i in range(SHARD_COUNT)},
            "Missing or extra Domain shard artifact")
    baseline = fingerprint = expected = None
    paths = []
    for i in range(SHARD_COUNT):
        path = root / f"domain-shard-{i}"
        require(path.is_dir() and not any(p.is_symlink() for p in [path, *path.iterdir()]), "Linked Domain artifact")
        receipt = load(path / "receipt.json")
        require(receipt["source"] == source and receipt["repository"] == repository and
                type(receipt["runId"]) is int and receipt["runId"] == run_id and
                type(receipt["attempt"]) is int and 1 <= receipt["attempt"] <= attempt and
                type(receipt["shard"]) is int and receipt["shard"] == i, "Unbound Domain evidence")
        sha = receipt["assemblySha256"]
        require(isinstance(sha, str) and len(sha) == 64 and all(c in "0123456789abcdef" for c in sha),
                "Invalid Domain assembly digest")
        rows = inventory(load(path / "xunit.json"), load(path / "vstest.json"), allow_duplicate_display=True)
        if baseline is None:
            baseline, fingerprint, expected = rows, sha, assignments(rows, load_profile())
        require(rows == baseline and sha == fingerprint, "Domain discovery or assembly differs")
        require(load(path / "ids.json") == expected[i], "Domain assignment differs")
        trx = path / "results.trx"
        require(digest(trx) == receipt["trxSha256"] and digest(path / "events.json") == receipt["eventsSha256"],
                "Domain evidence digest differs")
        reconcile(trx, expected[i], rows)
        paths.append(trx)
    output.mkdir(parents=True, exist_ok=False)
    for i, trx in enumerate(paths):
        shutil.copyfile(trx, output / f"domain-shard-{i}.trx")
    write(output / "coverage.json", dict(source=source, repository=repository, runId=run_id,
          assemblySha256=fingerprint, passed=len(baseline), shards=[len(s) for s in expected]))
    print(f"Verified {len(baseline)} passing Domain tests across {SHARD_COUNT} runners.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="mode", required=True)
    worker = sub.add_parser("run")
    worker.add_argument("--assembly", type=Path, required=True)
    worker.add_argument("--shard", type=int, choices=range(SHARD_COUNT), required=True)
    gate = sub.add_parser("aggregate")
    gate.add_argument("--artifacts", type=Path, required=True)
    for command in (worker, gate):
        command.add_argument("--source", required=True)
        command.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.mode == "run":
        run(args)
    else:
        aggregate(args.artifacts, args.output, args.source, os.environ["GITHUB_REPOSITORY"],
                  int(os.environ["GITHUB_RUN_ID"]), int(os.environ["GITHUB_RUN_ATTEMPT"]))
