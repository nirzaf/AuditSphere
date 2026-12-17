"""Regression gates for beta release identity, recovery and evidence."""
import io
import json
import os
from pathlib import Path
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
import zipfile
from unittest.mock import patch

import beta_release_source as source
import ci_change_scope
import deploy_hostinger_beta as deploy
from hostinger_image_manifest import create_image_record

SHA = "a" * 40
INPUTS = "b" * 64
REFS = {name: f"image:{name}" for name in ("api", "worker", "migrations")}


class BetaPrVerificationPurposeTests(unittest.TestCase):
    def test_skips_pr_artifact_verification_even_for_the_exact_candidate(self):
        repo = {"full_name": source.REPO}
        run = dict(head_branch="master", head_repository=repo, repository=repo,
                   event="workflow_dispatch", status="completed", conclusion="success",
                   display_title=f"AuditSphere PR artifact verification only · {SHA}")
        with patch.object(source, "api", return_value={"workflow_runs": [run]}), \
                patch.object(source, "artifact") as lookup:
            self.assertEqual("NOT_RUN", source.full_verification(SHA))
            lookup.assert_not_called()


def release_request():
    records = {
        name: create_image_record(metadata={"containerimage.digest": "sha256:" + INPUTS},
                                  image_key=name, repository=source.REPO, source_sha=SHA,
                                  run_id=12, attempt=1)
        for name in REFS
    }
    manifest = {key: records["api"][key] for key in (
        "schemaVersion", "repository", "workflow", "workflowRunId", "workflowRunAttempt", "sourceSha", "platform",
    )}
    manifest["images"] = records
    return {"sourceSha": SHA, "runtimeInputs": INPUTS, "runId": 23, "runAttempt": 1, "ciRunId": 3,
            "imageRunId": 12, "imageRunAttempt": 1, "manifest": manifest,
            "requestedAt": "2026-11-30T01:02:03Z", "fullVerification": "PENDING"}


