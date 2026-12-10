#!/usr/bin/env python3
"""Split browser tests by complete xUnit collections and reconcile all runner results."""
import argparse
from collections import Counter, defaultdict
import json
import math
import os
from pathlib import Path
import shutil
import subprocess

from api_test_shards import digest, inventory, reconcile, require, write

SHARD_COUNT = 4
DURATION_PROFILE = Path(__file__).with_name("e2e_test_collection_duration_profile.json")


def load_duration_profile(path=DURATION_PROFILE):
    profile = load(path)
    require(isinstance(profile, dict) and profile.get("schemaVersion") == 1,
            "Unsupported E2E duration profile")
    fallback = profile.get("fallbackSecondsPerTest")
    by_class = profile.get("secondsPerTestByClass")
    require(type(fallback) in (int, float) and math.isfinite(fallback) and fallback > 0,
            "Invalid E2E fallback duration")
    require(isinstance(by_class, dict) and by_class, "Missing E2E class duration measurements")
    for class_name, measurement in by_class.items():
        require(isinstance(class_name, str) and class_name and isinstance(measurement, dict) and
                type(measurement.get("testCount")) is int and measurement["testCount"] > 0 and
                type(measurement.get("seconds")) in (int, float) and
                math.isfinite(measurement["seconds"]) and measurement["seconds"] > 0,
                "Invalid E2E class duration measurement")
    observations = profile.get("observations")
    require(isinstance(observations, list) and len(observations) == 1 and all(
        isinstance(item, dict) and type(item.get("runId")) is int and item["runId"] > 0 and
        item.get("conclusion") == "success" and isinstance(item.get("sourceSha"), str) and
        len(item["sourceSha"]) == 40 and all(c in "0123456789abcdef" for c in item["sourceSha"]) and
        type(item.get("testCount")) is int and item["testCount"] > 0 and
        type(item.get("classCount")) is int and item["classCount"] > 0 for item in observations) and
        observations[0]["classCount"] == len(by_class) and
        observations[0]["testCount"] == sum(item["testCount"] for item in by_class.values()),
        "Invalid E2E duration profile provenance")
    return profile


def assignments(rows, profile=None):
    require(len({row["id"] for row in rows}) == len(rows), "Duplicate E2E discovery row")
    groups = defaultdict(list)
    for row in rows:
        groups[row["collection"]].append(row)
    if profile is None:
        profile = load_duration_profile()
    by_class = profile["secondsPerTestByClass"]
    fallback = profile["fallbackSecondsPerTest"]
    work_by_collection = {
        collection: sum(by_class.get(row["className"], {}).get("seconds", fallback) for row in members)
        for collection, members in groups.items()
    }
    shards = [[] for _ in range(SHARD_COUNT)]
    shard_work = [0.0] * SHARD_COUNT
    for collection, members in sorted(groups.items(), key=lambda item: (-work_by_collection[item[0]], item[0])):
        target = min(range(SHARD_COUNT), key=lambda index: (shard_work[index], len(shards[index]), index))
        shards[target].extend(row["id"] for row in members)
        shard_work[target] += work_by_collection[collection]
    require(all(shards) and Counter(i for s in shards for i in s) == Counter(r["id"] for r in rows),
            "Incomplete or duplicate E2E partition")
    return [sorted(shard) for shard in shards]


def estimated_seconds(rows, ids, profile):
    selected = set(ids)
    by_class = profile["secondsPerTestByClass"]
    fallback = profile["fallbackSecondsPerTest"]
    return sum(by_class.get(row["className"], {}).get("seconds", fallback)
               for row in rows if row["id"] in selected)


def load(path):
    require(path.is_file() and not path.is_symlink() and path.stat().st_size <= 32 * 1024**2,
            f"Missing, linked or oversized evidence: {path.name}")
    return json.loads(path.read_text())


def discover(assembly, directory):
    dotnet = Path(shutil.which("dotnet")).resolve()
    version = load(Path("global.json"))["sdk"]["version"]
    require(subprocess.check_output([str(dotnet), "--version"], text=True).strip() == version, "Wrong SDK")
    sdk = dotnet.parent / "sdk" / version
    runtime = load(sdk / "dotnet.runtimeconfig.json")["runtimeOptions"]
    ref = dotnet.parent / "packs/Microsoft.NETCore.App.Ref" / runtime["framework"]["version"] / "ref" / runtime["tfm"]
    require(ref.is_dir(), "Missing SDK targeting pack")
    common = [str(dotnet), str(sdk / "Roslyn/bincore/csc.dll"), "-nologo", "-target:exe",
              "-nullable:enable", "-nowarn:1701"] + ["-r:" + str(p) for p in sorted(ref.glob("*.dll"))]
    helpers = Path(__file__).with_name("api-test-shards")
    base = [str(dotnet), "exec", "--runtimeconfig", str(assembly.with_suffix(".runtimeconfig.json"))]
    for name, refs in [("Discover", [assembly.parent / p for p in
                        ("xunit.abstractions.dll", "xunit.core.dll", "xunit.execution.dotnet.dll")]),
                       ("VsDiscover", [sdk / p for p in ("Microsoft.TestPlatform.VsTestConsole.TranslationLayer.dll",
                        "Microsoft.VisualStudio.TestPlatform.ObjectModel.dll")])]:
        binary = directory / (name + ".dll")
        subprocess.run(common + ["-r:" + str(p) for p in refs] +
                       ["-out:" + str(binary), str(helpers / (name + ".cs"))], check=True, timeout=120)
        if name == "Discover":
            subprocess.run(base + ["--depsfile", str(assembly.with_suffix(".deps.json")),
                           str(binary), str(assembly), str(directory / "xunit.json")], check=True, timeout=240)
    command = base + [str(directory / "VsDiscover.dll"), str(sdk), str(assembly), str(directory / "vstest.json")]
    subprocess.run(command, check=True, timeout=240)
    return command


