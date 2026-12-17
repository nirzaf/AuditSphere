#!/usr/bin/env python3
"""Split browser tests by complete xUnit collections and reconcile all runner results."""
import argparse
from collections import Counter, defaultdict
import json
import math
import os
from pathlib import Path
import shutil
import statistics
import subprocess
import xml.etree.ElementTree as ET

from api_test_shards import NS, digest, inventory, reconcile, require, write

SHARD_COUNT = 8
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
    def valid_observation(item):
        base_valid = isinstance(item, dict) and type(item.get("runId")) is int and item["runId"] > 0 and \
            isinstance(item.get("sourceSha"), str) and len(item["sourceSha"]) == 40 and \
            all(c in "0123456789abcdef" for c in item["sourceSha"]) and \
            type(item.get("testCount")) is int and item["testCount"] > 0 and \
            type(item.get("classCount")) is int and item["classCount"] > 0
        if not base_valid:
            return False
        if item.get("conclusion") == "success":
            return item.get("fullRegressionPassed", True) is True
        return item.get("conclusion") == "completed_with_failures" and \
            item.get("exactAssignmentComplete") is True and item.get("fullRegressionPassed") is False

    require(isinstance(observations, list) and len(observations) == 1 and
        all(valid_observation(item) for item in observations) and
        observations[0]["classCount"] == len(by_class) and
        observations[0]["testCount"] == sum(item["testCount"] for item in by_class.values()),
        "Invalid E2E duration profile provenance")
    return profile


def _duration_seconds(value):
    parts = value.split(":")
    require(len(parts) == 3, "Invalid TRX duration")
    try:
        hours, minutes, seconds = int(parts[0]), int(parts[1]), float(parts[2])
    except ValueError as error:
        raise ValueError("Invalid TRX duration") from error
    require(hours >= 0 and 0 <= minutes < 60 and math.isfinite(seconds) and 0 <= seconds < 60,
            "Invalid TRX duration")
    return hours * 3600 + minutes * 60 + seconds