class TransportDispatchTests(unittest.TestCase):
    def run_simulated_rollout(self, scenario):
        script = Path(__file__).with_name("request_hostinger_beta.sh").resolve()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            command = root / "command"
            command.write_text(r"""#!/usr/bin/env bash
set -euo pipefail
case "${0##*/}" in
  git) printf '%s\n' "$SOURCE_SHA" ;;
  gh)
    case "$2" in
      */branches/master)
        if [[ "$TRANSPORT_SCENARIO" == superseded && -s "$STUB_ROOT/requests" ]]; then
          printf '%040d\n' 0
        else
          printf '%s\n' "$SOURCE_SHA"
        fi ;;
      */release-verification.yml/runs\?*)
        if [[ "$TRANSPORT_SCENARIO" == full-verification-of-other-source ]]; then
          jq -n --arg repository "$GITHUB_REPOSITORY" --arg sha "$SOURCE_SHA" '{workflow_runs:[{id:123,head_branch:"master",head_repository:{full_name:$repository},repository:{full_name:$repository},head_sha:$sha,event:"workflow_dispatch",status:"completed",conclusion:"success",run_attempt:1}]}'
        else
          printf '%s\n' '{"workflow_runs":[]}'
        fi ;;
      */actions/runs/123/artifacts\?*) printf '%s\n' '{"artifacts":[]}' ;;
      */actions/runs/*) printf '%s\n' '2026-12-01T00:00:00Z' ;;
      *) exit 2 ;;
    esac ;;
  curl) printf '%s\n' download >> "$STUB_ROOT/curl.calls"; : > "${!#}" ;;
  sha256sum)
    payload=$(cat)
    if [[ "$TRANSPORT_SCENARIO" == invalid-cloudflared-cache &&
          "$payload" == *"$STUB_ROOT/auditsphere-cloudflared-2026.10.7/cloudflared"* ]]; then
      exit 1
    fi ;;
  ssh-keygen|sleep) ;;
  ssh)
    first=false
    if [[ ! -s "$STUB_ROOT/requests" ]]; then first=true; fi
    jq -c . >> "$STUB_ROOT/requests"
    diagnostics=/dev/stderr
    if [[ "$1" == -E ]]; then diagnostics=$2; fi
    case "$TRANSPORT_SCENARIO:$first" in
      recovered:true|repeated:*|superseded:true)
        echo 'Connection timed out during banner exchange' >> "$diagnostics"
        exit 255 ;;
      authentication:*)
        echo 'Permission denied (publickey).' >> "$diagnostics"
        exit 255 ;;
      insufficient-capacity:*)
        echo 'Beta release refused: insufficient free capacity' >&2
        exit 1 ;;
      unrelated-refusal:*)
        echo 'Beta release refused: source is no longer master' >&2
        exit 1 ;;
      lost-response:*)
        echo 'Connection timed out during banner exchange' >&2
        echo 'Connection closed after request' >> "$diagnostics"
        exit 255 ;;
      *) cat "$STUB_ROOT/receipt" ;;
    esac ;;
  *) exit 2 ;;
esac
""")
            command.chmod(0o700)
            for name in ("git", "gh", "curl", "sha256sum", "ssh-keygen", "sleep", "ssh"):
                (root / name).symlink_to(command)
            if scenario in ("verified-no-op", "invalid-cloudflared-cache"):
                cache = root / "auditsphere-cloudflared-2026.10.7"
                cache.mkdir()
                (cache / "cloudflared").write_text("synthetic cached cloudflared")
            no_op = scenario == "verified-no-op"
            (root / "receipt").write_text(json.dumps({
                "requestedSha": SHA, "deployedSha": "c" * 40 if no_op else SHA, "target": "https://audit.steaudit.com",
                "composeProject": "auditsphere-gbs-beta", "internalHealth": "PASS", "httpsReadiness": "PASS",
                "imageIdentity": "PASS", "status": "VERIFIED_NO_OP" if no_op else "DEPLOYED",
                "durationSeconds": 1, "fullVerification": "NOT_RUN", "finishedAt": "2026-12-01T00:00:05Z",
                "migration": {"status": "APPLIED"}, "betaReset": False,
                "workflowRunId": 23, "workflowRunAttempt": 1, "fastCiRunId": 3,
            }))
            result = subprocess.run(
                ["bash", str(script)], cwd=root, capture_output=True, text=True, check=False, timeout=15,
                env={
                    "PATH": f"{root}{os.pathsep}{os.environ['PATH']}", "STUB_ROOT": str(root),
                    "TRANSPORT_SCENARIO": scenario, "GITHUB_REPOSITORY": source.REPO,
                    "GITHUB_REF": "refs/heads/master", "SOURCE_SHA": SHA, "BETA_HOLD": "false",
                    "BETA_DEPLOY_KEY": "synthetic", "BETA_KNOWN_HOSTS": "synthetic",
                    "TUNNEL_SERVICE_TOKEN_ID": "synthetic", "TUNNEL_SERVICE_TOKEN_SECRET": "synthetic",
                    "RELEASE_MODE": "probe", "RUNTIME_INPUTS": INPUTS, "RUNNER_TEMP": str(root),
                    "GITHUB_STEP_SUMMARY": str(root / "summary"), "GITHUB_RUN_ID": "23",
                    "GITHUB_RUN_ATTEMPT": "1", "CI_RUN_ID": "3",
                },
            )
            requests = [json.loads(line) for line in (root / "requests").read_text().splitlines()]
            summary = root / "summary"
            downloads = len((root / "curl.calls").read_text().splitlines()) if (root / "curl.calls").is_file() else 0
            receipt_path = root / ".beta-release-receipt.json"
            receipt_text = receipt_path.read_text() if receipt_path.is_file() else ""
            receipt = json.loads(receipt_text) if receipt_text.strip() else None
            return result, requests, summary.read_text() if summary.is_file() else "", downloads, receipt

    def test_probe_requires_credentials_without_resolving_release_source(self):
        script = Path(__file__).with_name("request_hostinger_beta.sh")
        result = subprocess.run(
            ["bash", str(script)], capture_output=True, text=True, check=False,
            env={"PATH": os.environ["PATH"], "GITHUB_REPOSITORY": "nirzaf/AuditSphere",
                 "GITHUB_REF": "refs/heads/master", "BETA_TRANSPORT_CHECK": "true"},
        )
        self.assertEqual(result.returncode, 1)
        self.assertIn("BLOCKED_EXTERNAL", result.stdout)
        self.assertEqual(result.stderr, "")

    def test_active_hold_fails_closed_before_credentials_or_transport(self):
        root = Path(__file__).parents[2]
        script = Path(__file__).with_name("request_hostinger_beta.sh").resolve()
        source_sha = subprocess.check_output(
            ["git", "rev-parse", "HEAD"], cwd=root, text=True
        ).strip()
        with tempfile.TemporaryDirectory() as directory:
            summary = Path(directory) / "summary.md"
            result = subprocess.run(
                ["bash", str(script)], cwd=root, capture_output=True, text=True, check=False,
                env={
                    "GITHUB_REPOSITORY": "nirzaf/AuditSphere",
                    "GITHUB_REF": "refs/heads/master",
                    "GITHUB_STEP_SUMMARY": str(summary),
                    "SOURCE_SHA": source_sha,
                    "BETA_HOLD": "TrUe",
                },
            )
            self.assertEqual(result.returncode, 1)
            self.assertIn("Beta deployment is held; no rollout was attempted.", result.stdout)
            self.assertIn("Beta deployment is held; no rollout was attempted.", summary.read_text())
            self.assertFalse((root / ".beta-release-receipt.json").exists())

    def test_pre_command_banner_timeout_retries_one_exact_request(self):
        result, requests, summary, downloads, receipt = self.run_simulated_rollout("recovered")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(downloads, 1)
        self.assertEqual(receipt["cloudflaredCache"], "MISS")
        self.assertTrue(all(type(value) is int and value >= 0 for value in receipt["workflowStageSeconds"].values()))
        self.assertEqual(len(requests), 2)
        self.assertEqual(requests[0], requests[1])
        self.assertEqual(requests[1]["sourceSha"], SHA)
        self.assertIn("Connection timed out during banner exchange", result.stderr)
        self.assertIn("## AuditSphere beta release notes", summary)
        self.assertIn("Outcome `DEPLOYED`", summary)
        self.assertIn("Cloudflare tunnel-client cache `MISS`", summary)
        self.assertIn("workflow stages (s):", summary)
        self.assertIn(f"Requested source `{SHA}` and observed live source `{SHA}`", summary)
        self.assertIn("hostinger-beta-receipt-23-1", summary)

    def test_capacity_refusal_reports_next_step_without_retry_or_receipt(self):
        result, requests, summary, _, receipt = self.run_simulated_rollout("insufficient-capacity")
        self.assertEqual(result.returncode, 1)
        self.assertEqual(len(requests), 1)
        self.assertIsNone(receipt)
        self.assertIn("Beta release refused: insufficient free capacity", result.stderr)
        self.assertIn("BETA_CAPACITY_REFUSED", result.stdout)
        self.assertIn("docs/release-runbook.md", summary)
        self.assertNotIn("Outcome `DEPLOYED`", summary)

    def test_unrelated_refusal_is_not_labeled_as_capacity(self):
        result, requests, summary, _, receipt = self.run_simulated_rollout("unrelated-refusal")
        self.assertEqual(result.returncode, 1)
        self.assertEqual(len(requests), 1)
        self.assertIsNone(receipt)
        self.assertIn("source is no longer master", result.stderr)
        self.assertNotIn("BETA_CAPACITY_REFUSED", result.stdout + summary)

    def test_regression_of_another_resolved_commit_does_not_count(self):
        result, requests, _, _, _ = self.run_simulated_rollout("full-verification-of-other-source")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(requests[0]["fullVerification"], "NOT_RUN")

    def test_verified_no_op_notes_keep_requested_and_live_sources_distinct(self):
        result, requests, summary, downloads, receipt = self.run_simulated_rollout("verified-no-op")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(downloads, 0)
        self.assertEqual(receipt["cloudflaredCache"], "HIT")
        self.assertTrue(all(type(value) is int and value >= 0 for value in receipt["workflowStageSeconds"].values()))
        self.assertEqual(len(requests), 1)
        self.assertIn("Outcome `VERIFIED_NO_OP`", summary)
        self.assertIn("Cloudflare tunnel-client cache `HIT`", summary)
        self.assertIn("workflow stages (s):", summary)
        self.assertIn(f"Requested source `{SHA}` and observed live source `{'c' * 40}`", summary)
        self.assertIn(f"/blob/{SHA}/docs/operations/", summary)
        self.assertIn("/actions/runs/3", summary)

    def test_invalid_cloudflared_cache_falls_back_to_pinned_download(self):
        result, requests, summary, downloads, receipt = self.run_simulated_rollout("invalid-cloudflared-cache")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(downloads, 1)
        self.assertEqual(receipt["cloudflaredCache"], "INVALID_FALLBACK")
        self.assertEqual(len(requests), 1)
        self.assertIn("Cloudflare tunnel-client cache `INVALID_FALLBACK`", summary)

    def test_retry_stops_on_repeat_failure_supersession_or_non_banner_error(self):
        for scenario, expected in (("repeated", 2), ("superseded", 1), ("authentication", 1), ("lost-response", 1)):
            with self.subTest(scenario=scenario):
                result, requests, summary, _, receipt = self.run_simulated_rollout(scenario)
                self.assertEqual(result.returncode, 255, result.stderr)
                self.assertEqual(len(requests), expected)
                self.assertNotIn("## AuditSphere beta release notes", summary)
                self.assertIsNone(receipt)


