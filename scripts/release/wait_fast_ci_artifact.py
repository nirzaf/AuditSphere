#!/usr/bin/env python3
"""Observe trusted exact-source CI and its one authorized infrastructure retry."""
import json
import os
import subprocess
import time

from retry_disconnected_ci import eligible


def api(path):
    return json.loads(subprocess.check_output(["gh", "api", path], text=True))


def observe(repository, source, *, get=api, clock=time.monotonic, sleep=time.sleep, budget=5400, record=lambda _: None):
    prefix = f"repos/{repository}"
    runs = get(f"{prefix}/actions/workflows/ci.yml/runs?branch=master&head_sha={source}&per_page=20")
    matches = [r for r in runs["workflow_runs"] if r.get("head_sha") == source
               and r.get("head_branch") == "master"
               and r.get("event") in ("push", "workflow_dispatch")
               and (r.get("repository") or {}).get("full_name") == repository
               and (r.get("head_repository") or {}).get("full_name") == repository]
    successful = [r for r in matches if r.get("status") == "completed" and r.get("conclusion") == "success"]
    if successful:
        record(max(successful, key=lambda r: r.get("run_number", 0))["id"])
        return "success"
    active = [r for r in matches if r.get("status") in ("queued", "in_progress") or
              (r.get("status") == "completed" and r.get("conclusion") == "failure"
               and r.get("event") == "push" and r.get("run_attempt") == 1)]
    if not active:
        return "unavailable"
    run_id = max(active, key=lambda r: r.get("run_number", 0))["id"]
    deadline = clock() + budget
    grace_deadline = None
    while clock() < deadline:
        run = get(f"{prefix}/actions/runs/{run_id}")
        if run.get("head_sha") != source or run.get("head_branch") != "master":
            return "unavailable"
        if run.get("status") in ("queued", "in_progress"):
            sleep(min(20, max(0, deadline - clock())))
            continue
        if run.get("status") != "completed":
            return "unavailable"
        if run.get("conclusion") == "success":
            record(run_id)
            return "success"
        if run.get("run_attempt") != 1 or run.get("event") != "push":
            return "unavailable"
        if grace_deadline is None:
            jobs = get(f"{prefix}/actions/runs/{run_id}/attempts/1/jobs?per_page=100")["jobs"]
            if len(jobs) >= 100:
                return "unavailable"
            annotations = {j["id"]: get(f"{prefix}/check-runs/{j['id']}/annotations?per_page=100")
                           for j in jobs if j.get("conclusion") == "failure"}
            if not eligible(run, jobs, annotations, source):
                return "unavailable"
            # The separate trusted retry workflow requests the rerun. Observe it
            # briefly without issuing a duplicate request.
            grace_deadline = min(deadline, clock() + 180)
        if clock() >= grace_deadline:
            return "retry-not-observed"
        sleep(min(20, max(0, grace_deadline - clock())))
    return "wait-budget-exhausted"


if __name__ == "__main__":
    try:
        def record(run_id):
            if type(run_id) is not int or run_id < 1:
                raise ValueError("Invalid observed run ID")
            with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
                print(f"run_id={run_id}", file=output)
        result = observe(os.environ["GITHUB_REPOSITORY"], os.environ["SOURCE_COMMIT"], record=record)
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
        print(f"Fast CI observation unavailable ({type(error).__name__}); using verified clean fallback.")
    else:
        print(f"Fast CI observation: {result}. Artifact provenance remains independently verified.")
