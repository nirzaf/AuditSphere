#!/usr/bin/env python3
"""Summarize GitHub Actions job and step timings from gh run view JSON.

Usage: gh run view RUN_ID --json status,conclusion,createdAt,updatedAt,headSha,url,attempt,jobs | python3 scripts/release/ci_run_timing.py
Job start offsets include dependency waits and scheduling; they are not pure queue time.
"""
import argparse
from datetime import datetime
import json
import sys


def timestamp(value):
    if not value or value.startswith("0001-"):
        return None
    return datetime.fromisoformat(value.replace("Z", "+00:00"))


def seconds(start, end):
    return round((end - start).total_seconds(), 3) if start and end else None


def summarize(run):
    created = timestamp(run.get("createdAt"))
    rows = []
    for job in run.get("jobs", []):
        start, end = timestamp(job.get("startedAt")), timestamp(job.get("completedAt"))
        steps = []
        for step in job.get("steps", []):
            if step.get("conclusion") == "skipped":
                continue
            steps.append({"name": step["name"], "result": step.get("conclusion") or step.get("status"),
                          "seconds": seconds(timestamp(step.get("startedAt")), timestamp(step.get("completedAt")))})
        rows.append({"name": job["name"], "result": job.get("conclusion") or job.get("status"),
                     # Includes dependency and scheduling waits. GitHub's job-view JSON
                     # does not expose a per-job ready timestamp.
                     "startOffsetSeconds": seconds(created, start),
                     "executionSeconds": seconds(start, end), "steps": steps})
    return {"sha": run.get("headSha"), "url": run.get("url"), "attempt": run.get("attempt"),
            "result": run.get("conclusion") or run.get("status"),
            "wallSeconds": seconds(created, timestamp(run.get("updatedAt")))
            if run.get("status") == "completed" else None,
            "observedJobSeconds": round(sum(row["executionSeconds"] or 0 for row in rows), 3),
            "jobs": rows}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", nargs="?", type=argparse.FileType("r"), default=sys.stdin)
    args = parser.parse_args()
    json.dump(summarize(json.load(args.input)), sys.stdout, indent=2)
    print()


if __name__ == "__main__":
    main()