class FullVerificationTests(unittest.TestCase):
    def test_exact_resolved_commit_controls_regression_status(self):
        head = "c" * 40
        event = "workflow_dispatch"
        candidate = {
            "id": 123, "head_branch": "master", "head_repository": {"full_name": source.REPO},
            "repository": {"full_name": source.REPO}, "head_sha": head,
            "event": event, "run_attempt": 2,
        }
        for status, conclusion, resolved, attempt, requested, expected in (
            ("completed", "success", SHA, 2, SHA, "PASSED"),
            ("completed", "success", SHA, 2, "beta-candidate", "PASSED"),
            ("completed", "success", head, 2, SHA, "NOT_RUN"),
            ("completed", "success", SHA, 1, SHA, "NOT_RUN"),
            ("completed", "failure", SHA, 1, SHA, "FAILED"),
            ("completed", "failure", head, 1, SHA, "NOT_RUN"),
            ("in_progress", None, SHA, 1, SHA, "PENDING"),
        ):
            with self.subTest(status=status, conclusion=conclusion, resolved=resolved, attempt=attempt, requested=requested):
                run = {**candidate, "status": status, "conclusion": conclusion,
                       "display_title": f"AuditSphere release verification · {requested} · synthetic"}
                if conclusion == "success":
                    name = "release-verification-evidence.json"
                    record = {"repository": source.REPO, "source": {"resolvedCommit": resolved},
                              "run": {"id": 123, "attempt": attempt, "headSha": head, "event": event}}
                else:
                    name = "source.json"
                    record = {"repository": source.REPO, "resolvedCommit": resolved, "runId": 123,
                              "runAttempt": attempt, "workflowSha": head, "event": event}
                archive = io.BytesIO()
                with zipfile.ZipFile(archive, "w") as zipped:
                    zipped.writestr(name, json.dumps(record))
                with patch.object(source, "api", return_value={"workflow_runs": [run]}), patch.object(
                    source, "artifact", return_value=234
                ), patch.object(subprocess, "check_output", return_value=archive.getvalue()):
                    self.assertEqual(source.full_verification(SHA), expected)


