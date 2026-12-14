#!/usr/bin/env python3
"""Bounded fixed-field Linux runner sampler; no subprocesses, command lines or credentials."""
import json
import os
from collections import defaultdict
from pathlib import Path
import sys
import time


def counters(path, keys):
    result = {key: None for key in keys}
    try:
        for line in Path(path).read_text().splitlines():
            parts = line.replace(':', ' ').split()
            if len(parts) >= 2 and parts[0] in result and parts[1].isdigit():
                result[parts[0]] = int(parts[1])
    except (OSError, ValueError):
        pass
    return result


def process_tree_pids(root_pid, parent_by_pid, exclude=()):
    if root_pid is None or root_pid not in parent_by_pid:
        return []
    excluded = set(exclude)
    children = defaultdict(list)
    for pid, parent in parent_by_pid.items():
        children[parent].append(pid)
    result = []
    pending = [root_pid]
    while pending:
        pid = pending.pop()
        if pid in excluded or pid in result:
            continue
        result.append(pid)
        pending.extend(children[pid])
    return sorted(result)


def sample(kind='API_RUNNER_RESOURCES', root_pid=None, phase=None, started_at=None):
    # Host totals, not a claim about just the test process. Never read /proc/*/cmdline.
    sampled_at = int(time.time())
    result = {'kind': kind, 'sampler_pid': os.getpid(), 'unix_seconds': sampled_at,
              'phase': phase,
              'elapsed_seconds': max(0, sampled_at - started_at) if started_at is not None else None,
              'memory_kib': counters('/proc/meminfo', ('MemTotal', 'MemAvailable', 'SwapTotal', 'SwapFree')),
              # Cumulative host counters still help when cgroup OOM counters are unavailable.
              'host_vm_events': counters('/proc/vmstat', ('oom_kill', 'pgmajfault', 'pswpin', 'pswpout')),
              'cgroup_memory_events': counters('/sys/fs/cgroup/memory.events', ('low', 'high', 'max', 'oom', 'oom_kill')),
              'cgroup_cpu': counters('/sys/fs/cgroup/cpu.stat', ('usage_usec', 'nr_throttled', 'throttled_usec'))}
    try:
        disk = os.statvfs('.')
        result['disk_available_bytes'] = disk.f_bavail * disk.f_frsize
    except OSError:
        result['disk_available_bytes'] = None
    try:
        fields = Path('/proc/stat').read_text().splitlines()[0].split()
        result['host_cpu_ticks'] = [int(v) for v in fields[1:9]] if fields[0] == 'cpu' else None
    except (OSError, ValueError, IndexError):
        result['host_cpu_ticks'] = None
    # Aggregate RSS is observational and can double-count shared pages; missing PIDs race normally.
    rss = 0
    count = 0
    parent_by_pid = {}
    rss_by_pid = {}
    try:
        for entry in Path('/proc').iterdir():
            if entry.name.isdigit():
                pid = int(entry.name)
                try:
                    stat = (entry / 'stat').read_text()
                    fields = stat[stat.rfind(')') + 1:].split()
                    parent_by_pid[pid] = int(fields[1])
                except (OSError, ValueError, IndexError):
                    continue
                value = counters(entry / 'status', ('VmRSS',))['VmRSS']
                if value is not None:
                    rss += value
                    count += 1
                    rss_by_pid[pid] = value
        result.update(host_process_rss_kib=rss, host_process_count=count)
    except OSError:
        result.update(host_process_rss_kib=None, host_process_count=None)
    tree = process_tree_pids(root_pid, parent_by_pid, exclude=(os.getpid(),))
    result['process_tree_root_pid'] = root_pid
    result['process_tree_rss_kib'] = sum(rss_by_pid[pid] for pid in tree if pid in rss_by_pid) if tree else None
    result['process_tree_process_count'] = sum(pid in rss_by_pid for pid in tree) if tree else None
    return result


def main():
    kind = sys.argv[2] if len(sys.argv) > 2 else 'API_RUNNER_RESOURCES'
    if kind not in ('API_RUNNER_RESOURCES', 'DOTNET_BUILD_RESOURCES', 'E2E_RUNNER_RESOURCES'):
        raise SystemExit('Unsupported resource sample kind')
    interval_seconds = int(sys.argv[3]) if len(sys.argv) > 3 else 60
    if interval_seconds < 1 or interval_seconds > 3600:
        raise SystemExit('Sampler interval must be between one and 3600 seconds')
    root_pid = int(sys.argv[4]) if len(sys.argv) > 4 else os.getppid()
    phase = sys.argv[5] if len(sys.argv) > 5 else None
    if phase is not None and (not phase.isascii() or not phase.replace('_', '').isalnum() or len(phase) > 64):
        raise SystemExit('Phase must be a bounded ASCII identifier')
    try:
        started_at = int(sys.argv[6]) if len(sys.argv) > 6 else None
    except ValueError as error:
        raise SystemExit('Start time must be Unix seconds') from error
    parent = os.getppid()
    while os.getppid() == parent:
        line = json.dumps(sample(kind, root_pid, phase, started_at), separators=(',', ':'), allow_nan=False) + '\n'
        try:
            # Both the command artifact and live Actions log retain the same bounded record.
            with open(sys.argv[1], 'a', encoding='utf-8') as output:
                output.write(line)
            print(line, end='', flush=True)
        except (OSError, BrokenPipeError):
            return
        time.sleep(interval_seconds)


if __name__ == '__main__':
    main()
