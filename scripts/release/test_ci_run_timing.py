import unittest
from ci_run_timing import summarize


class TimingTests(unittest.TestCase):
    def test_distinguishes_execution_from_start_offset_and_incomplete_jobs(self):
        run = {"createdAt": "2026-01-01T00:00:00Z", "updatedAt": "2026-01-01T00:02:00Z",
               "status": "completed", "conclusion": "success", "headSha": "abc", "attempt": 1,
               "jobs": [{"name": "compile", "startedAt": "2026-01-01T00:01:00Z",
                         "completedAt": "2026-01-01T00:02:00Z", "conclusion": "success",
                         "steps": [{"name": "build", "startedAt": "2026-01-01T00:01:10Z",
                                    "completedAt": "2026-01-01T00:02:00Z", "conclusion": "success"},
                                   {"name": "unused", "conclusion": "skipped"}]},
                        {"name": "skipped", "conclusion": "skipped", "steps": []}]}
        result = summarize(run)
        self.assertEqual(120, result["wallSeconds"])
        self.assertEqual(60, result["observedJobSeconds"])
        self.assertEqual(60, result["jobs"][0]["startOffsetSeconds"])
        self.assertEqual(50, result["jobs"][0]["steps"][0]["seconds"])
        self.assertIsNone(result["jobs"][1]["executionSeconds"])
        run["status"] = "in_progress"
        self.assertIsNone(summarize(run)["wallSeconds"])


if __name__ == "__main__":
    unittest.main()