class ReleaseIdentityTests(unittest.TestCase):
    def test_full_regression_pending_does_not_invalidate_exact_images(self):
        _, images = deploy.request(json.dumps(release_request()).encode())
        self.assertTrue(all(value.endswith("@" + "sha256:" + INPUTS) for value in images.values()))

    def test_wrong_source_or_unpinned_image_or_run_is_refused(self):
        for field, value in (("sourceSha", "f" * 40), ("imageRunId", 24), ("runId", True)):
            data = release_request()
            data[field] = value
            with self.subTest(field=field), self.assertRaises((deploy.Refused, ValueError)):
                deploy.request(json.dumps(data).encode())
        data = release_request()
        data["manifest"]["images"]["api"]["immutableReference"] = "some/other:latest"
        with self.assertRaises(ValueError):
            deploy.request(json.dumps(data).encode())

    def test_bundle_task_card_is_runtime_input(self):
        self.assertTrue(ci_change_scope.requires_application_checks(["docs/task_breakdown/tasks/x.md"]))
        self.assertFalse(ci_change_scope.requires_application_checks(["docs/operations/guide.md"]))

    def test_integrity_cohort_only_skips_known_off_boundary_changes(self):
        for path in ("src/AuditSphereOps.Api/Authentication/TrustedActorResolver.cs",
                     "src/AuditSphereOps.Application/Practice/LedgerService.cs",
                     "src/AuditSphereOps.Migrations/Persistence/Migrations/New.cs"):
            with self.subTest(path=path):
                self.assertTrue(ci_change_scope.requires_integrity_checks([path]))
        self.assertTrue(ci_change_scope.requires_integrity_checks([]))
        self.assertFalse(ci_change_scope.requires_integrity_checks(["scripts/release/deploy_hostinger_beta.py"]))

    def test_no_op_cannot_claim_assets_from_another_digest(self):
        state = {"sha": SHA, "runtimeInputs": INPUTS, "images": REFS, "volume": deploy.BASE_VOLUME,
                 "migration": {"status": "APPLIED"}, "reset": False}
        data = release_request()
        data["sourceSha"] = "c" * 40
        receipt = deploy.receipt(data, state, "VERIFIED_NO_OP", 1.0)
        self.assertEqual(receipt["deployedSha"], SHA)
        self.assertNotEqual(receipt["requestedSha"], receipt["deployedSha"])

    def test_retained_data_volume_refused_before_docker(self):
        with patch.object(deploy, "inspect") as inspect:
            with self.assertRaises(deploy.Refused):
                deploy.volume_path("auditsphere-acceptance_postgres_data")
            inspect.assert_not_called()

    def test_expected_health_does_not_mask_wrong_image_or_missing_worker(self):
        services = "\n".join((*deploy.CORES, "db"))
        with patch.object(deploy, "output", return_value=services) as command, patch.object(
            deploy, "inspect", return_value={"State": {"Running": True, "Restarting": False}, "Image": "other"}
        ):
            with self.assertRaisesRegex(deploy.Refused, "wrong image"):
                deploy.verify_runtime({"api": "expected"})
            self.assertEqual(command.call_count, 1)
            command.return_value = "db\napi"
            with self.assertRaisesRegex(deploy.Refused, "missing a core"):
                deploy.verify_runtime({"api": "expected"})

    def test_reset_needs_bound_bootstrap_and_proven_conflicting_data(self):
        with tempfile.TemporaryDirectory() as root, patch.object(deploy, "db_query", return_value="t") as query:
            log = Path(root) / "migration.log"
            log.write_text("23514: violation of ck_client_accounting_profile_values")
            config = {"services": {"api": {"environment": {}}}}
            self.assertFalse(deploy.expected_reset_failure(log, config))
            query.assert_not_called()
            env = config["services"]["api"]["environment"]
            env.update({"Setup__InitialAdministratorTenantId": "11111111-1111-4111-8111-111111111111",
                        "Identity__TenantId": "11111111-1111-4111-8111-111111111111", "Setup__InitialAdministratorObjectId": "22222222-2222-4222-8222-222222222222",
                        "Setup__BootstrapProofHash": "c" * 64})
            self.assertTrue(deploy.expected_reset_failure(log, config))
            query.return_value = "f"
            self.assertFalse(deploy.expected_reset_failure(log, config))
            log.write_text("connection refused")
            self.assertFalse(deploy.expected_reset_failure(log, config))


