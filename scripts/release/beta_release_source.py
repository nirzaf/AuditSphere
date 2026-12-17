#!/usr/bin/env python3
"""Resolve the public-beta lane against trusted GitHub runs and immutable source."""

import hashlib
import io
import json
import os
import re
import subprocess
import sys
import time
import zipfile

from ci_build_artifact import find_fast_build_artifact
from ci_change_scope import CI_SAMPLER_PATHS, classify_paths

REPO = "nirzaf/AuditSphere"
CI = "ci.yml"
IMAGES = "hostinger-acceptance-images.yml"
SHA = re.compile(r"[0-9a-f]{40}")


def api(path):
    return json.loads(subprocess.check_output(["gh", "api", f"repos/{REPO}/{path}"]))


def master():
    return api("branches/master")["commit"]["sha"]


def runs(workflow, sha):
    endpoint = f"actions/workflows/{workflow}/runs"
    # During Actions indexing delays a completed run can appear only on the recent-runs page.
    for query in (f"branch=master&head_sha={sha}&per_page=30", "per_page=30"):
        matches = [
            run for run in api(f"{endpoint}?{query}")["workflow_runs"]
            if run["head_sha"] == sha and run["head_branch"] == "master"
            and (run.get("head_repository") or {}).get("full_name") == REPO
            and (run.get("repository") or {}).get("full_name") == REPO
            and run["event"] in {"push", "workflow_dispatch", "workflow_run"}
        ]
        if matches:
            return matches
    return []


def artifact(run, name):
    match = [
        item for item in api(f"actions/runs/{run['id']}/artifacts?per_page=100")["artifacts"]
        if item["name"] == name and not item["expired"] and 0 < item["size_in_bytes"] <= 65536
    ]
    if len(match) > 1:
        raise ValueError("duplicate exact-run artifact")
    return match[0]["id"] if match else None


def full_verification(sha):
    if not SHA.fullmatch(sha):
        raise ValueError("invalid full verification source")
    workflow = "release-verification.yml"
    query = f"actions/workflows/{workflow}/runs?branch=master&per_page=10"
    for run in api(query)["workflow_runs"]:
        if (run.get("head_branch") != "master" or
                (run.get("head_repository") or {}).get("full_name") != REPO or
                (run.get("repository") or {}).get("full_name") != REPO or
                run.get("event") not in {"workflow_dispatch", "schedule"}):
            continue
        if (run.get("display_title") or "").startswith("AuditSphere PR artifact verification only ·"):
            continue
        requested_ref = (run.get("display_title") or "").partition(" · ")[2].partition(" · ")[0]
        # Skip an explicitly different SHA. Named refs and scheduled runs need their resolved evidence.
        if SHA.fullmatch(requested_ref) and requested_ref != sha:
            continue
        status, conclusion = run["status"], run.get("conclusion")
        passed = status == "completed" and conclusion == "success"
        name = f"release-verification-evidence-{sha}" if passed else "release-verification-source"
        artifact_id = artifact(run, name)
        if artifact_id is None:
            continue
        archive = subprocess.check_output(["gh", "api", f"repos/{REPO}/actions/artifacts/{artifact_id}/zip"])
        filename = "release-verification-evidence.json" if passed else "source.json"
        with zipfile.ZipFile(io.BytesIO(archive)) as contents:
            if contents.namelist() != [filename] or contents.getinfo(filename).file_size > 65536:
                continue
            record = json.loads(contents.read(filename))
        if passed:
            evidence_run = record.get("run", {})
            if (record.get("repository") == REPO and record.get("source", {}).get("resolvedCommit") == sha and
                    evidence_run.get("id") == run["id"] and evidence_run.get("attempt") == run["run_attempt"] and
                    evidence_run.get("headSha") == run["head_sha"] and evidence_run.get("event") == run["event"]):
                return "PASSED"
        elif (record.get("repository") == REPO and record.get("resolvedCommit") == sha and
              record.get("runId") == run["id"] and record.get("workflowSha") == run["head_sha"] and
              record.get("event") == run["event"]):
            if status != "completed":
                return "PENDING"
            if conclusion == "failure":
                return "FAILED"
    return "NOT_RUN"


