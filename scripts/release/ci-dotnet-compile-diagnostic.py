#!/usr/bin/env python3
"""Run the Release build with fixed-field process-tree and host-resource samples."""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

_PROJECT_NAME = re.compile(r"^[A-Za-z0-9._-]{1,128}$")


def _timestamp() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds").replace("+00:00", "Z")


def _key_values(path: str, keys: tuple[str, ...]) -> dict[str, int | None]:
    values: dict[str, int | None] = {key: None for key in keys}
    try:
        for line in Path(path).read_text(encoding="utf-8").splitlines():
            fields = line.replace(":", " ").split()
            if len(fields) >= 2 and fields[0] in values:
                try:
                    values[fields[0]] = int(fields[1])
                except ValueError:
                    pass
    except OSError:
        pass
    return values


def _process_fields(path: Path) -> tuple[int, int] | None:
    """Return parent PID and CPU ticks from /proc/PID/stat."""
    try:
        stat = path.read_text(encoding="utf-8")
        closing = stat.rfind(")")
        if closing < 0:
            return None
        # The list starts at stat field 3 (state); ppid is field 4, utime/stime 14/15.
        fields = stat[closing + 2 :].split()
        if len(fields) <= 12:
            return None
        return int(fields[1]), int(fields[11]) + int(fields[12])
    except (OSError, ValueError, IndexError):
        return None


def _rss_kib(pid: int) -> int | None:
    try:
        for line in Path(f"/proc/{pid}/status").read_text(encoding="utf-8").splitlines():
            if line.startswith("VmRSS:"):
                return int(line.split()[1])
    except (OSError, ValueError, IndexError):
        pass
    return None


def _compiler_project(pid: int) -> str | None:
    """Read only the compiler output assembly name; never emit command lines."""
    try:
        args = Path(f"/proc/{pid}/cmdline").read_bytes().split(b"\0")
    except OSError:
        return None
    decoded = [arg.decode("utf-8", errors="replace") for arg in args if arg]
    if not any(arg.endswith("/csc.dll") or arg == "csc.dll" for arg in decoded):
        return None
    for arg in decoded:
        if arg.lower().startswith(("/out:", "-out:")):
            output = arg.split(":", 1)[1].strip('"')
            name = Path(output).name
            return name if _PROJECT_NAME.fullmatch(name) else "unknown-assembly"
    return "unknown-assembly"


def _process_snapshot() -> tuple[dict[int, tuple[int, int]], dict[int, list[int]]]:
    """Read process parent/CPU state and build a parent-to-child index."""
    processes: dict[int, tuple[int, int]] = {}
    try:
        for entry in Path("/proc").iterdir():
            if not entry.name.isdigit():
                continue
            fields = _process_fields(entry / "stat")
            if fields is not None:
                processes[int(entry.name)] = fields
    except OSError:
        return {}, {}

    children: dict[int, list[int]] = {}
    for pid, (parent_pid, _) in processes.items():
        children.setdefault(parent_pid, []).append(pid)
    return processes, children


def _tree_members(root_pids: list[int], processes: dict[int, tuple[int, int]], children: dict[int, list[int]]) -> set[int]:
    """Find process roots and descendants, including those in a different process group."""
    members: set[int] = set()
    pending = list(root_pids)
    seen: set[int] = set()
    while pending:
        pid = pending.pop()
        if pid in seen:
            continue
        seen.add(pid)
        if pid in processes:
            members.add(pid)
        pending.extend(children.get(pid, ()))
    return members


def _tree_metrics(members: set[int], processes: dict[int, tuple[int, int]]) -> tuple[int, int, int]:
    rss = 0
    cpu_ticks = 0
    for pid in members:
        _, ticks = processes[pid]
        current_rss = _rss_kib(pid)
        if current_rss is not None:
            rss += current_rss
        cpu_ticks += ticks
    return rss, cpu_ticks, len(members)


def _compiler_processes(processes: dict[int, tuple[int, int]]) -> dict[int, str]:
    """Find active Roslyn csc processes even when an MSBuild server owns them."""
    projects: dict[int, str] = {}
    for pid in processes:
        project = _compiler_project(pid)
        if project is not None:
            projects[pid] = project
    return projects


