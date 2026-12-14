#!/usr/bin/env python3
"""Print a bounded, path-redacted MSBuild performance summary from a replay log."""

from __future__ import annotations

import re
import sys
from pathlib import Path


SECTIONS = (
    "Project Performance Summary:",
    "Target Performance Summary:",
    "Task Performance Summary:",
)
TIME_ROW = re.compile(r"^\s*(\d+(?:\.\d+)?\s*(?:ms|msec|s|sec))\s+(.+?)\s*$", re.IGNORECASE)
PROJECT_FILE = re.compile(r"[^\s\\/]+\.csproj\b", re.IGNORECASE)
SAFE_LABEL = re.compile(r"[^A-Za-z0-9_.-]+")


def summarize(text: str, rows_per_section: int = 20) -> str:
    if rows_per_section < 1 or rows_per_section > 100:
        raise ValueError("rows_per_section must be between 1 and 100")
    lines = text.splitlines()
    output = [
        "MSBuild timing summary (sanitized)",
        "Source: replayed diagnostic binary log; raw log and binary log are not included.",
    ]
    for marker in ("Build succeeded.", "Build FAILED."):
        if marker in lines:
            output.append(f"Outcome: {marker[:-1]}")
            break
    found_any = False
    for section in SECTIONS:
        try:
            index = lines.index(section)
        except ValueError:
            continue
        found_any = True
        output.append("")
        output.append(section)
        count = 0
        for line in lines[index + 1:]:
            if line.strip().endswith("Performance Summary:"):
                break
            match = TIME_ROW.match(line)
            if not match:
                continue
            duration, label = match.groups()
            if section == "Project Performance Summary:":
                project = PROJECT_FILE.search(label)
                if not project:
                    continue
                label = project.group(0)
            else:
                # Target/task identifiers are one token. Drop any following arguments,
                # paths or property text instead of risking disclosure from the binlog.
                label = SAFE_LABEL.sub("?", label.split()[0] if label.split() else "")
            if not label:
                continue
            output.append(f"{duration} {label}")
            count += 1
            if count == rows_per_section:
                break
        if count == 0:
            output.append("No timing rows found.")
    if not found_any:
        output.extend(["", "No project, target, or task performance summary was present in the replay log."])
    return "\n".join(output) + "\n"


def main() -> None:
    if len(sys.argv) != 2:
        raise SystemExit("usage: summarize-msbuild-performance.py REPLAY_LOG")
    try:
        text = Path(sys.argv[1]).read_text(encoding="utf-8", errors="replace")
    except OSError as error:
        raise SystemExit(f"could not read the MSBuild replay log: {error}") from error
    sys.stdout.write(summarize(text))


if __name__ == "__main__":
    main()
