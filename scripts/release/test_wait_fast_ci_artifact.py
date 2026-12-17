import unittest
from unittest.mock import Mock

from retry_disconnected_ci import DISCONNECT, REPOSITORY
from wait_fast_ci_artifact import observe


class WaitTests(unittest.TestCase):
    def test_waits_for_confirmed_retry_without_requesting_one(self):
        sha = "a" * 40
        base = dict(id=12, head_sha=sha, head_branch="master", event="push", run_number=1,
                    repository={"full_name": REPOSITORY}, head_repository={"full_name": REPOSITORY},
                    path=".github/workflows/ci.yml")
        failed = dict(**base, status="completed", conclusion="failure", run_attempt=1)
        running = dict(**base, status="in_progress", conclusion=None, run_attempt=2)
        passed = dict(**base, status="completed", conclusion="success", run_attempt=2)
        responses = iter([failed, failed, running, passed])
        elapsed = [0]
        def sleep(seconds):
            elapsed[0] += seconds
        def get(path):
            if "/workflows/" in path:
                return {"workflow_runs": [failed]}
            if "/attempts/" in path:
                return {"jobs": [dict(id=1, name="Build · .NET Release outputs", conclusion="failure", steps=[])]}
            if "/annotations" in path:
                return [dict(annotation_level="failure", message=DISCONNECT)]
            return next(responses)
        self.assertEqual("success", observe(REPOSITORY, sha, get=get, clock=lambda: elapsed[0], sleep=sleep))
        self.assertEqual(60, elapsed[0])

    def test_active_compile_can_exceed_previous_wait_budget(self):
        sha = "a" * 40
        base = dict(id=12, head_sha=sha, head_branch="master", event="push", run_number=1,
                    repository={"full_name": REPOSITORY}, head_repository={"full_name": REPOSITORY})
        active = dict(**base, status="in_progress", conclusion=None, run_attempt=1)
        passed = dict(**base, status="completed", conclusion="success", run_attempt=1)
        elapsed = [0]
        recorded = []
        def sleep(seconds):
            elapsed[0] += seconds
        def get(path):
            if "/workflows/" in path:
                return {"workflow_runs": [active]}
            return passed if elapsed[0] >= 6000 else active
        self.assertEqual("success", observe(REPOSITORY, sha, get=get, clock=lambda: elapsed[0],
                                           sleep=sleep, record=recorded.append))
        self.assertEqual([12], recorded)
        self.assertGreaterEqual(elapsed[0], 6000)

    def test_pending_runner_is_observed_without_duplicate_build(self):
        sha = "a" * 40
        base = dict(id=12, head_sha=sha, head_branch="master", event="push", run_number=1,
                    repository={"full_name": REPOSITORY}, head_repository={"full_name": REPOSITORY})
        pending = dict(**base, status="pending", run_attempt=1)
        waiting = dict(**base, status="waiting", run_attempt=1)
        passed = dict(**base, status="completed", conclusion="success", run_attempt=1)
        responses = iter([pending, waiting, passed])
        def get(path):
            return {"workflow_runs": [pending]} if "/workflows/" in path else next(responses)
        record = Mock()
        self.assertEqual("success", observe(REPOSITORY, sha, get=get, sleep=lambda _: None, record=record))
        record.assert_called_once_with(12)

    def test_deterministic_failure_does_not_wait(self):
        sha = "a" * 40
        run = dict(id=1, head_sha=sha, head_branch="master", event="push", status="completed",
                   conclusion="failure", run_attempt=1, repository={"full_name": REPOSITORY},
                   head_repository={"full_name": REPOSITORY})
        def get(path):
            if "/workflows/" in path:
                return {"workflow_runs": [run]}
            if "/attempts/" in path:
                return {"jobs": [dict(id=1, name="Build · .NET Release outputs", conclusion="failure", steps=[])]}
            if "/annotations" in path:
                return [dict(annotation_level="failure", message="Compiler error")]
            return run
        sleep = Mock()
        self.assertEqual("unavailable", observe(REPOSITORY, sha, get=get, sleep=sleep))
        sleep.assert_not_called()


if __name__ == "__main__":
    unittest.main()