def previous_runtime_matches(inputs):
    query = f"actions/workflows/{IMAGES}/runs?branch=master&status=success&per_page=20"
    for run in api(query)["workflow_runs"]:
        if (run["head_repository"]["full_name"] != REPO or run["repository"]["full_name"] != REPO
                or run["event"] not in {"workflow_run", "workflow_dispatch"}):
            continue
        artifact_id = artifact(run, f"hostinger-beta-receipt-{run['id']}-{run['run_attempt']}")
        if artifact_id is None:
            continue
        archive = subprocess.check_output(["gh", "api", f"repos/{REPO}/actions/artifacts/{artifact_id}/zip"])
        with zipfile.ZipFile(io.BytesIO(archive)) as contents:
            if contents.namelist() != [".beta-release-receipt.json"]:
                raise ValueError("unexpected beta receipt archive")
            with contents.open(".beta-release-receipt.json") as handle:
                payload = handle.read(65537)
            if len(payload) > 65536:
                raise ValueError("beta receipt exceeds limit")
        receipt = json.loads(payload)
        if receipt.get("status") not in {"DEPLOYED", "VERIFIED_NO_OP"}:
            continue
        return receipt.get("runtimeInputs") == inputs
    return False


def fingerprint(sha):
    tree = subprocess.check_output(["git", "ls-tree", "-rz", sha])
    digest = hashlib.sha256()
    for entry in tree.split(b"\0"):
        if not entry:
            continue
        path = entry.split(b"\t", 1)[1].decode()
        if path.startswith("tests/") or path in CI_SAMPLER_PATHS:
            continue
        if (
            classify_paths([path])
            not in {"docs-content-only", "local-packet-only", "ui-tests-only", "e2e-timing-profile-only"}
            and path not in {"AGENTS.md", "README.md"}
        ):
            digest.update(entry + b"\0")
    return digest.hexdigest()


def emit(**values):
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        for key, value in values.items():
            print(f"{key}={value}", file=output)


def resolve():
    sha = os.environ["SOURCE_SHA"]
    if not SHA.fullmatch(sha) or os.environ["GITHUB_REPOSITORY"] != REPO:
        raise ValueError("invalid beta source")
    if os.environ["GITHUB_REF"] != "refs/heads/master":
        raise ValueError("beta requires the trusted master ref")
    if master() != sha:
        emit(mode="superseded")
        return
    if os.environ.get("BETA_HOLD", "").lower() == "true":
        emit(mode="held")
        return
    inputs = fingerprint(sha)
    emit(source_sha=sha, runtime_inputs=inputs)

    dispatched = False
    missing_dispatch_polls = 0
    # A productive CI run may outlast a fixed observer deadline. GitHub job
    # status and the current master SHA remain authoritative while waiting.
    while True:
        if master() != sha:
            emit(mode="superseded")
            return
        ci_runs = [run for run in runs(CI, sha) if run["event"] in {"push", "workflow_dispatch"}]
        active = [run for run in ci_runs if run["status"] != "completed"]
        success = next((run for run in ci_runs if run["conclusion"] == "success"), None)
        if success is not None:
            emit(ci_run_id=success["id"])
            # A prior rollout may fail after publication. Its successfully assembled
            # exact-attempt image manifest remains valid for a deployment retry.
            for run in runs(IMAGES, sha):
                name = f"hostinger-image-manifest-{run['id']}-{run['run_attempt']}"
                manifest = artifact(run, name)
                if manifest is not None:
                    emit(mode="reuse", manifest_id=manifest,
                         image_run_id=run["id"], image_run_attempt=run["run_attempt"])
                    return
            if previous_runtime_matches(inputs):
                emit(mode="probe")
                return
            build = find_fast_build_artifact(
                api_url="https://api.github.com", token=os.environ["GH_TOKEN"],
                repository=REPO, branch="master", source_sha=sha, candidate_runs=ci_runs,
            )
            if build["available"]:
                emit(mode="build", run_id=build["runId"], run_attempt=build["runAttempt"],
                     artifact_name=build["artifactName"])
                return
            jobs = api(f"actions/runs/{success['id']}/attempts/{success['run_attempt']}/jobs?per_page=100")
            if (not dispatched and not active
                    and any(job["name"] == "Build · .NET Release outputs"
                            and job["conclusion"] == "skipped" for job in jobs["jobs"])
                    and previous_runtime_matches(inputs)):
                emit(mode="probe")
                return
        if active:
            time.sleep(20)
            continue
        if ci_runs and success is None:
            raise ValueError("exact-source fast CI failed; repair the failed job before rollout")
        if dispatched:
            missing_dispatch_polls += 1
            if missing_dispatch_polls >= 20:
                raise ValueError("dispatched CI has not appeared for the exact source; inspect GitHub before retrying")
            time.sleep(15)
            continue
        subprocess.run(["gh", "workflow", "run", CI, "--repo", REPO, "--ref", "master"], check=True)
        dispatched = True
        time.sleep(10)


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "full-verification":
        print(full_verification(sys.argv[2]))
    else:
        resolve()
