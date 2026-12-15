#!/usr/bin/env python3
"""Bounded fixed-field Linux runner sampler; no subprocesses, command lines or credentials."""
import json
import os
from collections import defaultdict
from pathlib import Path
import sys
import time
from datetime import datetime, timezone
import re
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen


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


def sample(kind='API_RUNNER_RESOURCES', root_pid=None):
    # Host totals, not a claim about just the test process. Never read /proc/*/cmdline.
    result = {'kind': kind, 'sampler_pid': os.getpid(), 'unix_seconds': int(time.time()),
              'memory_kib': counters('/proc/meminfo', ('MemTotal', 'MemAvailable', 'SwapFree')),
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


def safe_progress_summary(samples):
    def mib(value):
        return 'n/a' if value is None else f'{value / 1024:.0f}'

    rows = [
        'Sanitized process and host resource counters only. No command lines, environment values, or build properties are published.',
        '',
        '| UTC | Phase | Elapsed (s) | Process-tree RSS (MiB) | Peak sampled RSS (MiB) | RAM available (MiB) | Swap free (MiB) | OOM kills host/cgroup | Swap in/out | CPU use/throttled (s) |',
        '| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |',
    ]
    peak_rss = max(
        (item.get('process_tree_rss_kib') for item in samples
         if isinstance(item.get('process_tree_rss_kib'), int)),
        default=None,
    )
    for item in samples[-100:]:
        timestamp = datetime.fromtimestamp(item['unix_seconds'], timezone.utc).isoformat(timespec='seconds')
        memory = item.get('memory_kib', {})
        host_events = item.get('host_vm_events', {})
        cgroup_events = item.get('cgroup_memory_events', {})
        cpu = item.get('cgroup_cpu', {})
        cpu_seconds = None if cpu.get('usage_usec') is None else cpu['usage_usec'] / 1_000_000
        throttled_seconds = None if cpu.get('throttled_usec') is None else cpu['throttled_usec'] / 1_000_000
        line = (
            f"| {timestamp} | {item.get('phase', 'n/a')} | {item.get('elapsed_seconds', 'n/a')} | "
            f"{mib(item.get('process_tree_rss_kib'))} | {mib(peak_rss)} | "
            f"{mib(memory.get('MemAvailable'))} | {mib(memory.get('SwapFree'))} | "
            f"{host_events.get('oom_kill', 'n/a')}/{cgroup_events.get('oom_kill', 'n/a')} | "
            f"{host_events.get('pswpin', 'n/a')}/{host_events.get('pswpout', 'n/a')} | "
            f"{cpu_seconds if cpu_seconds is not None else 'n/a'}/"
            f"{throttled_seconds if throttled_seconds is not None else 'n/a'} |"
        )
        rows.append(line)
    return '\n'.join(rows)


def publish_progress(samples, repository, check_run_id, token):
    if not re.fullmatch(r'[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+', repository or ''):
        raise ValueError('Invalid repository identifier for progress telemetry')
    if not re.fullmatch(r'[1-9][0-9]{0,17}', check_run_id or ''):
        raise ValueError('Invalid check run identifier for progress telemetry')
    body = json.dumps({
        'output': {
            'title': 'Sanitized .NET compiler resource progress',
            'summary': safe_progress_summary(samples),
        },
    }).encode('utf-8')
    request = Request(
        f'https://api.github.com/repos/{repository}/check-runs/{check_run_id}',
        data=body,
        method='PATCH',
        headers={
            'Accept': 'application/vnd.github+json',
            'Authorization': f'Bearer {token}',
            'Content-Type': 'application/json',
            'User-Agent': 'AuditSphere-dotnet-runner-diagnostic',
            'X-GitHub-Api-Version': '2022-11-28',
        },
    )
    with urlopen(request, timeout=10) as response:
        response.read(1)


def main():
    kind = sys.argv[2] if len(sys.argv) > 2 else 'API_RUNNER_RESOURCES'
    if kind not in ('API_RUNNER_RESOURCES', 'DOTNET_BUILD_RESOURCES', 'E2E_RUNNER_RESOURCES'):
        raise SystemExit('Unsupported resource sample kind')
    interval_seconds = int(sys.argv[3]) if len(sys.argv) > 3 else 60
    if interval_seconds < 1 or interval_seconds > 3600:
        raise SystemExit('Sampler interval must be between one and 3600 seconds')
    root_pid = int(sys.argv[4]) if len(sys.argv) > 4 else os.getppid()
    phase = sys.argv[5] if len(sys.argv) > 5 else None
    start_epoch = int(sys.argv[6]) if len(sys.argv) > 6 else int(time.time())
    parent = os.getppid()
    samples = []
    publish_error_logged = False
    while os.getppid() == parent:
        item = sample(kind, root_pid)
        if phase is not None:
            item['phase'] = phase
            item['elapsed_seconds'] = max(0, int(time.time()) - start_epoch)
        samples.append(item)
        line = json.dumps(item, separators=(',', ':'), allow_nan=False) + '\n'
        try:
            # Both the command artifact and live Actions log retain the same bounded record.
            with open(sys.argv[1], 'a', encoding='utf-8') as output:
                output.write(line)
            print(line, end='', flush=True)
        except (OSError, BrokenPipeError):
            return
        token = os.environ.get('GH_TOKEN')
        check_run_id = os.environ.get('GITHUB_CHECK_RUN_ID')
        repository = os.environ.get('GITHUB_REPOSITORY')
        if token and check_run_id and repository:
            try:
                publish_progress(samples, repository, check_run_id, token)
            except (HTTPError, URLError, TimeoutError, OSError, ValueError) as error:
                # Keep the compiler independent of telemetry availability; never print response bodies or credentials.
                if not publish_error_logged:
                    print(f'::warning::Could not persist a sanitized compiler sample to the check summary ({type(error).__name__}).', flush=True)
                    publish_error_logged = True
        time.sleep(interval_seconds)


if __name__ == '__main__':
    main()