def _memory() -> tuple[dict[str, int | None], dict[str, int | None], dict[str, int | None]]:
    host = _key_values("/proc/meminfo", ("MemTotal", "MemAvailable", "SwapTotal", "SwapFree"))
    vm = _key_values("/proc/vmstat", ("oom_kill",))
    cgroup = _key_values(
        "/sys/fs/cgroup/memory.events.local", ("low", "high", "max", "oom", "oom_kill")
    )
    if all(value is None for value in cgroup.values()):
        cgroup = _key_values("/sys/fs/cgroup/memory.events", ("low", "high", "max", "oom", "oom_kill"))
    return host, vm, cgroup


def _delta(current: int | None, baseline: int | None) -> int | None:
    if current is None or baseline is None:
        return None
    return max(0, current - baseline)


def _sample_record(
    root_pid: int,
    elapsed: float,
    clock_ticks: int,
    baseline_vm: int | None,
    baseline_cgroup: dict[str, int | None],
) -> tuple[dict[str, object], dict[str, int | None], dict[str, int | None]]:
    processes, children = _process_snapshot()
    build_members = _tree_members([root_pid], processes, children)
    build_rss, build_cpu_ticks, build_process_count = _tree_metrics(build_members, processes)
    compiler_processes = _compiler_processes(processes)
    compiler_members = _tree_members(list(compiler_processes), processes, children)
    rss, cpu_ticks, process_count = _tree_metrics(compiler_members, processes)
    projects = sorted(set(compiler_processes.values()))
    host, vm, cgroup = _memory()
    return ({
        "kind": "DOTNET_COMPILE_RESOURCE_SAMPLE",
        "timestamp_utc": _timestamp(),
        "phase": "RoslynCompiler" if projects else "MSBuild",
        "active_project_assemblies": projects,
        "elapsed_seconds": round(elapsed, 1),
        # The compiler trees are rooted at active csc.dll processes and exclude this Python sampler.
        # Shared pages can count twice when a compiler has child processes.
        "compiler_tree_rss_kib": rss,
        "compiler_tree_process_count": process_count,
        "compiler_tree_cpu_seconds": round(cpu_ticks / clock_ticks, 1),
        "build_process_tree_rss_kib": build_rss,
        "build_process_tree_process_count": build_process_count,
        "build_process_tree_cpu_seconds": round(build_cpu_ticks / clock_ticks, 1),
        "host_mem_available_kib": host.get("MemAvailable"),
        "host_swap_total_kib": host.get("SwapTotal"),
        "host_swap_free_kib": host.get("SwapFree"),
        "host_oom_kill_delta": _delta(vm.get("oom_kill"), baseline_vm),
        "cgroup_memory_events": cgroup,
        "cgroup_oom_delta": _delta(cgroup.get("oom"), baseline_cgroup.get("oom")),
        "cgroup_oom_kill_delta": _delta(cgroup.get("oom_kill"), baseline_cgroup.get("oom_kill")),
    }, vm, cgroup)


def _emit(record: dict[str, object], output: Path, stream: object) -> None:
    line = json.dumps(record, separators=(",", ":"), allow_nan=False)
    with output.open("a", encoding="utf-8") as file:
        file.write(line + "\n")
        file.flush()
    stream.write(line + "\n")
    stream.flush()


