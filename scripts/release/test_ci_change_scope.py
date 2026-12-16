from __future__ import annotations

import hashlib
import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import ci_change_scope
import beta_release_source


class CiChangeScopeTests(unittest.TestCase):
    def test_sampler_only_uses_focused_check_but_mixed_paths_build(self) -> None:
        paths = [*ci_change_scope.CI_SAMPLER_PATHS, 'docs/architecture/guide.md']
        self.assertEqual('ci-sampler-only', ci_change_scope.classify_paths(paths))
        self.assertFalse(ci_change_scope.requires_dotnet_build(paths))
        self.assertFalse(ci_change_scope.requires_application_checks(paths))
        for extra in ('.github/workflows/ci.yml', 'src/AuditSphereOps.Api/Program.cs',
                      'scripts/release/unknown.py', 'src/AuditSphereOps.Ui/src/app/example.spec.ts'):
            self.assertEqual('application-paths', ci_change_scope.classify_paths([*paths, extra]))
        self.assertEqual('application-paths', ci_change_scope.classify_paths(
            [*paths, *ci_change_scope.PG19_PREFLIGHT_PATHS]))

    def test_sampler_is_excluded_from_runtime_fingerprint(self) -> None:
        app = b'100644 blob ' + b'a' * 40 + b'\tsrc/AuditSphereOps.Api/Program.cs\0'
        sampler = (b'100644 blob ' + b'b' * 40 + b'\tscripts/release/ci-api-resource-sampler.py\0')
        with patch.object(beta_release_source.subprocess, 'check_output', return_value=app + sampler):
            self.assertEqual(hashlib.sha256(app).hexdigest(), beta_release_source.fingerprint('1' * 40))

    def test_e2e_timing_profile_uses_helper_checks_without_application_builds(self) -> None:
        profile = ci_change_scope.E2E_TIMING_PROFILE_PATH
        paths = [profile, "docs/operations/auditsphere-operations-tracker-beta-release-notes-current.md"]
        self.assertEqual("e2e-timing-profile-only", ci_change_scope.classify_paths(paths))
        self.assertFalse(ci_change_scope.requires_application_checks(paths))
        self.assertFalse(ci_change_scope.requires_dotnet_build(paths))
        self.assertFalse(ci_change_scope.requires_integrity_checks(paths))
        self.assertFalse(ci_change_scope.requires_http_boundary_checks(paths))
        for extra in ("src/AuditSphereOps.Api/Program.cs", ".github/workflows/ci.yml"):
            with self.subTest(extra=extra):
                self.assertEqual("application-paths", ci_change_scope.classify_paths([profile, extra]))

    def test_timing_profile_push_outputs_skip_only_unrelated_application_builds(self) -> None:
        push = {"EVENT_NAME": "push", "REF_NAME": "refs/heads/master",
                "BEFORE_SHA": "1" * 40, "HEAD_SHA": "2" * 40}
        diff = ci_change_scope.E2E_TIMING_PROFILE_PATH.encode() + b"\0"
        commands = [subprocess.CompletedProcess([], 0),
                    subprocess.CompletedProcess([], 0, stdout=diff)]
        with tempfile.TemporaryDirectory() as root:
            output_path = Path(root) / "github-output"
            with (patch.dict(os.environ, {**push, "GITHUB_OUTPUT": str(output_path)}, clear=True),
                  patch.object(ci_change_scope.subprocess, "run", side_effect=commands)):
                self.assertEqual(0, ci_change_scope.main())
            outputs = output_path.read_text(encoding="utf-8").splitlines()
        self.assertIn("full_build=false", outputs)
        self.assertIn("dotnet_build=false", outputs)
        self.assertIn("classification=e2e-timing-profile-only", outputs)
        self.assertIn("integrity_checks=false", outputs)
        self.assertIn("http_boundary_checks=false", outputs)

    def test_timing_profile_is_excluded_from_beta_runtime_fingerprint(self) -> None:
        application_entry = b"100644 blob " + b"a" * 40 + b"\tsrc/AuditSphereOps.Api/Program.cs\0"
        profile_entry = (b"100644 blob " + b"b" * 40 + b"\t" +
                         ci_change_scope.E2E_TIMING_PROFILE_PATH.encode() + b"\0")
        with patch.object(beta_release_source.subprocess, "check_output", return_value=application_entry + profile_entry):
            with_profile = beta_release_source.fingerprint("1" * 40)
        with patch.object(beta_release_source.subprocess, "check_output", return_value=application_entry):
            without_profile = beta_release_source.fingerprint("2" * 40)
        expected = hashlib.sha256(application_entry).hexdigest()
        self.assertEqual(expected, with_profile)
        self.assertEqual(with_profile, without_profile)

    def test_ui_spec_only_runs_full_angular_checks_without_dotnet_build(self) -> None:
        paths = [
            "src/AuditSphereOps.Ui/src/app/features/admin/operations-command-state.spec.ts",
            "AGENTS.md",
            "docs/operations/auditsphere-operations-tracker-beta-release-notes-current.md",
        ]
        self.assertEqual("ui-tests-only", ci_change_scope.classify_paths(paths))
        self.assertTrue(ci_change_scope.requires_application_checks(paths))
        self.assertFalse(ci_change_scope.requires_dotnet_build(paths))

    def test_ui_spec_push_emits_angular_on_and_dotnet_off(self) -> None:
        paths = [
            "src/AuditSphereOps.Ui/src/app/features/Authorization/approval.spec.ts",
            "AGENTS.md",
        ]
        diff = "\0".join(paths).encode() + b"\0"
        commands = [
            subprocess.CompletedProcess([], 0),
            subprocess.CompletedProcess([], 0, stdout=diff),
        ]
        with tempfile.TemporaryDirectory() as root:
            output_path = Path(root) / "github-output"
            environment = {
                "EVENT_NAME": "push",
                "REF_NAME": "refs/heads/master",
                "BEFORE_SHA": "1" * 40,
                "HEAD_SHA": "2" * 40,
                "GITHUB_OUTPUT": str(output_path),
            }
            with patch.dict(os.environ, environment, clear=True), patch.object(
                ci_change_scope.subprocess, "run", side_effect=commands
            ):
                self.assertEqual(0, ci_change_scope.main())

            outputs = output_path.read_text(encoding="utf-8").splitlines()
        self.assertIn("full_build=true", outputs)
        self.assertIn("dotnet_build=false", outputs)
        self.assertIn("classification=ui-tests-only", outputs)
        self.assertIn("integrity_checks=false", outputs)
        self.assertIn("http_boundary_checks=false", outputs)

    def test_pull_request_classification_defaults_to_full_dotnet_gate(self) -> None:
        with tempfile.TemporaryDirectory() as root:
            output_path = Path(root) / "github-output"
            with patch.dict(
                os.environ,
                {
                    "EVENT_NAME": "pull_request",
                    "REF_NAME": "refs/pull/123/merge",
                    "GITHUB_OUTPUT": str(output_path),
                },
                clear=True,
            ):
                self.assertEqual(0, ci_change_scope.main())
            outputs = output_path.read_text(encoding="utf-8").splitlines()
        self.assertIn("full_build=true", outputs)
        self.assertIn("dotnet_build=true", outputs)

    def test_ui_spec_mixed_with_special_or_production_paths_fails_closed(self) -> None:
        ui_spec = "src/AuditSphereOps.Ui/src/app/features/example/example.spec.ts"
        for extra in (
            "scripts/agent/agent-check.py",
            "scripts/db/postgresql_major_upgrade_preflight.py",
            "src/AuditSphereOps.Ui/src/app/features/example/example.ts",
            "src/AuditSphereOps.Ui/src/app/features/example/example.html",
            "src/AuditSphereOps.Ui/src/app/features/example/example.spec.tsx",
            ".github/workflows/ci.yml",
        ):
            with self.subTest(extra=extra):
                paths = [ui_spec, extra]
                self.assertEqual("application-paths", ci_change_scope.classify_paths(paths))
                self.assertTrue(ci_change_scope.requires_application_checks(paths))
                self.assertTrue(ci_change_scope.requires_dotnet_build(paths))

    def test_ui_spec_outside_application_spec_tree_fails_closed(self) -> None:
        for path in (
            "src/AuditSphereOps.Ui/src/features/example.spec.ts",
            "src/AuditSphereOps.Ui/src/app/features/example/example.test.ts",
            "tests/example.spec.ts",
        ):
            with self.subTest(path=path):
                self.assertEqual("application-paths", ci_change_scope.classify_paths([path]))

    def test_focused_packet_paths_keep_docs_checks_without_application_builds(self) -> None:
        paths = ["scripts/agent/agent-check.py", "scripts/agent/test_agent_check.py", "AGENTS.md"]
        self.assertEqual("local-packet-only", ci_change_scope.classify_paths(paths))
        self.assertFalse(ci_change_scope.requires_application_checks(paths))
        for extra in ("scripts/agent/verify-completion-state.py", ".github/workflows/ci.yml",
                      "src/AuditSphereOps.Api/Program.cs", "docs/task_breakdown/tasks/example.md"):
            with self.subTest(extra=extra):
                self.assertTrue(ci_change_scope.requires_application_checks([*paths, extra]))

    def test_pg19_preflight_paths_use_the_database_script_gate(self) -> None:
        paths = [
            "scripts/db/postgresql_major_upgrade_preflight.py",
            "scripts/db/tests/test_postgresql_major_upgrade_preflight.py",
            "docs/operations/auditsphere-operations-runbook-postgresql-major-upgrade.md",
            "docs/execution/status.json",
        ]
        self.assertEqual("pg19-preflight-only", ci_change_scope.classify_paths(paths))
        self.assertFalse(ci_change_scope.requires_application_checks(paths))

    def test_each_pg19_preflight_file_uses_the_database_script_gate(self) -> None:
        for path in ci_change_scope.PG19_PREFLIGHT_PATHS:
            with self.subTest(path=path):
                self.assertEqual("pg19-preflight-only", ci_change_scope.classify_paths([path]))

    def test_missing_pg19_preflight_file_fails_closed(self) -> None:
        self.assertEqual(
            "application-paths",
            ci_change_scope.classify_paths(
                ["scripts/db/tests/test_postgresql_major_upgrade_preflight.py"],
                preflight_files_present=False,
            ),
        )

    def test_pg19_preflight_mixed_with_application_or_workflow_path_runs_full_checks(self) -> None:
        for path in (
            "src/AuditSphereOps.Api/Program.cs",
            ".github/workflows/ci.yml",
            "infra/hostinger-acceptance/compose.yaml",
            "scripts/db/migrations/20261123-example.sql",
        ):
            with self.subTest(path=path):
                self.assertEqual(
                    "application-paths",
                    ci_change_scope.classify_paths(
                        ["scripts/db/postgresql_major_upgrade_preflight.py", path]
                    ),
                )
                self.assertTrue(
                    ci_change_scope.requires_application_checks(
                        ["scripts/db/postgresql_major_upgrade_preflight.py", path]
                    )
                )

    def test_nonempty_markdown_docs_diff_can_skip_application_builds(self) -> None:
        self.assertFalse(
            ci_change_scope.requires_application_checks(
                ["docs/architecture/guide.md", "docs/execution/auditsphere-execution-current-slice.md"]
            )
        )

    def test_task_board_generator_is_docs_only_but_bundled_cards_are_runtime(self) -> None:
        paths = [
            "scripts/docs/build-task-board.py",
            "docs/execution/auditsphere-execution-index-task-board-current.md",
        ]
        self.assertEqual("docs-content-only", ci_change_scope.classify_paths(paths))
        self.assertTrue(ci_change_scope.requires_application_checks(
            paths + ["docs/task_breakdown/tasks/example.md"]
        ))

    def test_stale_task_board_cannot_emit_a_build_skip(self) -> None:
        push = {"EVENT_NAME": "push", "REF_NAME": "refs/heads/master",
                "BEFORE_SHA": "1" * 40, "HEAD_SHA": "2" * 40}
        diff = ci_change_scope.TASK_BOARD_GENERATOR.encode() + b"\0"
        commands = [subprocess.CompletedProcess([], 0),
                    subprocess.CompletedProcess([], 0, stdout=diff),
                    subprocess.CalledProcessError(1, "build-task-board.py --check")]
        with (patch.dict(os.environ, push),
              patch.object(ci_change_scope.subprocess, "run", side_effect=commands),
              patch.object(ci_change_scope, "_set_output") as output):
            with self.assertRaises(subprocess.CalledProcessError):
                ci_change_scope.main()
            output.assert_not_called()

    def test_execution_status_ledger_can_accompany_docs_markdown(self) -> None:
        self.assertFalse(ci_change_scope.requires_application_checks(["docs/execution/status.json"]))
        self.assertFalse(
            ci_change_scope.requires_application_checks(
                ["docs/execution/status.json", "docs/execution/auditsphere-execution-current-slice.md"]
            )
        )

    def test_root_agent_guidance_can_accompany_docs_markdown(self) -> None:
        paths = [
            "AGENTS.md",
            "docs/architecture/auditsphere-angular-conventions-current.md",
            "docs/execution/status.json",
        ]
        self.assertEqual("docs-content-only", ci_change_scope.classify_paths(paths))

    def test_hostinger_acceptance_markdown_can_skip_application_builds(self) -> None:
        self.assertFalse(
            ci_change_scope.requires_application_checks(
                [
                    "infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md",
                    "docs/execution/auditsphere-execution-current-slice.md",
                ]
            )
        )

    def test_hostinger_compose_changes_still_run_application_checks(self) -> None:
        for path in (
            "infra/hostinger-acceptance/compose.yaml",
            "infra/hostinger-acceptance/postgres-entrypoint-guard.sh",
        ):
            with self.subTest(path=path):
                self.assertTrue(
                    ci_change_scope.requires_application_checks(
                        [
                            "infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md",
                            path,
                        ]
                    )
                )

    def test_root_readme_changes_are_docs_only(self) -> None:
        self.assertEqual("docs-content-only", ci_change_scope.classify_paths(["README.md"]))
        self.assertFalse(ci_change_scope.requires_application_checks(["README.md"]))

    def test_unapproved_infrastructure_markdown_remains_full(self) -> None:
        self.assertTrue(
            ci_change_scope.requires_application_checks(
                ["infra/azure/operations.md"]
            )
        )

    def test_empty_diff_fails_closed(self) -> None:
        self.assertTrue(ci_change_scope.requires_application_checks([]))

    def test_any_non_markdown_or_non_docs_path_runs_application_checks(self) -> None:
        for path in (
            "src/AuditSphereOps.Api/Program.cs",
            ".github/workflows/ci.yml",
            "docs/contracts/openapi.yaml",
            "docs/execution/arbitrary-state.json",
            "docs/architecture/adr/record.mdx",
        ):
            with self.subTest(path=path):
                self.assertTrue(ci_change_scope.requires_application_checks(["docs/guide.md", path]))

    def test_unsafe_or_ambiguous_paths_fail_closed(self) -> None:
        for path in ("docs/../src/Program.cs", "/docs/guide.md", "docs\\guide.md"):
            with self.subTest(path=path):
                self.assertTrue(ci_change_scope.requires_application_checks([path]))

    def test_access_grant_and_integrity_gate_changes_run_the_denial_cohort(self) -> None:
        for path in (
            "src/AuditSphereOps.Application/Security/RoleAssignmentService.cs",
            "src/AuditSphereOps.Application/Security/RoleAdministrationService.cs",
            "src/AuditSphereOps.Application/Security/RoleGrantExpiry.cs",
            "src/AuditSphereOps.Application/Practice/PracticeTimeService.cs",
            "src/AuditSphereOps.Application/Practice/PracticeTimeService.TimeChanges.cs",
            "src/AuditSphereOps.Application/Practice/EngagementWorkflowTaskService.cs",
            "tests/AuditSphereOps.Domain.Tests/PracticeTimeTests.cs",
            "src/AuditSphereOps.Api/Ui/UiEndpoints.Administration.cs",
            "scripts/release/ci_change_scope.py",
            ".github/workflows/ci.yml",
        ):
            with self.subTest(path=path):
                self.assertTrue(ci_change_scope.requires_integrity_checks([path]))

    def test_navigation_presentation_alone_does_not_run_the_denial_cohort(self) -> None:
        paths = ["src/AuditSphereOps.Ui/src/app/core/workspace-navigation.ts"]
        self.assertTrue(ci_change_scope.requires_application_checks(paths))
        self.assertFalse(ci_change_scope.requires_integrity_checks(paths))
        self.assertFalse(ci_change_scope.requires_http_boundary_checks(paths))

    def test_http_host_and_session_changes_run_the_api_boundary_cohort(self) -> None:
        for path in (
            "src/AuditSphereOps.Api/ApiHost.cs",
            "src/AuditSphereOps.Api/ApiHost.Authentication.cs",
            "src/AuditSphereOps.Api/ApiHost.AuthenticationEndpoints.cs",
            "src/AuditSphereOps.Api/ApiHost.ForwardedHeaders.cs",
            "src/AuditSphereOps.Api/ApiHost.HttpBoundary.cs",
            "src/AuditSphereOps.Api/Authentication/TrustedActorResolver.cs",
            "src/AuditSphereOps.Api/HttpBoundary/SecurityHeadersMiddleware.cs",
            "src/AuditSphereOps.Api/Ui/UiEndpoints.cs",
            "tests/AuditSphereOps.Api.Tests/HttpBoundarySecurityTests.cs",
        ):
            with self.subTest(path=path):
                self.assertTrue(ci_change_scope.requires_http_boundary_checks([path]))

    def test_http_and_finance_cohorts_are_independently_selected(self) -> None:
        http = "src/AuditSphereOps.Api/ApiHost.Authentication.cs"
        finance = "src/AuditSphereOps.Api/Ui/UiEndpoints.Finance.cs"
        self.assertFalse(ci_change_scope.requires_integrity_checks([http]))
        self.assertTrue(ci_change_scope.requires_integrity_checks([finance]))
        self.assertFalse(ci_change_scope.requires_http_boundary_checks([finance]))
        self.assertTrue(ci_change_scope.requires_integrity_checks([http, finance]))
        self.assertTrue(ci_change_scope.requires_http_boundary_checks([http, finance]))

    def test_http_boundary_cohort_runs_when_scope_is_empty_or_the_gate_changes(self) -> None:
        for paths in ([], ["scripts/release/ci_change_scope.py"], [".github/workflows/ci.yml"]):
            with self.subTest(paths=paths):
                self.assertTrue(ci_change_scope.requires_http_boundary_checks(paths))


if __name__ == "__main__":
    unittest.main()