class RolloutCapacityTests(unittest.TestCase):
    def test_rollout_reserve_keeps_five_gibibyte_floor_and_three_times_live_usage(self):
        gib = 1024**3
        scenarios = ((1024, 5 * gib, False), (1024, 5 * gib - 1, True),
                     (6 * 1024**2, 18 * gib, False), (6 * 1024**2, 18 * gib - 1, True))
        for usage_kib, free_bytes, refused in scenarios:
            with self.subTest(usage_kib=usage_kib, free_bytes=free_bytes), patch.object(
                deploy, "output", return_value=f"{usage_kib}\t/synthetic/live"
            ), patch.object(deploy.shutil, "disk_usage", return_value=SimpleNamespace(free=free_bytes)):
                if refused:
                    with self.assertRaisesRegex(deploy.Refused, "insufficient free capacity"):
                        deploy.require_rollout_capacity(Path("/synthetic/live"))
                else:
                    deploy.require_rollout_capacity(Path("/synthetic/live"))

    def test_runtime_isolation_does_not_consume_or_require_rollout_reserve(self):
        state = {"overlay": None, "volume": deploy.BASE_VOLUME}
        config = {"services": {"db": {"image": "postgres:19.0@sha256:" + "a" * 64}}}

        def docker_output(*args):
            if args[:3] == ("docker", "network", "inspect"):
                return '[{"Containers":{}}]'
            if args[:2] == ("docker", "ps"):
                return deploy.DB
            raise AssertionError(f"Unexpected read-only isolation command: {args}")

        with patch.object(deploy, "target_config", return_value=config), patch.object(
            deploy, "output", side_effect=docker_output
        ), patch.object(deploy, "require_rollout_capacity", side_effect=AssertionError("capacity gate in isolation")):
            deploy.isolation(state, False)

    def test_read_only_probe_does_not_require_rollout_capacity(self):
        policy = {"initialClusterId": "synthetic-cluster"}
        with tempfile.TemporaryDirectory() as root, patch.object(deploy, "preflight", return_value=policy), patch.object(
            deploy, "verify_live_db", return_value=Path("/synthetic/live")
        ), patch.object(deploy, "target_config", return_value={}), patch.object(
            deploy, "image_ids", return_value={"api": "synthetic-image"}
        ), patch.object(deploy, "isolation") as isolation, patch.object(
            deploy, "verify_runtime"
        ) as verify_runtime, patch.object(deploy, "require_rollout_capacity") as capacity:
            result = deploy.verify_enrolled_target(Path(root))

        self.assertEqual(result, "Verified enrolled GBS beta target, runtime roles, mounts, and HTTPS readiness.")
        isolation.assert_called_once()
        verify_runtime.assert_called_once_with({"api": "synthetic-image"})
        capacity.assert_not_called()

    def test_verified_no_op_does_not_require_rollout_capacity(self):
        current = {
            "overlay": None, "volume": deploy.BASE_VOLUME, "dbIdentity": "synthetic-cluster",
            "sha": SHA, "runtimeInputs": INPUTS, "images": REFS,
            "migration": {"status": "APPLIED"}, "reset": False,
        }
        with tempfile.TemporaryDirectory() as root:
            (Path(root) / deploy.STATE_PATH).write_text(json.dumps(current), encoding="utf-8")
            with patch.object(deploy, "preflight", return_value={"initialClusterId": "synthetic-cluster"}), patch.object(
                deploy, "hold"
            ), patch.object(deploy, "git_current", return_value=SHA), patch.object(
                deploy, "verify_live_db", return_value=Path("/synthetic/live")
            ), patch.object(deploy, "target_config", return_value={}), patch.object(
                deploy, "image_ids", return_value={"api": "synthetic-image"}
            ), patch.object(deploy, "verify_runtime"), patch.object(
                deploy, "isolation"
            ), patch.object(deploy, "require_rollout_capacity") as capacity:
                result = deploy.rollout(release_request(), None, Path(root))

        self.assertEqual(result["status"], "VERIFIED_NO_OP")
        capacity.assert_not_called()

    def test_changed_runtime_checks_capacity_before_any_image_or_volume_mutation(self):
        data = release_request()
        data["runtimeInputs"] = "c" * 64
        with tempfile.TemporaryDirectory() as root, patch.object(
            deploy, "preflight", return_value={"initialClusterId": "synthetic-cluster"}
        ), patch.object(deploy, "hold"), patch.object(deploy, "git_current", return_value=SHA), patch.object(
            deploy, "verify_live_db", return_value=Path("/synthetic/live")
        ), patch.object(deploy, "target_config", return_value={}), patch.object(
            deploy, "image_ids", return_value={"api": "synthetic-image"}
        ), patch.object(deploy, "verify_runtime"), patch.object(deploy, "isolation"), patch.object(
            deploy, "require_rollout_capacity", side_effect=deploy.Refused("insufficient free capacity")
        ) as capacity, patch.object(deploy, "command") as command, patch.object(
            deploy, "create_copy"
        ) as create_copy, patch.object(deploy, "image_overlay") as image_overlay, patch.object(
            deploy, "atomic_json"
        ) as atomic_json:
            with self.assertRaisesRegex(deploy.Refused, "insufficient free capacity"):
                deploy.rollout(data, REFS, Path(root))

        capacity.assert_called_once_with(Path("/synthetic/live"))
        command.assert_not_called()
        create_copy.assert_not_called()
        image_overlay.assert_not_called()
        atomic_json.assert_not_called()


