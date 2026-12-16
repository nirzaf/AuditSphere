import unittest

from retry_disconnected_ci import DISCONNECT, REPOSITORY, eligible


class RetryDisconnectedCiTests(unittest.TestCase):
    def setUp(self):
        self.sha = 'a' * 40
        self.run = dict(event='push', head_branch='master', head_sha=self.sha, run_attempt=1,
                        status='completed', conclusion='failure', path='.github/workflows/ci.yml',
                        head_repository={'full_name': REPOSITORY}, repository={'full_name': REPOSITORY})
        self.jobs = [dict(id=1, name='Build · .NET Release outputs', conclusion='failure', steps=[]),
                     dict(id=2, name='Build · .NET Release', conclusion='skipped', steps=[])]
        self.annotations = {1: [dict(annotation_level='failure', message=DISCONNECT + ' Details')]}

    def test_only_first_current_master_runner_loss_is_retried(self):
        self.assertTrue(eligible(self.run, self.jobs, self.annotations, self.sha))
        for key, value in [('run_attempt', 2), ('event', 'pull_request'), ('head_branch', 'other'),
                           ('head_sha', 'b' * 40), ('status', 'in_progress'),
                           ('head_repository', {'full_name': 'other/repo'})]:
            with self.subTest(key=key):
                self.assertFalse(eligible({**self.run, key: value}, self.jobs, self.annotations, self.sha))

    def test_real_failure_or_missing_annotation_prevents_retry(self):
        self.assertFalse(eligible(self.run, self.jobs, {}, self.sha))
        self.assertFalse(eligible(self.run, self.jobs, {1: self.annotations[1] + [
            dict(annotation_level='failure', message='Compiler error')]}, self.sha))
        self.jobs[0]['steps'] = [dict(conclusion='failure')]
        self.assertFalse(eligible(self.run, self.jobs, self.annotations, self.sha))
        self.jobs[0]['steps'] = []
        self.jobs.append(dict(id=3, name='Docs · Health', conclusion='failure', steps=[]))
        self.assertFalse(eligible(self.run, self.jobs, self.annotations, self.sha))


if __name__ == '__main__':
    unittest.main()