def profile_from_artifacts(artifacts, source, run_id, assignment_profile):
    """Measure a complete exact test assignment; failed assertions inform timing only."""
    require(isinstance(source, str) and len(source) == 40 and
            all(character in "0123456789abcdef" for character in source), "Invalid source SHA")
    require(type(run_id) is int and run_id > 0, "Invalid duration-profile run ID")
    previous = load_duration_profile(assignment_profile)
    root = artifacts.resolve()
    require(root.is_dir() and not root.is_symlink(), "Missing or linked E2E artifacts directory")
    expected_names = {f"browser-e2e-shard-{index}" for index in range(SHARD_COUNT)}
    children = list(root.iterdir())
    require({child.name for child in children} == expected_names and
            all(child.is_dir() and not child.is_symlink() for child in children),
            "Missing, extra or linked E2E shard artifacts")

    baseline = None
    expected_shards = None
    timed_rows = {}
    outcomes = {}
    for shard in range(SHARD_COUNT):
        directory = root / f"browser-e2e-shard-{shard}"
        rows = inventory(load(directory / "xunit.json"), load(directory / "vstest.json"))
        if baseline is None:
            baseline = rows
            expected_shards = assignments(rows, previous)
        require(rows == baseline, "Shard discovery differs while profiling")
        assigned = expected_shards[shard]
        require(load(directory / "ids.json") == assigned, "Shard assignment differs from its source profile")

        events = load(directory / "events.json")
        event_results = events.get("results")
        require(events.get("complete") is True and type(events.get("total")) is int and
                events["total"] == len(assigned) and isinstance(event_results, list) and
                len(event_results) == len(assigned), "E2E assignment did not complete")
        require(all(isinstance(result, dict) and isinstance(result.get("id"), str) and
                    result.get("outcome") in {"Passed", "Failed"} for result in event_results),
                "Invalid E2E completion event")
        require(Counter(result["id"] for result in event_results) == Counter(assigned),
                "E2E completion events differ from the exact assignment")

        trx = ET.parse(directory / "results.trx").getroot()
        results = trx.findall("t:Results/t:UnitTestResult", NS)
        summaries = trx.findall("t:ResultSummary", NS)
        require(len(summaries) == 1 and summaries[0].get("outcome") in {"Completed", "Failed"} and
                len(results) == len(assigned), "TRX run did not complete its exact assignment")
        counters = summaries[0].find("t:Counters", NS)
        require(counters is not None and
                all(int(counters.get(name, "-1")) == value for name, value in (
                    ("total", len(assigned)), ("executed", len(assigned)),
                    ("error", 0), ("timeout", 0), ("aborted", 0))) and
                int(counters.get("passed", "-1")) + int(counters.get("failed", "-1")) == len(assigned),
                "TRX counters do not prove a completed exact test assignment")
        ids = [result.get("testId") for result in results]
        require(all(ids) and Counter(ids) == Counter(assigned), "TRX result IDs differ from exact assignment")
        row_by_id = {row["id"]: row for row in rows}
        trx_outcomes = {result.get("testId"): result.get("outcome") for result in results}
        require(all(result.get("outcome") in {"Passed", "Failed"} for result in results) and
                Counter(result.get("outcome") for result in results) == Counter(
                    event["outcome"] for event in event_results),
                "TRX outcomes differ from complete shard events")
        require(all(event["outcome"] == trx_outcomes[event["id"]] for event in event_results),
                "TRX outcome differs from completion event")
        for result in results:
            test_id = result.get("testId")
            require(test_id not in timed_rows, "Test appears more than once across E2E shards")
            timed_rows[test_id] = (row_by_id[test_id], _duration_seconds(result.get("duration", "")))
            outcomes[test_id] = result.get("outcome")

    require(baseline is not None and len(timed_rows) == len(baseline) and
            set(timed_rows) == {row["id"] for row in baseline}, "E2E profiling inventory is incomplete")
    durations_by_class = defaultdict(list)
    all_durations = []
    for row, seconds in timed_rows.values():
        durations_by_class[row["className"]].append(seconds)
        all_durations.append(seconds)
    regression_passed = all(outcome == "Passed" for outcome in outcomes.values())
    return {
        "schemaVersion": 1,
        "fallbackSecondsPerTest": statistics.median(all_durations),
        "secondsPerTestByClass": {
            class_name: {"seconds": statistics.fmean(values), "testCount": len(values)}
            for class_name, values in sorted(durations_by_class.items())
        },
        "observations": [{
            "basis": "Measured TRX duration by class; all discovered tests completed exactly once. "
                     "Failed assertions are timing inputs only and remain release failures.",
            "classCount": len(durations_by_class),
            "conclusion": "success" if regression_passed else "completed_with_failures",
            "exactAssignmentComplete": True,
            "fullRegressionPassed": regression_passed,
            "runId": run_id,
            "sourceSha": source,
            "testCount": len(timed_rows),
        }],
    }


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
          "durationProfileSourceSha": profile["observations"][0]["sourceSha"],
          "durationProfileConclusion": profile["observations"][0]["conclusion"],
          "durationProfileExactAssignmentComplete": profile["observations"][0].get(
              "exactAssignmentComplete", profile["observations"][0]["conclusion"] == "success")})
    print(f"Verified {len(baseline)} passing browser tests across {SHARD_COUNT} isolated runners.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="mode", required=True)
    worker = commands.add_parser("run")
    worker.add_argument("--assembly", required=True, type=Path)
    worker.add_argument("--shard", required=True, type=int, choices=range(SHARD_COUNT))
    gate = commands.add_parser("aggregate")
    gate.add_argument("--artifacts", required=True, type=Path)
    profiler = commands.add_parser("profile")
    profiler.add_argument("--artifacts", required=True, type=Path)
    profiler.add_argument("--assignment-profile", type=Path, default=DURATION_PROFILE)
    profiler.add_argument("--run-id", required=True, type=int)
    profiler.add_argument("--source", required=True)
    profiler.add_argument("--output", required=True, type=Path)
    for command in (worker, gate):
        command.add_argument("--source", required=True)
        command.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    if args.mode == "run":
        run(args)
    elif args.mode == "aggregate":
        aggregate(args.artifacts, args.output, args.source, os.environ["GITHUB_REPOSITORY"],
                  int(os.environ["GITHUB_RUN_ID"]), int(os.environ["GITHUB_RUN_ATTEMPT"]))
    else:
        write(args.output, profile_from_artifacts(args.artifacts, args.source, args.run_id,
                                                  args.assignment_profile))
        observation = load_duration_profile(args.output)["observations"][0]
        print(f"Recorded E2E timing profile for {observation['testCount']} exact assignments from "
              f"run {observation['runId']}; regression conclusion={observation['conclusion']}.")