class RuntimeFingerprintTests(unittest.TestCase):
    def test_runtime_fingerprint_ignores_local_packet_but_binds_application_content(self):
        def fingerprint(app_blob, runner_blob):
            tree = (
                f"100644 blob {app_blob}\tsrc/AuditSphereOps.Api/Program.cs\0"
                f"100644 blob {runner_blob}\tscripts/agent/agent-check.py\0"
                f"100644 blob {runner_blob}\tscripts/agent/test_agent_check.py\0"
            ).encode()
            with patch.object(source.subprocess, "check_output", return_value=tree):
                return source.fingerprint(SHA)

        original = fingerprint(SHA, SHA)
        self.assertEqual(original, fingerprint(SHA, "b" * 40))
        self.assertNotEqual(original, fingerprint("c" * 40, SHA))

    def test_runtime_fingerprint_ignores_tests_but_binds_application_and_release_tooling(self):
        def fingerprint(app_blob, test_blob, release_blob):
            tree = (
                f"100644 blob {app_blob}\tsrc/AuditSphereOps.Api/Program.cs\0"
                f"100644 blob {test_blob}\ttests/AuditSphereOps.Api.Tests/CompletionContractTraceTests.cs\0"
                f"100644 blob {release_blob}\tscripts/release/beta_release_source.py\0"
            ).encode()
            with patch.object(source.subprocess, "check_output", return_value=tree):
                return source.fingerprint(SHA)

        original = fingerprint(SHA, SHA, SHA)
        self.assertEqual(original, fingerprint(SHA, "b" * 40, SHA))
        self.assertNotEqual(original, fingerprint("c" * 40, SHA, SHA))
        self.assertNotEqual(original, fingerprint(SHA, SHA, "d" * 40))

    def test_runtime_fingerprint_ignores_ui_specs_but_binds_production_ui(self):
        def fingerprint(app_blob, spec_blob):
            tree = (
                f"100644 blob {app_blob}\tsrc/AuditSphereOps.Ui/src/app/features/example/example.ts\0"
                f"100644 blob {spec_blob}\tsrc/AuditSphereOps.Ui/src/app/features/example/example.spec.ts\0"
            ).encode()
            with patch.object(source.subprocess, "check_output", return_value=tree):
                return source.fingerprint(SHA)

        original = fingerprint(SHA, SHA)
        self.assertEqual(original, fingerprint(SHA, "b" * 40))
        self.assertNotEqual(original, fingerprint("c" * 40, SHA))


