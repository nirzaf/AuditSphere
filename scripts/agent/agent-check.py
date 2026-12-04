#!/usr/bin/env python3
"""Bounded task packets and opt-in focused verification; no provisioning or reset commands."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import shlex
import signal
import subprocess
import sys
import tempfile
import time

from agent_check_evidence import (compare_reports, failure_excerpt, finite_nonnegative,
                                 parse_trx, sanitize)

ROOT = Path(__file__).resolve().parents[2]
CATALOG = ROOT / 'docs/testing/agent-check-capabilities.json'


def invoke(argv, timeout=15, env=None):
    started = time.monotonic()
    with tempfile.TemporaryFile(mode='w+b') as log:
        try:
            process = subprocess.Popen(argv, cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT,
                                       start_new_session=(os.name != 'nt'))
        except OSError:
            return {'exitCode': 127, 'seconds': 0, 'output': 'Command unavailable; check the pinned tool installation.'}
        try:
            code = process.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            if os.name != 'nt':
                try:
                    os.killpg(process.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
            else:
                process.kill()
            process.wait()
            code = 124
        log.seek(0, os.SEEK_END)
        size = log.tell()
        log.seek(max(0, size - 100000))
        output = sanitize(log.read().decode('utf-8', errors='replace'))
    return {'exitCode': code, 'seconds': round(time.monotonic() - started, 3), 'output': output}


def source_state(paths):
    return {p: hashlib.sha256((ROOT / p).read_bytes()).hexdigest() if (ROOT / p).is_file() else None for p in paths}


def source_snapshot():
    # Include HTML, SCSS, configuration and newly added files, not just C#/TS.
    paths = subprocess.check_output(['git', 'ls-files', '-z', '--cached', '--others', '--exclude-standard'], cwd=ROOT).decode().split('\0')
    return source_state(sorted(set(p for p in paths if p)))


def google_chrome_executable():
    for executable in ('google-chrome', 'google-chrome-stable', 'chrome', 'chrome.exe'):
        resolved = shutil.which(executable)
        if resolved:
            return resolved
    candidates = []
    if sys.platform == 'darwin':
        candidates.extend([
            Path('/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'),
            Path.home() / 'Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
        ])
    elif os.name == 'nt':
        for key in ('PROGRAMFILES', 'PROGRAMFILES(X86)', 'LOCALAPPDATA'):
            base = os.environ.get(key)
            if base:
                candidates.append(Path(base) / 'Google/Chrome/Application/chrome.exe')
    return next((str(path) for path in candidates if path.is_file()), None)


def check_command(check, results='<TEMP_RESULTS>'):
    if check['kind'] == 'dotnet':
        return ['dotnet', 'test', check['project'], '--no-restore', '--configuration', 'Release', '--maxcpucount:1', '--filter', check['filter'], '--logger', 'trx', '--results-directory', str(results)]
    return ['npm', '--prefix', 'src/AuditSphereOps.Ui', 'run', 'test:ci', '--', '--include', check['include']]


def test_database_role():
    role = os.environ.get('AUDITSPHERE_TEST_DB_ROLE', 'postgres')
    return role if re.fullmatch(r'[A-Za-z_][A-Za-z0-9_]{0,62}', role) else None


def test_environment():
    env = os.environ.copy()
    role = test_database_role() or 'postgres'
    env.update({'DOTNET_ENVIRONMENT': 'Test', 'ASPNETCORE_ENVIRONMENT': 'Test', 'ExternalEffects__Enabled': 'false', 'Application__AllowSimulationAdapters': 'true', 'DevelopmentIdentity__Enabled': 'false',
                'AUDITSPHERE_TEST_CONNECTION': f'Host=127.0.0.1;Port=5433;Database=auditsphere_tests;Username={role}'})
    for key in ('AUDITSPHERE_BROWSER_FIXTURE_READY_FILE', 'AUDITSPHERE_BROWSER_FIXTURE_RELEASE_FILE',
                'E2E_ADMIN_CONNECTION'):
        env.pop(key, None)
    return env


def prepare_browser(checks, timeout):
    if not any(c.get('browser') for c in checks):
        return []
    argv = ['npm', '--prefix', 'src/AuditSphereOps.Ui', 'run', 'build']
    env = test_environment()
    env['NG_BUILD_MAX_WORKERS'] = '2'
    print('Preparing current Angular bundle for the selected browser cohort…', file=sys.stderr, flush=True)
    result = invoke(argv, timeout, env)
    return [{'name': 'Current Angular browser bundle', 'command': argv, 'status': 'PASS' if result['exitCode'] == 0 else 'FAIL',
             'exitCode': result['exitCode'], 'seconds': result['seconds'],
             'failureEvidence': failure_excerpt(result['output']) if result['exitCode'] else []}]


def write_report(path, content):
    path.parent.mkdir(parents=True, exist_ok=True)
    # Exclusive creation also protects against two concurrently requested reports.
    with path.open('x', encoding='utf-8') as file:
        file.write(content)


def preflight(packet, checks):
    results = []
    def record(name, ok, action):
        results.append({'name': name, 'status': 'PASS' if ok else 'BLOCKED', 'action': '' if ok else action})
    paths = packet['owningFiles'] + packet['documents'] + [c['testFile'] for c in checks] + [f['source'] for f in packet.get('fixtures', [])]
    record('Packet references', all((ROOT / p).is_file() for p in paths), 'Update the packet to name existing source, task and test files.')
    kinds = {c['kind'] for c in checks}
    if 'dotnet' in kinds:
        pinned = json.loads((ROOT / 'global.json').read_text())['sdk']['version']
        sdk = invoke(['dotnet', '--version'])
        record('Pinned .NET SDK', sdk['exitCode'] == 0 and sdk['output'].strip() == pinned, 'Install the SDK pinned in global.json; the runner never installs it.')
        projects = {c['project'] for c in checks if c['kind'] == 'dotnet'}
        record('Restored .NET dependencies', all((ROOT / Path(p).parent / 'obj/project.assets.json').is_file() for p in projects), 'Run dotnet restore AuditSphereOps.slnx --locked-mode from the repository root.')
        ef_version = json.loads((ROOT / '.config/dotnet-tools.json').read_text())['tools']['dotnet-ef']['version']
        ef = invoke(['dotnet', 'ef', '--version'])
        record('Pinned EF tool', ef['exitCode'] == 0 and bool(re.search(r'(?<![\d.])' + re.escape(ef_version) + r'(?![\d.])', ef['output'])), 'Run dotnet tool restore from the repository root.')
    if 'angular' in kinds or any(c.get('browser') for c in checks):
        node = invoke(['node', '--version'])
        pinned = (ROOT / 'src/AuditSphereOps.Ui/.nvmrc').read_text().strip()
        record('Pinned Node', node['exitCode'] == 0 and node['output'].strip().lstrip('v') == pinned, 'Select the Node version in src/AuditSphereOps.Ui/.nvmrc.')
        record('Installed Angular dependencies', (ROOT / 'src/AuditSphereOps.Ui/node_modules/@angular/cli/bin/ng.js').is_file(), 'Run npm --prefix src/AuditSphereOps.Ui ci; the runner never installs packages.')
    unsafe = any(os.environ.get(k, '').lower() == 'true' for k in ['ExternalEffects__Enabled', 'DevelopmentIdentity__Enabled'])
    record('Safe test configuration', not unsafe, 'Use a clean local test shell with external effects and development identity disabled.')
    if any(c.get('database') for c in checks):
        connection = os.environ.get('AUDITSPHERE_TEST_CONNECTION', '')
        # Refuse overrides rather than partially parsing credential-bearing Npgsql strings.
        role = test_database_role()
        record('Test database target', not connection and role is not None, 'Unset AUDITSPHERE_TEST_CONNECTION. The runner uses 127.0.0.1:5433/auditsphere_tests. AUDITSPHERE_TEST_DB_ROLE may name an existing local role using letters, digits and underscores.')
        pg_home = Path(os.environ.get('PGSQL_HOME', '/opt/homebrew/opt/postgresql@19/bin'))
        psql = shutil.which('psql') or str(pg_home / ('psql.exe' if os.name == 'nt' else 'psql'))
        env = os.environ.copy()
        for k in list(env):
            if k.startswith('PG'):
                env.pop(k, None)
        env['PGCONNECT_TIMEOUT'] = '5'
        db = invoke([psql, '-X', '-w', '-h', '127.0.0.1', '-p', '5433', '-U', role or 'postgres', '-d', 'auditsphere_tests', '-Atqc', 'show server_version_num'], env=env)
        observed = db['output'].strip() if db['exitCode'] == 0 and db['output'].strip().isdigit() else 'unavailable'
        major_version_19 = observed.isdigit() and 190000 <= int(observed) < 200000
        record('PostgreSQL 19 test database', major_version_19, 'Make a PostgreSQL 19.x auditsphere_tests database reachable on port 5433. No database is created, reset or migrated by preflight.')
        results[-1]['observedVersionNumber'] = observed
        if db['exitCode'] != 0:
            denied = any(term in db['output'].lower() for term in ['operation not permitted', 'permission denied'])
            results[-1]['failureKind'] = 'SOCKET_ACCESS_DENIED' if denied else 'CONNECTION_UNVERIFIED'
            results[-1]['action'] = ('This process is denied local test-socket access. Run preflight in a permitted local shell; do not recreate or reset the database.' if denied else 'Test connection was not verified in this environment. Check local service, authentication and socket access without resetting data.')
    if any(c.get('browser') for c in checks):
        overrides = any(os.environ.get(k) for k in ('AUDITSPHERE_TEST_ARTIFACTS_ROOT', 'AUDITSPHERE_TEST_REPOSITORY_ROOT'))
        record('Browser host source', not overrides, 'Unset alternate E2E repository/artifact roots; this packet must build and serve the current checkout.')
        record('Angular browser bundle', (ROOT / 'src/AuditSphereOps.Ui/dist/auditsphere-ui/browser/index.html').is_file(), 'Build the current Angular UI before browser journeys; the fixtures serve the built bundle.')
        browser = os.environ.get('E2E_BROWSER', '').strip().lower()
        record('Google Chrome selected', browser in ('', 'chrome'), 'Unset E2E_BROWSER or set it to chrome; other browser engines are unsupported.')
        record('Google Chrome installed', google_chrome_executable() is not None, 'Install Google Chrome using the approved system package; the runner never downloads browsers.')
    return results


def execute_check(check, timeout):
    with tempfile.TemporaryDirectory(prefix='auditsphere-agent-check-') as results:
        argv = check_command(check, results)
        run = invoke(argv, timeout, test_environment())
        if check['kind'] == 'dotnet':
            evidence = parse_trx(Path(results))
        else:
            summaries = re.findall(r'(?m)^\s*Tests\s+([^\n]+)', run['output'])
            summary = summaries[-1] if summaries else ''
            def total(outcome):
                return sum(int(n) for n in re.findall(r'(\d+) ' + outcome, summary))
            passed, failed = total('passed'), total('failed')
            evidence = dict(executedTests=passed + failed, passedTests=passed, failedTests=failed, skippedTests=total('skipped'), failures=[], resultErrors=[])
        count = evidence['executedTests']
        ok = run['exitCode'] == 0 and count > 0 and evidence['passedTests'] == count and not evidence['resultErrors'] and not evidence['failures'] and not evidence['skippedTests']
        socket_denied = run['exitCode'] != 0 and re.search(r'(?is)(?:socket|bind|listen).{0,200}(?:permission denied|operation not permitted)|(?:permission denied|operation not permitted).{0,200}(?:socket|bind|listen)', run['output'])
        kind = ('TIMEOUT' if run['exitCode'] == 124 else 'SOCKET_ACCESS_DENIED' if socket_denied else 'INVALID_RESULT' if evidence['resultErrors'] else
                'NO_EXECUTED_TESTS' if count == 0 else 'SKIPPED_TESTS' if evidence['skippedTests'] else 'TEST_FAILURE' if evidence['passedTests'] != count or evidence['failures'] else
                'COMMAND_FAILURE' if run['exitCode'] != 0 else None)
        return {'name': check['name'], 'command': check_command(check), 'status': 'PASS' if ok else 'FAIL',
                'exitCode': run['exitCode'], **evidence, 'seconds': run['seconds'], 'failureKind': kind,
                'failureEvidence': failure_excerpt(run['output']) if not ok else [],
                'diagnostic': 'Run the focused command in a permitted local shell; no database reset is needed.' if kind == 'SOCKET_ACCESS_DENIED' else 'Timed out; command group terminated.' if kind == 'TIMEOUT' else
                'No executed-test evidence; zero matches cannot pass.' if count == 0 else ''}


def validate_catalog(catalog):
    if catalog.get('schemaVersion') != 2 or not catalog.get('capabilities'):
        raise ValueError('Unsupported or empty capability catalog.')
    for packet in catalog['capabilities'].values():
        paths = packet['owningFiles'] + packet['documents'] + [f['source'] for f in packet['fixtures']]
        names = [c['name'] for c in packet['checks']]
        if not names or len(names) != len(set(names)):
            raise ValueError('Check names must be unique within a packet.')
        coverage = packet['verificationCoverage']
        if sorted(c['criterion'] for c in coverage) != sorted(packet['acceptanceCriteria']):
            raise ValueError('Every acceptance criterion needs an explicit evidence mapping.')
        for item in coverage:
            if not set(item['checks']).issubset(names) or (not item['checks'] and not item.get('limitation')):
                raise ValueError('Coverage must name packet checks or state the missing evidence.')
        for check in packet['checks']:
            if check['layer'] not in ('unit', 'api', 'browser') or (check['layer'] == 'browser') != bool(check.get('browser')):
                raise ValueError('Check layer and browser prerequisite must agree.')
            paths.append(check['testFile'])
            if check['kind'] == 'dotnet':
                paths.append(check['project'])
                if check['filter'] != 'FullyQualifiedName~' + Path(check['testFile']).stem:
                    raise ValueError('A .NET pilot must select its named test class.')
            elif check['kind'] == 'angular':
                if check['testFile'] != 'src/AuditSphereOps.Ui/' + check['include']:
                    raise ValueError('Angular test selection must match its packet file.')
            else:
                raise ValueError('Unsupported check kind.')
        for path in paths:
            resolved = (ROOT / path).resolve()
            if Path(path).is_absolute() or not resolved.is_relative_to(ROOT) or not resolved.is_file():
                raise ValueError('Packet references must name existing repository files.')
        for check in packet['checks']:
            if check['kind'] == 'dotnet' and not re.search(r'\bclass\s+' + re.escape(Path(check['testFile']).stem) + r'\b', (ROOT / check['testFile']).read_text()):
                raise ValueError('Named .NET test class no longer exists in its packet file.')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('capability', nargs='?')
    parser.add_argument('--list', action='store_true')
    parser.add_argument('--validate-catalog', action='store_true')
    parser.add_argument('--run', action='store_true', help='Opt in to tests; existing fixtures write disposable test databases and build outputs.')
    parser.add_argument('--browser', action='store_true', help='Include mapped synthetic Playwright journeys.')
    parser.add_argument('--layer', choices=['unit', 'api', 'browser'], help='Select one explicit layer instead of the default unit/API cohort.')
    parser.add_argument('--report', type=Path, help='Explicitly save sanitized JSON evidence.')
    parser.add_argument('--json', action='store_true', help='Print machine-readable evidence instead of the compact task packet.')
    parser.add_argument('--timeout', type=int, default=600)
    parser.add_argument('--discovery-seconds', type=float)
    parser.add_argument('--editing-seconds', type=float)
    parser.add_argument('--rework-count', type=int)
    parser.add_argument('--acceptance-regressions', type=int, help='Observed regressions from independent acceptance; omit when not measured.')
    parser.add_argument('--measurement-context', help='Stable task/environment label for comparable pilot runs; do not include private data.')
    parser.add_argument('--compare', nargs=2, type=Path, metavar=('BASELINE', 'CANDIDATE'), help='Read two saved reports and compare the same measured task/cohort without executing checks.')
    args = parser.parse_args()
    if args.report:
        # Explicit reports may never overwrite source, configuration or other evidence.
        destination = args.report.resolve()
        if not destination.is_relative_to(ROOT / 'artifacts/agent-check') or destination.exists():
            parser.error('Use a new report file under artifacts/agent-check/; existing evidence is never overwritten.')
    if args.compare:
        if args.capability or args.run or args.browser or args.layer or args.list or args.validate_catalog:
            parser.error('--compare is a read-only standalone operation.')
        try:
            if any(p.stat().st_size > 2_000_000 for p in args.compare):
                raise ValueError('Comparison reports exceed the supported size.')
            reports = [json.loads(p.read_text()) for p in args.compare]
            if not all(isinstance(r, dict) for r in reports):
                raise ValueError('Expected runner report objects.')
            comparison = compare_reports(*reports)
        except (OSError, ValueError, TypeError, AttributeError):
            parser.error('Could not read valid runner reports for comparison.')
        output = json.dumps(comparison, indent=2, allow_nan=False) + '\n'
        if args.report:
            write_report(args.report, output)
        print(output, end='')
        return 0 if comparison['status'] == 'COMPARABLE' else 1
    catalog = json.loads(CATALOG.read_text())
    try:
        validate_catalog(catalog)
    except (KeyError, ValueError, OSError) as error:
        parser.error(str(error))
    if args.validate_catalog:
        print(f"Validated {len(catalog['capabilities'])} capability packets and their repository references.")
        return 0
    if args.list:
        print('\n'.join(f"{key}: {value['purpose']}" for key, value in catalog['capabilities'].items()))
        return 0
    if args.capability not in catalog['capabilities']:
        parser.error('Choose a capability from --list.')
    if args.timeout < 1 or any(x is not None and not finite_nonnegative(x) for x in [args.discovery_seconds, args.editing_seconds, args.rework_count, args.acceptance_regressions]):
        parser.error('Timeout must be positive; measurements must be finite and non-negative.')
    if args.layer and args.browser:
        parser.error('Choose --layer or --browser, not both.')
    if args.measurement_context and (len(args.measurement_context) > 160 or sanitize(args.measurement_context) != args.measurement_context or not re.fullmatch(r'[\w .:/-]+', args.measurement_context)):
        parser.error('Use a short non-sensitive task/environment label for --measurement-context.')
    packet = catalog['capabilities'][args.capability]
    checks = [c for c in packet['checks'] if (c['layer'] == args.layer if args.layer else args.browser or not c.get('browser'))]
    if not checks:
        parser.error('This packet has no checks in the selected layer.')
    commit = invoke(['git', 'rev-parse', 'HEAD'])['output'].strip()
    dirty = invoke(['git', 'status', '--porcelain'])['output'].splitlines()
    paths = packet['owningFiles'] + packet['documents'] + [f['source'] for f in packet['fixtures']] + [c['testFile'] for c in checks] + ['docs/testing/agent-check-capabilities.json', 'scripts/agent/agent-check.py', 'scripts/agent/agent_check_evidence.py']
    before = source_state(paths)
    fingerprint_before = source_snapshot()
    start = time.monotonic()
    prerequisites = preflight(packet, checks)
    preflight_seconds = round(time.monotonic() - start, 3)
    blocked = any(p['status'] != 'PASS' for p in prerequisites)
    runs = []
    preparations = []
    if args.run and not blocked:
        preparations = prepare_browser(checks, args.timeout)
        if all(p['status'] == 'PASS' for p in preparations):
            for check in checks:
                print(f"Checking {check['name']}…", file=sys.stderr, flush=True)
                runs.append(execute_check(check, args.timeout))
                if runs[-1]['status'] != 'PASS':
                    break
    fingerprint_after = source_snapshot()
    unchanged = fingerprint_before == fingerprint_after and before == source_state(paths) and commit == invoke(['git', 'rev-parse', 'HEAD'])['output'].strip() and dirty == invoke(['git', 'status', '--porcelain'])['output'].splitlines()
    status = 'BLOCKED_PREREQUISITES' if blocked else 'PREFLIGHT_READY' if not args.run else 'SOURCE_CHANGED' if not unchanged else 'FOCUSED_CHECKS_PASSED' if len(runs) == len(checks) and all(r['status'] == 'PASS' for r in runs) else 'CHECKS_FAILED'
    run_states = {r['name']: r['status'] for r in runs}
    coverage = []
    for item in packet['verificationCoverage']:
        state = 'MAPPED_CHECKS_PASSED' if item['checks'] and all(run_states.get(n) == 'PASS' for n in item['checks']) else 'NOT_VERIFIED'
        coverage.append({**item, 'status': state if unchanged else 'SOURCE_CHANGED'})
    report = {
        'schemaVersion': 2,
        'capability': args.capability,
        'selection': args.layer or ('unit-api-browser' if args.browser else 'unit-api'),
        'status': status,
        'recordedAtUtc': datetime.now(timezone.utc).isoformat(),
        'sourceCommit': commit,
        'testedCommit': commit if unchanged and not dirty and any(r['executedTests'] > 0 for r in runs) else None,
        'workingTreeChanges': dirty,
        'sourceUnchangedDuringRun': unchanged,
        'sourceHashes': before,
        'sourceTreeDigest': hashlib.sha256(json.dumps(fingerprint_before, sort_keys=True).encode()).hexdigest(),
        'changedDuringRun': [p for p in sorted(fingerprint_before.keys() | fingerprint_after.keys())
                             if fingerprint_before.get(p) != fingerprint_after.get(p)],
        'cohort': [{'name': c['name'], 'layer': c['layer'], 'command': check_command(c),
                    'testFile': c['testFile'], 'testSourceHash': before[c['testFile']]} for c in checks],
        'omittedChecks': [c['name'] for c in packet['checks'] if c not in checks],
        'coverage': coverage,
        'measurementContext': args.measurement_context,
        'packet': packet,
        'prerequisites': prerequisites,
        'preparations': preparations,
        'checks': runs,
        'unexecutedChecks': [c['name'] for c in checks[len(runs):]],
        'metrics': {
            'preflightSeconds': preflight_seconds,
            'testWaitSeconds': round(sum(r['seconds'] for r in runs + preparations), 3),
            'environmentFailures': sum(p['status'] == 'BLOCKED' for p in prerequisites),
            'discoverySeconds': args.discovery_seconds,
            'editingSeconds': args.editing_seconds,
            'reworkCount': args.rework_count,
            'acceptanceRegressions': args.acceptance_regressions
        },
        'fullReleaseGate': 'NOT_RUN — retain AGENTS.md section 3 and independent acceptance',
        'externalAcceptance': 'NOT_VERIFIED — see docs/execution/status.json externalGates',
        'assumptions': [
            'Focused checks do not prove capability completion.',
            'Existing owned fixtures create disposable synthetic test databases; preflight never resets or migrates databases.',
            'No raw command logs are retained. Failure excerpts are bounded and sanitized; inspect before sharing.',
            'Dirty-tree results identify the base commit plus source hashes; testedCommit is populated only for a stable clean-tree execution.',
            'Explicit browser execution rebuilds the current UI before starting owned journeys; preflight alone cannot prove bundle freshness.'
        ]
    }
    output = json.dumps(report, indent=2, allow_nan=False) + '\n'
    if args.report:
        write_report(args.report, output)
    if args.json:
        print(output, end='')
    else:
        print(f"{args.capability}: {status} · source {commit[:12]}")
        print(packet['purpose'])
        for label, values in [('Owning files', packet['owningFiles']), ('Invariants', packet['invariants']), ('Acceptance', packet['acceptanceCriteria']), ('Task and authority references', packet['documents'])]:
            print(label + ':')
            for value in values:
                print('  ' + value)
        print('Synthetic fixtures:')
        for fixture in packet['fixtures']:
            print('  ' + fixture['source'])
            print('    Actors: ' + '; '.join(fixture['actors']))
            print('    States: ' + '; '.join(fixture['states']))
            print('    Recreate: ' + fixture['entrypoint'])
        for prerequisite in prerequisites:
            print(f"  {prerequisite['status']}: {prerequisite['name']}" + (' — ' + prerequisite['action'] if prerequisite['action'] else ''))
        for check in checks:
            print('  Selected: ' + shlex.join(check_command(check)))
        for name in report['omittedChecks']:
            print('  Omitted: ' + name)
        for preparation in preparations:
            print(f"  {preparation['status']}: {preparation['name']} · {preparation['seconds']}s")
            for line in preparation['failureEvidence']:
                print('    ' + line)
        for run in runs:
            print(f"  {run['status']}: {run['name']} · {run['executedTests']} test(s) · {run['seconds']}s")
            for line in run['failureEvidence']:
                print('    ' + line)
            for failure in run['failures']:
                print('    ' + failure['test'] + ': ' + failure['assertion'])
                if failure['requestIds']:
                    print('    Request/trace IDs: ' + ', '.join(failure['requestIds']))
        for item in coverage:
            print('  ' + item['status'] + ': ' + item['criterion'])
        print('Full release gate and live acceptance: NOT_RUN / NOT_VERIFIED')
        if args.report:
            print('Evidence: ' + str(args.report.resolve()))
    return 0 if status in ('PREFLIGHT_READY', 'FOCUSED_CHECKS_PASSED') else 1


if __name__ == '__main__':
    raise SystemExit(main())