def run(args: argparse.Namespace, command: list[str]) -> int:
    if not Path("/proc/self/stat").exists():
        raise RuntimeError("Linux /proc is required for compile diagnostics")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.build_log.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text("", encoding="utf-8")
    started = time.monotonic()
    started_utc = _timestamp()
    clock_ticks = os.sysconf("SC_CLK_TCK")
    _, baseline_vm, baseline_cgroup = _memory()
    try:
        with args.build_log.open("w", encoding="utf-8") as build_log:
            process = subprocess.Popen(command, stdout=build_log, stderr=subprocess.STDOUT, start_new_session=True)
            build_pid = process.pid
            peak_rss = 0
            peak_projects: list[str] = []
            peak_at: str | None = None
            minimum_available: int | None = None
            maximum_swap_used: int | None = None
            previous_cpu_seconds: float | None = None
            previous_emit_at: float | None = None
            previous_emit_cpu: float | None = None
            sample_count = 0
            next_emit = started
            last_vm = baseline_vm
            last_cgroup = baseline_cgroup

            while process.poll() is None:
                now = time.monotonic()
                record, last_vm, last_cgroup = _sample_record(
                    build_pid,
                    now - started,
                    clock_ticks,
                    baseline_vm.get("oom_kill"),
                    baseline_cgroup,
                )
                rss = int(record["compiler_tree_rss_kib"])
                if rss > peak_rss:
                    peak_rss = rss
                    peak_projects = list(record["active_project_assemblies"])
                    peak_at = str(record["timestamp_utc"])
                available = record["host_mem_available_kib"]
                if isinstance(available, int):
                    minimum_available = available if minimum_available is None else min(minimum_available, available)
                total_swap = record["host_swap_total_kib"]
                free_swap = record["host_swap_free_kib"]
                if isinstance(total_swap, int) and isinstance(free_swap, int):
                    used_swap = total_swap - free_swap
                    maximum_swap_used = used_swap if maximum_swap_used is None else max(maximum_swap_used, used_swap)
                cpu_seconds = float(record["compiler_tree_cpu_seconds"])
                if sample_count == 0 or now >= next_emit:
                    record["compiler_tree_peak_rss_kib"] = peak_rss
                    record["compiler_tree_peak_project_assemblies"] = peak_projects
                    record["compiler_tree_peak_timestamp_utc"] = peak_at
                    if previous_emit_at is not None and previous_emit_cpu is not None and now > previous_emit_at:
                        record["compiler_tree_cpu_percent_since_sample"] = round(
                            100.0 * max(0.0, cpu_seconds - previous_emit_cpu) / (now - previous_emit_at), 1
                        )
                    else:
                        record["compiler_tree_cpu_percent_since_sample"] = None
                    _emit(record, args.output, sys.stdout)
                    sample_count += 1
                    next_emit = now + args.interval_seconds
                    previous_emit_at = now
                    previous_emit_cpu = cpu_seconds
                time.sleep(1)

            process.wait()
            end_elapsed = time.monotonic() - started
            final, last_vm, last_cgroup = _sample_record(
                build_pid,
                end_elapsed,
                clock_ticks,
                baseline_vm.get("oom_kill"),
                baseline_cgroup,
            )
            final["phase"] = "BuildComplete"
            final["compiler_tree_peak_rss_kib"] = peak_rss
            final["compiler_tree_peak_project_assemblies"] = peak_projects
            final["compiler_tree_peak_timestamp_utc"] = peak_at
            final["host_mem_available_min_kib"] = minimum_available
            final["host_swap_used_max_kib"] = maximum_swap_used
            final["host_oom_kill_delta"] = _delta(last_vm.get("oom_kill"), baseline_vm.get("oom_kill"))
            final["cgroup_oom_delta"] = _delta(last_cgroup.get("oom"), baseline_cgroup.get("oom"))
            final["cgroup_oom_kill_delta"] = _delta(last_cgroup.get("oom_kill"), baseline_cgroup.get("oom_kill"))
            final["timestamp_utc"] = _timestamp()
            final["started_utc"] = started_utc
            final["build_exit_code"] = process.returncode
            _emit(final, args.output, sys.stdout)

        # Build console output contains the existing MSBuild project/target timing summary.
        sys.stdout.write(args.build_log.read_text(encoding="utf-8", errors="replace"))
        sys.stdout.flush()
    finally:
        # Binary logs may contain evaluated environment/property values; retain only in runner temp.
        try:
            args.binlog.unlink(missing_ok=True)
        except OSError:
            pass
    return process.returncode


def main() -> int:
    if "--" not in sys.argv:
        raise SystemExit("expected diagnostic options followed by -- and the build command")
    separator = sys.argv.index("--")
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--build-log", type=Path, required=True)
    parser.add_argument("--binlog", type=Path, required=True)
    parser.add_argument("--interval-seconds", type=int, default=30)
    args = parser.parse_args(sys.argv[1:separator])
    command = sys.argv[separator + 1 :]
    if not command:
        parser.error("a build command is required after --")
    if not 1 <= args.interval_seconds <= 60:
        parser.error("interval must be 1-60 seconds")
    return run(args, command)


if __name__ == "__main__":
    raise SystemExit(main())