class ResolverTests(unittest.TestCase):
    def setUp(self):
        environment = {
            "SOURCE_SHA": SHA, "GITHUB_REPOSITORY": source.REPO, "GITHUB_REF": "refs/heads/master",
            "GH_TOKEN": "test", "BETA_HOLD": "false",
        }
        self.enterContext(patch.dict(os.environ, environment, clear=True))
        self.enterContext(patch.object(source, "master", return_value=SHA))
        self.enterContext(patch.object(source, "fingerprint", return_value=INPUTS))
        self.emit = self.enterContext(patch.object(source, "emit"))

    def test_hold_and_superseded_skip_ci(self):
        with patch.object(source, "runs") as runs:
            os.environ["BETA_HOLD"] = "true"
            source.resolve()
            self.emit.assert_called_once_with(mode="held")
            self.emit.reset_mock()
            source.master.return_value = "c" * 40
            source.resolve()
            self.emit.assert_called_once_with(mode="superseded")
            runs.assert_not_called()

    def test_existing_exact_manifest_skips_image_rebuild(self):
        ci = {"id": 10, "status": "completed", "conclusion": "success", "event": "push"}
        with patch.object(source, "runs", side_effect=[[ci], [{"id": 13, "run_attempt": 2}]]), patch.object(
            source, "artifact", return_value=15
        ), patch.object(source, "find_fast_build_artifact") as finder:
            source.resolve()
            finder.assert_not_called()
            self.emit.assert_called_with(mode="reuse", manifest_id=15, image_run_id=13, image_run_attempt=2)

    def test_missing_ci_is_dispatched_once_and_exact_evidence_is_joined(self):
        ci = {"id": 10, "status": "completed", "conclusion": "success", "event": "workflow_dispatch"}
        build = {"available": True, "runId": 10, "runAttempt": 1, "artifactName": "ci-build"}
        with patch.object(source, "runs", side_effect=[[], [ci], []]), patch.object(
            source, "find_fast_build_artifact", return_value=build
        ), patch.object(source, "previous_runtime_matches", return_value=False), patch.object(
            source.time, "sleep"
        ), patch.object(subprocess, "run") as command:
            source.resolve()
            command.assert_called_once_with(
                ["gh", "workflow", "run", source.CI, "--repo", source.REPO, "--ref", "master"], check=True)
            self.emit.assert_called_with(mode="build", run_id=10, run_attempt=1, artifact_name="ci-build")

    def test_failed_ci_stops_before_release(self):
        ci = {"id": 10, "status": "completed", "conclusion": "failure", "event": "push"}
        with patch.object(source, "runs", return_value=[ci]):
            with self.assertRaisesRegex(ValueError, "fast CI failed"):
                source.resolve()

    def test_productive_ci_is_observed_until_completion(self):
        active = {"id": 10, "status": "in_progress", "conclusion": None, "event": "push"}
        completed = {**active, "status": "completed", "conclusion": "success"}
        build = {"available": True, "runId": 10, "runAttempt": 1, "artifactName": "ci-build"}
        with patch.object(source, "runs", side_effect=[[active], [completed], []]), patch.object(
            source, "previous_runtime_matches", return_value=False
        ), patch.object(source, "find_fast_build_artifact", return_value=build), patch.object(
            source.time, "sleep"
        ) as sleep, patch.object(subprocess, "run", side_effect=AssertionError("duplicate CI")):
            source.resolve()
        sleep.assert_called_once_with(20)
        self.emit.assert_called_with(mode="build", run_id=10, run_attempt=1, artifact_name="ci-build")

    def test_unobserved_dispatch_fails_without_duplicate_dispatch(self):
        with patch.object(source, "runs", return_value=[]), patch.object(source.time, "sleep"), patch.object(
            subprocess, "run"
        ) as dispatch:
            with self.assertRaisesRegex(ValueError, "dispatched CI has not appeared"):
                source.resolve()
        dispatch.assert_called_once()

    def test_index_delay_reuses_only_the_trusted_completed_run_and_its_artifact(self):
        ci = {
            "id": 10, "run_attempt": 1, "head_sha": SHA, "head_branch": "master",
            "path": ".github/workflows/ci.yml", "event": "push", "status": "completed",
            "conclusion": "success", "repository": {"full_name": source.REPO},
            "head_repository": {"full_name": source.REPO},
        }

        def listing(path):
            if path == "actions/workflows/ci.yml/runs?per_page=30":
                return {"workflow_runs": [
                    {**ci, "id": 11, "head_repository": {"full_name": "other/fork"}},
                    {**ci, "id": 15, "head_repository": None},
                    {**ci, "id": 12, "head_sha": "c" * 40},
                    {**ci, "id": 13, "event": "pull_request"}, ci,
                ]}
            return {"workflow_runs": []}

        name = "auditsphere-release-build-10-1"
        artifacts = {"artifacts": [{"name": name, "id": 14, "size_in_bytes": 128, "expired": False}]}
        with patch.object(source, "api", side_effect=listing), patch(
            "ci_build_artifact._github_json", return_value=artifacts
        ) as lookup, patch.object(subprocess, "run", side_effect=AssertionError("duplicate CI dispatch")):
            source.resolve()
        lookup.assert_called_once_with("https://api.github.com", "test",
                                      f"/repos/{source.REPO}/actions/runs/10/artifacts?per_page=100")
        self.emit.assert_any_call(ci_run_id=10)
        self.emit.assert_called_with(mode="build", run_id=10, run_attempt=1, artifact_name=name)

    def test_docs_with_verified_equivalence_go_to_live_probe(self):
        ci = {"id": 10, "status": "completed", "conclusion": "success", "event": "push", "run_attempt": 1}
        checks = {"jobs": [{"name": "Build · .NET Release outputs", "conclusion": "skipped"}]}
        with patch.object(source, "runs", side_effect=[[ci], []]), patch.object(
            source, "find_fast_build_artifact", return_value={"available": False}
        ), patch.object(source, "api", return_value=checks), patch.object(
            source, "previous_runtime_matches", return_value=True
        ):
            source.resolve()
            self.emit.assert_called_with(mode="probe")

    def test_runtime_equivalence_probes_before_staging_new_exact_source_artifacts(self):
        ci = {"id": 10, "status": "completed", "conclusion": "success", "event": "push"}
        with patch.object(source, "runs", side_effect=[[ci], []]), patch.object(
            source, "previous_runtime_matches", return_value=True
        ), patch.object(source, "find_fast_build_artifact") as finder:
            source.resolve()
        finder.assert_not_called()
        self.emit.assert_called_with(mode="probe")


if __name__ == "__main__":
    unittest.main()
