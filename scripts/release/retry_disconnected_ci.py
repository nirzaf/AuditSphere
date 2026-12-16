#!/usr/bin/env python3
"""Retry one trusted master CI run only for a confirmed runner disconnect."""

import json
import os
import subprocess

REPOSITORY = "nirzaf/AuditSphere"
DISCONNECT = "The hosted runner lost communication with the server."


def api(path, method="GET"):
    return json.loads(subprocess.check_output(
        ["gh", "api", "--method", method, f"repos/{REPOSITORY}/{path}"], text=True))


def eligible(run, jobs, annotations, master_sha):
    if (run.get("event") != "push" or run.get("head_branch") != "master"
            or run.get("head_sha") != master_sha or run.get("run_attempt") != 1
            or run.get("status") != "completed" or run.get("conclusion") != "failure"
            or (run.get("head_repository") or {}).get("full_name") != REPOSITORY
            or (run.get("repository") or {}).get("full_name") != REPOSITORY
            or run.get("path") != ".github/workflows/ci.yml"):
        return False
    failed = [job for job in jobs if job.get("conclusion") == "failure"]
    if not failed:
        return False
    # A skipped dependent job is expected. Any other unsuccessful job needs investigation.
    if any(job.get("conclusion") not in ("success", "failure", "skipped") for job in jobs):
        return False
    for job in failed:
        failures = [a for a in annotations.get(job["id"], []) if a.get("annotation_level") == "failure"]
        if (job.get("name") != "Build · .NET Release outputs" or not failures
                or any(not a.get("message", "").startswith(DISCONNECT) for a in failures)
                or any(step.get("conclusion") == "failure" for step in job.get("steps", []))):
            return False
    return True


def main():
    with open(os.environ["GITHUB_EVENT_PATH"], encoding="utf-8") as event_file:
        event = json.load(event_file)
    source = event["workflow_run"]
    if source.get("run_attempt") != 1 or source.get("event") != "push" or source.get("head_branch") != "master":
        print("Retry not applicable.")
        return
    run_id = int(source["id"])
    run = api(f"actions/runs/{run_id}")
    master_sha = api("branches/master")["commit"]["sha"]
    # The CI workflow ID is checked independently of the event payload.
    workflow = api("actions/workflows/ci.yml")
    if run.get("workflow_id") != workflow["id"]:
        raise ValueError("Unexpected workflow identity")
    jobs = api(f"actions/runs/{run_id}/attempts/1/jobs?per_page=100")["jobs"]
    if len(jobs) >= 100:
        raise ValueError("Incomplete job inventory")
    annotations = {job["id"]: api(f"check-runs/{job['id']}/annotations?per_page=100")
                   for job in jobs if job.get("conclusion") == "failure"}
    if not eligible(run, jobs, annotations, master_sha):
        print("No retry: failure is not a confirmed current master runner disconnect.")
        return
    # Re-read immediately before requesting a retry to avoid racing another operator.
    current = api(f"actions/runs/{run_id}")
    if current.get("run_attempt") != 1 or current.get("status") != "completed":
        print("Run has already been retried.")
        return
    subprocess.run(["gh", "api", "--method", "POST",
                    f"repos/{REPOSITORY}/actions/runs/{run_id}/rerun-failed-jobs"], check=True)
    print(f"Requested one retry of CI run {run_id} after confirmed runner communication loss.")


if __name__ == "__main__":
    main()
