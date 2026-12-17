"""Controlled shell/sampler checks only; never starts dotnet, PostgreSQL or CI."""
import importlib.util
import json
import os
from pathlib import Path
import signal
import subprocess
import tempfile
import time
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('sampler', ROOT / 'ci-api-resource-sampler.py')
sampler = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sampler)


class SamplerTests(unittest.TestCase):
    def test_missing_fields_and_fixed_keys(self):
        self.assertEqual(sampler.counters('/nonexistent', ('oom',)), {'oom': None})
        sample = sampler.sample()
        self.assertEqual(set(sample), {'kind', 'sampler_pid', 'unix_seconds', 'memory_kib',
            'cgroup_memory_events', 'cgroup_cpu', 'disk_available_bytes', 'host_cpu_ticks', 'host_vm_events',
            'host_process_rss_kib', 'host_process_count', 'process_tree_root_pid',
            'process_tree_rss_kib', 'process_tree_process_count', 'compiler_process_count',
            'compiler_rss_kib', 'compiler_max_process_rss_kib'})
        self.assertGreaterEqual(sample['compiler_process_count'], 0)
        self.assertGreaterEqual(sample['compiler_rss_kib'], sample['compiler_max_process_rss_kib'])
        self.assertEqual(set(sample['host_vm_events']), {'oom_kill', 'pgmajfault', 'pswpin', 'pswpout'})
        self.assertTrue(all(value is None or isinstance(value, int) for value in sample['host_vm_events'].values()))
        json.dumps(sample, allow_nan=False)

    def test_compiler_host_identification_never_logs_arguments(self):
        with tempfile.TemporaryDirectory() as directory:
            cmdline = Path(directory) / 'cmdline'
            cmdline.write_bytes(b'dotnet\0exec\0/sdk/Roslyn/bincore/csc.dll\0secret-token\0')
            self.assertTrue(sampler.is_compiler('dotnet', cmdline))
            cmdline.write_bytes(b'dotnet\0application.dll\0secret-token\0')
            self.assertFalse(sampler.is_compiler('dotnet', cmdline))
            cmdline.write_bytes(b'dotnet\0/sdk/Roslyn/bincore/VBCSCompiler.dll\0')
            self.assertTrue(sampler.is_compiler('dotnet', cmdline))
            self.assertTrue(sampler.is_compiler('csc', '/missing'))
            self.assertFalse(sampler.is_compiler('dotnet', '/missing'))

    def test_process_tree_includes_only_root_descendants_and_can_exclude_sampler(self):
        parents = {10: 1, 11: 10, 12: 11, 13: 1, 14: 10}
        self.assertEqual([10, 11, 12, 14], sampler.process_tree_pids(10, parents))
        self.assertEqual([10, 11, 14], sampler.process_tree_pids(10, parents, exclude={12}))
        self.assertEqual([], sampler.process_tree_pids(99, parents))

    def test_build_label_preserves_resource_fields(self):
        build = sampler.sample('DOTNET_BUILD_RESOURCES')
        self.assertEqual(build['kind'], 'DOTNET_BUILD_RESOURCES')
        self.assertEqual(set(build), set(sampler.sample()))

    def test_environment_secret_is_not_serialized(self):
        sentinel = 'diagnostic-secret-sentinel-do-not-print'
        with patch.dict(os.environ, {'AUDITSPHERE_DIAGNOSTIC_SECRET_SENTINEL': sentinel}):
            rendered = json.dumps(sampler.sample('DOTNET_BUILD_RESOURCES'), allow_nan=False)
        self.assertNotIn(sentinel, rendered)

    def exercise(self, status, cancel=False, enabled=True, project='api', label='Full api test project (no --filter)'):
        with tempfile.TemporaryDirectory() as directory:
            env = dict(os.environ, VERIFICATION_LOG_DIR=directory,
                       TEST_PROJECT_KEY=project if enabled else 'domain', GITHUB_STEP_SUMMARY='')
            command = ['bash', str(ROOT / 'run-verification-step.sh'),
                       label, 'bash', '-c',
                       f'sleep 1; exit {status}']
            child = subprocess.Popen(command, env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            if cancel:
                time.sleep(.5)
                child.send_signal(signal.SIGTERM)
            stdout, stderr = child.communicate(timeout=10)
            self.assertEqual(child.returncode, 143 if cancel else status, stderr.decode())
            records = [json.loads(line) for line in stdout.decode().splitlines() if line.startswith('{"kind":')]
            self.assertEqual(bool(records), enabled)
            for record in records:
                with self.assertRaises(ProcessLookupError):
                    os.kill(record['sampler_pid'], 0)
            if enabled:
                resource_kind = 'E2E_RUNNER_RESOURCES' if project == 'e2e' else 'API_RUNNER_RESOURCES'
                self.assertIn(resource_kind, next(Path(directory).glob('*.log')).read_text())
            return records

    def test_success_reaps_sampler(self):
        self.exercise(0)

    def test_failure_preserves_exit(self):
        self.exercise(7)

    def test_cancellation_reaps_only_sampler(self):
        # Independent sibling survives; no process-group or broad-name kill is permitted.
        sibling = subprocess.Popen(['sleep', '10'])
        try:
            self.exercise(0, cancel=True)
            self.assertIsNone(sibling.poll())
        finally:
            sibling.terminate()
            sibling.wait(timeout=3)

    def test_other_gate_unchanged(self):
        self.exercise(7, enabled=False)

    def test_e2e_shard_records_a_30_second_process_tree_sample(self):
        records = self.exercise(0, project='e2e', label='Verified isolated browser shard 0')
        self.assertEqual('E2E_RUNNER_RESOURCES', records[0]['kind'])
        self.assertGreater(records[0]['process_tree_rss_kib'], 0)
        self.assertGreater(records[0]['process_tree_process_count'], 0)
        self.assertGreater(records[0]['memory_kib']['MemAvailable'], 0)


if __name__ == '__main__':
    unittest.main()
