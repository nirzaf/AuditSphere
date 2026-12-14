"""Bounded privacy checks for sanitized MSBuild performance summaries."""
import importlib.util
from pathlib import Path
import unittest

PATH = Path(__file__).with_name('summarize-msbuild-performance.py')
spec = importlib.util.spec_from_file_location('summarize_msbuild_performance', PATH)
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class SummaryTests(unittest.TestCase):
    def test_extracts_project_target_and_task_timings_without_host_paths(self):
        source = """Build succeeded.
Project Performance Summary:
       811 ms /home/runner/work/AuditSphere/AuditSphere/src/AuditSphereOps.Infrastructure/AuditSphereOps.Infrastructure.csproj (1 calls)

Target Performance Summary:
       400 ms CoreCompile (1 calls)

Task Performance Summary:
       390 ms Csc (1 calls)
"""
        summary = module.summarize(source)
        self.assertIn("Outcome: Build succeeded", summary)
        self.assertIn("811 ms AuditSphereOps.Infrastructure.csproj", summary)
        self.assertIn("400 ms CoreCompile", summary)
        self.assertIn("390 ms Csc", summary)
        self.assertNotIn("/home/runner", summary)

    def test_bounds_rows_and_handles_missing_sections(self):
        rows = "\n".join(f"{index} ms Target{index}" for index in range(5))
        source = f"Target Performance Summary:\n{rows}\n"
        summary = module.summarize(source, rows_per_section=2)
        self.assertIn("0 ms Target0", summary)
        self.assertIn("1 ms Target1", summary)
        self.assertNotIn("2 ms Target2", summary)
        self.assertIn("No project, target, or task performance summary", module.summarize("no summary"))

    def test_drops_paths_and_arguments_after_task_identifier(self):
        summary = module.summarize("Task Performance Summary:\n  7 ms Csc /home/runner/private-token\n")
        self.assertIn("7 ms Csc", summary)
        self.assertNotIn("/home/runner", summary)
        self.assertNotIn("private-token", summary)


if __name__ == '__main__':
    unittest.main()