def run(args):
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    assembly = args.assembly.resolve()
    require(subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() == args.source, "Source differs")
    fingerprint = digest(assembly)
    command = discover(assembly, output)
    rows = inventory(load(output / "xunit.json"), load(output / "vstest.json"))
    profile = load_duration_profile()
    shard_ids = assignments(rows, profile)
    ids = shard_ids[args.shard]
    write(output / "ids.json", ids)
    # Real adapter objects are rediscovered and matched verbatim by the existing runner.
    subprocess.run(command + [str(output / "ids.json"), str(output), "8400000"], check=True, timeout=8700)
    reconcile(output / "results.trx", ids, rows)
    require(digest(assembly) == fingerprint, "E2E assembly changed during execution")
    write(output / "receipt.json", {"source": args.source, "repository": os.environ["GITHUB_REPOSITORY"],
          "runId": int(os.environ["GITHUB_RUN_ID"]), "attempt": int(os.environ["GITHUB_RUN_ATTEMPT"]),
          "shard": args.shard, "assemblySha256": fingerprint,
          "trxSha256": digest(output / "results.trx"), "eventsSha256": digest(output / "events.json")})
    observation = profile["observations"][0]
    print(f"E2E shard {args.shard + 1}/{SHARD_COUNT}: {len(ids)} passed of {len(rows)} discovered; "
          f"estimated work {estimated_seconds(rows, ids, profile):.1f}s from profile run "
          f"{observation['runId']} ({observation['sourceSha'][:12]}).")


def aggregate(root, output, source, repository, run_id, attempt):
    slots = {f"browser-e2e-shard-{i}" for i in range(SHARD_COUNT)}
    require({p.name for p in root.iterdir()} == slots, "Missing or extra E2E shard artifact")
    baseline = assembly = None
    profile = load_duration_profile()
    expected_shards = None
    paths = []
    for shard in range(SHARD_COUNT):
        path = root / f"browser-e2e-shard-{shard}"
        require(path.is_dir() and not any(p.is_symlink() for p in [path, *path.iterdir()]), "Linked shard artifact")
        receipt = load(path / "receipt.json")
        require(receipt["source"] == source and receipt["repository"] == repository and
                type(receipt["runId"]) is int and receipt["runId"] == run_id and
                type(receipt["attempt"]) is int and 1 <= receipt["attempt"] <= attempt and
                type(receipt["shard"]) is int and receipt["shard"] == shard, "Unbound shard evidence")
        fingerprint = receipt["assemblySha256"]
        require(isinstance(fingerprint, str) and len(fingerprint) == 64 and
                all(c in "0123456789abcdef" for c in fingerprint), "Invalid assembly fingerprint")
        rows = inventory(load(path / "xunit.json"), load(path / "vstest.json"))
        if baseline is None:
            baseline, assembly = rows, fingerprint
            expected_shards = assignments(rows, profile)
        require(rows == baseline and assembly == fingerprint, "Shard discovery or assembly differs")
        ids = expected_shards[shard]
        require(load(path / "ids.json") == ids, "Shard assignment differs")
        trx = path / "results.trx"
        require(digest(trx) == receipt["trxSha256"] and
                digest(path / "events.json") == receipt["eventsSha256"], "Shard evidence digest differs")
        reconcile(trx, ids, rows)
        paths.append(trx)
    output.mkdir(parents=True, exist_ok=False)
    for shard, trx in enumerate(paths):
        shutil.copyfile(trx, output / f"e2e-shard-{shard}.trx")
    write(output / "coverage.json", {"source": source, "repository": repository, "runId": run_id,
          "assemblySha256": assembly, "passed": len(baseline), "shards": [len(s) for s in expected_shards],
          "estimatedSecondsByShard": [round(estimated_seconds(baseline, shard, profile), 1)
                                       for shard in expected_shards],
          "durationProfileRunId": profile["observations"][0]["runId"],
          "durationProfileSourceSha": profile["observations"][0]["sourceSha"]})
    print(f"Verified {len(baseline)} passing browser tests across {SHARD_COUNT} isolated runners.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="mode", required=True)
    worker = commands.add_parser("run")
    worker.add_argument("--assembly", required=True, type=Path)
    worker.add_argument("--shard", required=True, type=int, choices=range(SHARD_COUNT))
    gate = commands.add_parser("aggregate")
    gate.add_argument("--artifacts", required=True, type=Path)
    for command in (worker, gate):
        command.add_argument("--source", required=True)
        command.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    if args.mode == "run":
        run(args)
    else:
        aggregate(args.artifacts, args.output, args.source, os.environ["GITHUB_REPOSITORY"],
                  int(os.environ["GITHUB_RUN_ID"]), int(os.environ["GITHUB_RUN_ATTEMPT"]))
