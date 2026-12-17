"""Focused safety tests for exact-source CI build artifact reuse."""

from __future__ import annotations

import hashlib
import json
import sys
import tempfile
import tarfile
import unittest
import urllib.error
from pathlib import Path
from unittest.mock import patch

import ci_build_artifact as build_artifact


SOURCE_SHA = "0123456789abcdef0123456789abcdef01234567"


class ObservedRunTests(unittest.TestCase):
    def test_direct_lookup_requires_trusted_workflow_and_exact_source(self):
        repo = "owner/repo"
        run = dict(id=123, workflow_id=8, head_sha=SOURCE_SHA, head_branch="master",
                   event="push", status="completed", conclusion="success", run_attempt=1,
                   path=".github/workflows/ci.yml", repository={"full_name": repo},
                   head_repository={"full_name": repo})
        artifacts = {"artifacts": [dict(id=9, name="auditsphere-release-build-123-1",
                                       expired=False, size_in_bytes=100)]}
        def api(_url, _token, path):
            if path.endswith("/runs/123"):
                return run
            if path.endswith("/workflows/ci.yml"):
                return {"id": 8}
            if path.endswith("/artifacts?per_page=100"):
                return artifacts
            raise AssertionError(path)
        args = dict(api_url="https://api.github.com", token="test", repository=repo,
                    branch="master", source_sha=SOURCE_SHA, run_id=123)
        with patch.object(build_artifact, "_github_json", side_effect=api):
            self.assertTrue(build_artifact.find_observed_fast_build_artifact(**args)["available"])
            self.assertFalse(build_artifact.find_observed_fast_build_artifact(
                **{**args, "source_sha": "a" * 40})["available"])
            run["workflow_id"] = 99
            with self.assertRaisesRegex(ValueError, "trusted workflow"):
                build_artifact.find_observed_fast_build_artifact(**args)


class PrMergeArtifactTests(unittest.TestCase):
    def test_reuses_only_successful_exact_same_repository_pr_merge_artifact(self):
        repo = "owner/repo"
        source, base, head = "a" * 40, "b" * 40, "c" * 40
        own = dict(id=1, full_name=repo)
        branch = dict(ref="master", sha=base, repo=own)
        feature = dict(ref="feature", sha=head, repo=own)
        relation = dict(number=66, base=branch, head=feature)
        start, end = "2026-12-14T06:01:00Z", "2026-12-14T06:01:02Z"
        fixtures = {
            "/actions/workflows/ci.yml": {"id": 8},
            "/actions/runs/123": dict(id=123, event="pull_request", workflow_id=8, path=".github/workflows/ci.yml",
                status="completed", conclusion="success", head_sha=head, head_branch="feature",
                repository=own, head_repository=own, run_attempt=2, pull_requests=[relation]),
            "/pulls/66": dict(relation, state="open", merge_commit_sha=source),
            f"/git/commits/{source}": dict(sha=source, parents=[dict(sha=base), dict(sha=head)]),
            f"/contents/.github/workflows/ci.yml?ref={base}": {"sha": "same-workflow"},
            f"/contents/.github/workflows/ci.yml?ref={source}": {"sha": "same-workflow"},
            "/actions/runs/123/attempts/2/jobs?per_page=100": {"jobs": [
                dict(name="Build · .NET Release", head_sha=head, run_id=123, run_attempt=2,
                     conclusion="success", steps=[dict(name="Upload exact PR merge outputs for verification only",
                        conclusion="success", started_at=start, completed_at=end)])]},
            "/actions/runs/123/artifacts?per_page=100": {"artifacts": [
                dict(name="auditsphere-pr-merge-build-123-2", id=9, expired=False, size_in_bytes=10,
                     created_at="2026-12-14T06:01:01Z")]},
        }
        def select(response):
            def api(_url, _token, path):
                return response[path.removeprefix("/repos/owner/repo")]
            with patch.object(build_artifact, "_github_json", side_effect=api):
                return build_artifact.find_pr_merge_artifact(api_url="https://api.github.com", token="fake",
                    repository=repo, branch="master", source_sha=source, pr_run_id=123)
        result = select(fixtures)
        self.assertTrue(result["available"])
        self.assertEqual((123, 2, 9, source),
            (result["runId"], result["runAttempt"], result["artifactId"], result["sourceSha"]))
        variants = [
            ("/actions/runs/123", "head_repository", {"full_name": "outside/repo"}),
            ("/actions/runs/123", "workflow_id", 100),
            ("/actions/runs/123", "conclusion", "failure"),
            ("/actions/runs/123", "event", "push"),
            ("/actions/runs/123", "head_sha", "d" * 40),
            ("/actions/runs/123", "run_attempt", 3),
            ("/pulls/66", "state", "closed"),
            ("/pulls/66", "merge_commit_sha", head),
            ("/pulls/66", "base", dict(branch, ref="other")),
            (f"/git/commits/{source}", "parents", [{"sha": head}, {"sha": base}]),
            (f"/contents/.github/workflows/ci.yml?ref={source}", "sha", "different-workflow"),
            ("/actions/runs/123/artifacts?per_page=100", "artifacts", []),
        ]
        for path, key, value in variants:
            with self.subTest(path=path, key=key):
                replacement = dict(fixtures)
                replacement[path] = dict(fixtures[path], **{key: value})
                self.assertFalse(select(replacement)["available"])


class CiBuildArtifactTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        base = Path(self.temp.name)
        self.root = base / "repo"
        self.root.mkdir()
        self.project = self.root / "src" / "Example"
        self.project.mkdir(parents=True)
        (self.project / "Example.csproj").write_text("<Project />", encoding="utf-8")
        self.bin_output = self.project / "bin" / "Release" / "net11.0"
        self.obj_output = self.project / "obj" / "Release" / "net11.0"
        self.bin_output.mkdir(parents=True)
        self.obj_output.mkdir(parents=True)
        (self.bin_output / "Example.dll").write_bytes(b"compiled assembly")
        (self.obj_output / "project.assets.json").write_text("{}", encoding="utf-8")
        self.artifact_dir = base / "artifact"
        self.identity = {
            "root": self.root,
            "repository": "nirzaf/AuditSphere",
            "run_id": 101,
            "run_attempt": 2,
            "source_sha": SOURCE_SHA,
            "dotnet_sdk": "11.0.100",
            "runner_image": "ubuntu-24.04",
            "runner_version": "20261101.1",
        }

    def create_artifact(self) -> dict[str, object]:
        return build_artifact.create_build_artifact(
            output_dir=self.artifact_dir,
            **self.identity,
        )

    def verify_artifact(self, **overrides: object) -> dict[str, object]:
        identity = {**self.identity, **overrides}
        identity.pop("output_dir", None)
        return build_artifact.verify_and_extract_build_artifact(
            artifact_dir=self.artifact_dir,
            **identity,
        )

    def test_round_trip_replaces_existing_release_outputs(self) -> None:
        manifest = self.create_artifact()
        self.assertEqual(2, len(manifest["outputDirectories"]))
        self.assertEqual(build_artifact.BUILD_PROPERTIES, manifest["buildProperties"])
        (self.bin_output / "Example.dll").write_bytes(b"stale output")
        (self.obj_output / "project.assets.json").write_text("stale", encoding="utf-8")

        result = self.verify_artifact()

        self.assertTrue(result["restored"])
        self.assertEqual(b"compiled assembly", (self.bin_output / "Example.dll").read_bytes())
        self.assertEqual("{}", (self.obj_output / "project.assets.json").read_text(encoding="utf-8"))

    def test_hosted_runner_patch_version_is_provenance_not_a_compatibility_gate(self) -> None:
        manifest = self.create_artifact()
        self.assertEqual("20261101.1", manifest["runnerImageVersion"])

        result = self.verify_artifact(runner_version="20261114.127.1")

        self.assertTrue(result["restored"])
        self.assertEqual("20261101.1", result["producerRunnerImageVersion"])
        self.assertEqual("20261114.127.1", result["consumerRunnerImageVersion"])
        self.assertEqual(b"compiled assembly", (self.bin_output / "Example.dll").read_bytes())

    def test_runner_family_mismatch_is_rejected_before_output_restore(self) -> None:
        manifest = self.create_artifact()
        manifest["runnerImage"] = "ubuntu-22.04"
        (self.artifact_dir / "source.json").write_text(
            json.dumps(manifest), encoding="utf-8"
        )

        with self.assertRaisesRegex(ValueError, "manifest mismatch for runnerImage"):
            self.verify_artifact()

        self.assertEqual(b"compiled assembly", (self.bin_output / "Example.dll").read_bytes())

    def test_missing_runner_version_provenance_is_rejected(self) -> None:
        manifest = self.create_artifact()
        del manifest["runnerImageVersion"]
        (self.artifact_dir / "source.json").write_text(
            json.dumps(manifest), encoding="utf-8"
        )

        with self.assertRaisesRegex(
            ValueError, "producer runner version provenance is missing"
        ):
            self.verify_artifact()

        self.assertEqual(b"compiled assembly", (self.bin_output / "Example.dll").read_bytes())

    def test_runner_os_and_architecture_mismatches_are_rejected(self) -> None:
        manifest = self.create_artifact()

        for field in ("runnerImageOS", "operatingSystem", "machine"):
            with self.subTest(field=field):
                altered = dict(manifest)
                altered[field] = f"{manifest[field]}-mismatch"
                (self.artifact_dir / "source.json").write_text(
                    json.dumps(altered), encoding="utf-8"
                )

                with self.assertRaisesRegex(
                    ValueError, f"manifest mismatch for {field}"
                ):
                    self.verify_artifact()

        self.assertEqual(b"compiled assembly", (self.bin_output / "Example.dll").read_bytes())

    def test_build_property_mismatch_is_rejected_before_output_restore(self) -> None:
        manifest = self.create_artifact()
        manifest["buildProperties"]["maxCpuCount"] = 2
        self.assertEqual(1, build_artifact.BUILD_PROPERTIES["maxCpuCount"])
        (self.artifact_dir / "source.json").write_text(
            json.dumps(manifest), encoding="utf-8"
        )

        with self.assertRaisesRegex(ValueError, "manifest mismatch for buildProperties"):
            self.verify_artifact()

        self.assertEqual(b"compiled assembly", (self.bin_output / "Example.dll").read_bytes())
        self.assertEqual("{}", (self.obj_output / "project.assets.json").read_text(encoding="utf-8"))

    def test_wrong_source_is_rejected_without_changing_outputs(self) -> None:
        self.create_artifact()
        (self.bin_output / "Example.dll").write_bytes(b"current output")

        with self.assertRaisesRegex(ValueError, "manifest mismatch for sourceSha"):
            self.verify_artifact(source_sha="fedcba9876543210fedcba9876543210fedcba98")

        self.assertEqual(b"current output", (self.bin_output / "Example.dll").read_bytes())

    def test_archive_digest_mismatch_is_rejected(self) -> None:
        self.create_artifact()
        archive = self.artifact_dir / build_artifact.ARCHIVE_NAME
        archive.write_bytes(archive.read_bytes() + b"tampered")

        with self.assertRaisesRegex(ValueError, "archive size mismatch"):
            self.verify_artifact()

    def test_traversal_member_is_rejected_before_extraction(self) -> None:
        manifest = self.create_artifact()
        archive = self.artifact_dir / build_artifact.ARCHIVE_NAME
        with tarfile.open(archive, mode="w:gz", compresslevel=1) as bundle:
            member = tarfile.TarInfo("../escaped.txt")
            member.size = 4
            import io

            bundle.addfile(member, io.BytesIO(b"evil"))
        manifest["archiveBytes"] = archive.stat().st_size
        manifest["archiveSha256"] = hashlib.sha256(archive.read_bytes()).hexdigest()
        (self.artifact_dir / "source.json").write_text(
            json.dumps(manifest), encoding="utf-8"
        )
        outside = self.root.parent / "escaped.txt"

        with self.assertRaisesRegex(ValueError, "unsafe archive path"):
            self.verify_artifact()

        self.assertFalse(outside.exists())

    def test_lookup_selects_only_successful_master_push_for_exact_sha(self) -> None:
        runs = {
            "workflow_runs": [
                {
                    "id": 99,
                    "run_attempt": 1,
                    "run_number": 99,
                    "head_sha": SOURCE_SHA,
                    "head_branch": "master",
                    "event": "pull_request",
                    "status": "completed",
                    "conclusion": "success",
                    "path": ".github/workflows/ci.yml",
                },
                {
                    "id": 101,
                    "run_attempt": 2,
                    "run_number": 101,
                    "head_sha": SOURCE_SHA,
                    "head_branch": "master",
                    "event": "push",
                    "status": "completed",
                    "conclusion": "success",
                    "path": ".github/workflows/ci.yml",
                },
            ]
        }
        artifacts = {
            "artifacts": [
                {
                    "id": 7,
                    "name": "auditsphere-release-build-101-2",
                    "expired": False,
                    "size_in_bytes": 123,
                }
            ]
        }

        def fake_api(_api_url: str, _token: str, path: str) -> dict[str, object]:
            return artifacts if "/artifacts?" in path else runs

        with patch.object(build_artifact, "_github_json", side_effect=fake_api):
            result = build_artifact.find_fast_build_artifact(
                api_url="https://api.github.com",
                token="test-token",
                repository="nirzaf/AuditSphere",
                branch="master",
                source_sha=SOURCE_SHA,
            )

        self.assertTrue(result["available"])
        self.assertEqual(101, result["runId"])
        self.assertEqual(2, result["runAttempt"])

    def test_partial_retry_uses_only_the_proven_inherited_producer(self) -> None:
        run = {
            "id": 101, "run_attempt": 2, "run_number": 101, "head_sha": SOURCE_SHA,
            "head_branch": "master", "event": "push", "status": "completed",
            "conclusion": "success", "path": ".github/workflows/ci.yml",
        }
        artifact = {
            "id": 7, "name": "auditsphere-release-build-101-1", "expired": False,
            "size_in_bytes": 123, "created_at": "2026-11-27T12:31:01Z",
        }
        job = {
            "name": "Build · .NET Release outputs", "run_id": 101, "head_sha": SOURCE_SHA,
            "status": "completed", "conclusion": "success",
            "started_at": "2026-11-27T11:59:49Z", "completed_at": "2026-11-27T12:31:04Z",
            "steps": [{
                "name": "Upload exact-run Release outputs", "conclusion": "success",
                "started_at": "2026-11-27T12:30:53Z", "completed_at": "2026-11-27T12:31:01Z",
            }],
        }
        cases = (
            ("carried producer", {}, {}, {}, True),
            ("expired artifact", {"expired": True}, {}, {}, False),
            ("late unrelated artifact", {"created_at": "2026-11-27T12:42:00Z"}, {}, {}, False),
            ("different source", {}, {"head_sha": "b" * 40}, {}, False),
            ("failed original producer", {}, {"conclusion": "failure"}, {}, False),
            ("new producer execution", {}, {}, {"started_at": "2026-11-27T12:00:00Z"}, False),
            ("skipped latest producer", {}, {}, {"conclusion": "skipped"}, False),
            ("unproven original upload", {}, {"steps": []}, {}, False),
        )
        for label, artifact_changes, old_changes, current_changes, available in cases:
            with self.subTest(label=label):
                def fake_api(_api_url: str, _token: str, path: str) -> dict[str, object]:
                    if "/artifacts?" in path:
                        return {"artifacts": [artifact | artifact_changes]}
                    if "/attempts/1/jobs?" in path:
                        return {"jobs": [job | {"id": 501, "run_attempt": 1} | old_changes]}
                    if "/attempts/2/jobs?" in path:
                        return {"jobs": [job | {"id": 502, "run_attempt": 2} | current_changes]}
                    return {"workflow_runs": [run]} if "event=push" in path else {"workflow_runs": []}

                with patch.object(build_artifact, "_github_json", side_effect=fake_api):
                    selected = build_artifact.find_fast_build_artifact(
                        api_url="https://api.github.com", token="test-token",
                        repository="nirzaf/AuditSphere", branch="master", source_sha=SOURCE_SHA,
                    )
                self.assertEqual(available, selected["available"])
                if available:
                    self.assertEqual(1, selected["runAttempt"])
                    self.assertEqual(artifact["name"], selected["artifactName"])
                    self.assertEqual(SOURCE_SHA, selected["sourceSha"])

    def test_find_cli_emits_workflow_outputs_for_available_and_missing_artifacts(self) -> None:
        output = Path(self.temp.name) / "github-output"
        available = {
            "available": True,
            "runId": 101,
            "runAttempt": 2,
            "artifactId": 7,
            "artifactName": "auditsphere-release-build-101-2",
            "reason": "exact-source artifact found",
        }
        for result in (available, {"available": False, "reason": "no matching artifact"}):
            with self.subTest(available=result["available"]):
                output.write_text("", encoding="utf-8")
                argv = [
                    "ci_build_artifact.py", "find", "--api-url", "https://api.github.com",
                    "--repository", "nirzaf/AuditSphere", "--branch", "master",
                    "--source-sha", SOURCE_SHA, "--github-output", str(output),
                ]
                with patch.object(sys, "argv", argv), patch.object(
                    build_artifact, "find_fast_build_artifact", return_value=result
                ), patch("builtins.print"):
                    self.assertEqual(0, build_artifact.main())

                fields = dict(line.split("=", 1) for line in output.read_text().splitlines())
                self.assertEqual("true" if result["available"] else "false", fields["available"])
                self.assertEqual(str(result.get("runId", "")), fields["run_id"])
                self.assertEqual(str(result.get("runAttempt", "")), fields["run_attempt"])
                self.assertEqual(result.get("artifactName", ""), fields["artifact_name"])

    def test_lookup_accepts_successful_manual_master_ci_artifact_for_exact_sha(self) -> None:
        runs_by_event = {
            "push": {"workflow_runs": []},
            "workflow_dispatch": {
                "workflow_runs": [
                    {
                        "id": 202,
                        "run_attempt": 1,
                        "run_number": 202,
                        "head_sha": SOURCE_SHA,
                        "head_branch": "master",
                        "event": "workflow_dispatch",
                        "status": "completed",
                        "conclusion": "success",
                        "path": ".github/workflows/ci.yml",
                    },
                    {
                        "id": 203,
                        "run_attempt": 1,
                        "run_number": 203,
                        "head_sha": SOURCE_SHA,
                        "head_branch": "feature/untrusted",
                        "event": "workflow_dispatch",
                        "status": "completed",
                        "conclusion": "success",
                        "path": ".github/workflows/ci.yml",
                    },
                ]
            },
        }
        artifacts = {
            "artifacts": [
                {
                    "id": 9,
                    "name": "auditsphere-release-build-202-1",
                    "expired": False,
                    "size_in_bytes": 456,
                }
            ]
        }

        def fake_api(_api_url: str, _token: str, path: str) -> dict[str, object]:
            if "/artifacts?" in path:
                return artifacts
            event = "workflow_dispatch" if "event=workflow_dispatch" in path else "push"
            return runs_by_event[event]

        with patch.object(build_artifact, "_github_json", side_effect=fake_api):
            result = build_artifact.find_fast_build_artifact(
                api_url="https://api.github.com",
                token="test-token",
                repository="nirzaf/AuditSphere",
                branch="master",
                source_sha=SOURCE_SHA,
            )

        self.assertTrue(result["available"])
        self.assertEqual(202, result["runId"])
        self.assertEqual("exact-source successful master CI artifact found", result["reason"])

    def test_lookup_falls_back_when_actions_read_is_unavailable(self) -> None:
        error = urllib.error.HTTPError("https://api.github.com", 403, "forbidden", {}, None)
        with patch.object(build_artifact, "_github_json", side_effect=error):
            result = build_artifact.find_fast_build_artifact(
                api_url="https://api.github.com",
                token="test-token",
                repository="nirzaf/AuditSphere",
                branch="master",
                source_sha=SOURCE_SHA,
            )

        self.assertFalse(result["available"])
        self.assertEqual("GitHub Actions API unavailable (HTTP 403)", result["reason"])

    def test_angular_lookup_skips_docs_only_run_and_selects_exact_master_artifact(self) -> None:
        runs_by_event = {
            "push": {
                "workflow_runs": [
                    {
                        "id": 303,
                        "run_attempt": 1,
                        "run_number": 303,
                        "head_sha": SOURCE_SHA,
                        "head_branch": "master",
                        "event": "push",
                        "status": "completed",
                        "conclusion": "success",
                        "path": ".github/workflows/ci.yml",
                    },
                    {
                        "id": 302,
                        "run_attempt": 1,
                        "run_number": 302,
                        "head_sha": SOURCE_SHA,
                        "head_branch": "master",
                        "event": "push",
                        "status": "completed",
                        "conclusion": "success",
                        "path": ".github/workflows/ci.yml",
                    },
                    {
                        "id": 301,
                        "run_attempt": 1,
                        "run_number": 301,
                        "head_sha": SOURCE_SHA,
                        "head_branch": "feature/untrusted",
                        "event": "push",
                        "status": "completed",
                        "conclusion": "success",
                        "path": ".github/workflows/ci.yml",
                    },
                ]
            },
            "workflow_dispatch": {"workflow_runs": []},
        }
        artifacts_by_run = {
            303: {"artifacts": []},  # A successful docs-only run has no Angular bundle.
            302: {
                "artifacts": [
                    {"id": 9002, "name": "angular-ui-browser", "expired": False, "size_in_bytes": 1234}
                ]
            },
        }

        def fake_api(_api_url: str, _token: str, path: str) -> dict[str, object]:
            if "/artifacts?" in path:
                run_id = int(path.split("/runs/")[1].split("/")[0])
                return artifacts_by_run[run_id]
            event = "workflow_dispatch" if "event=workflow_dispatch" in path else "push"
            return runs_by_event[event]

        with patch.object(build_artifact, "_github_json", side_effect=fake_api):
            result = build_artifact.find_angular_bundle_artifact(
                api_url="https://api.github.com",
                token="test-token",
                repository="nirzaf/AuditSphere",
                branch="master",
                source_sha=SOURCE_SHA,
            )

        self.assertTrue(result["available"])
        self.assertEqual(302, result["runId"])
        self.assertEqual(1, result["runAttempt"])
        self.assertEqual(9002, result["artifactId"])
        self.assertEqual(SOURCE_SHA, result["sourceSha"])

    def test_angular_lookup_falls_back_for_expired_or_missing_artifact(self) -> None:
        runs = {
            "workflow_runs": [
                {
                    "id": 401,
                    "run_attempt": 1,
                    "run_number": 401,
                    "head_sha": SOURCE_SHA,
                    "head_branch": "master",
                    "event": "push",
                    "status": "completed",
                    "conclusion": "success",
                    "path": ".github/workflows/ci.yml",
                }
            ]
        }
        artifacts = {
            "artifacts": [
                {"id": 1, "name": "angular-ui-browser", "expired": True, "size_in_bytes": 400},
                {"id": 2, "name": "angular-ui-browser", "expired": False, "size_in_bytes": 0},
            ]
        }

        def fake_api(_api_url: str, _token: str, path: str) -> dict[str, object]:
            return artifacts if "/artifacts?" in path else runs

        with patch.object(build_artifact, "_github_json", side_effect=fake_api):
            result = build_artifact.find_angular_bundle_artifact(
                api_url="https://api.github.com",
                token="test-token",
                repository="nirzaf/AuditSphere",
                branch="master",
                source_sha=SOURCE_SHA,
            )

        self.assertFalse(result["available"])
        self.assertEqual("no matching retained exact-source Angular artifact", result["reason"])

    def test_prepare_angular_context_copies_bundle_and_removes_placeholder(self) -> None:
        artifact = Path(self.temp.name) / "angular-artifact"
        artifact.mkdir()
        (artifact / "index.html").write_text("<html>tested exact-source bundle</html>", encoding="utf-8")
        (artifact / "main.js").write_text("bundle", encoding="utf-8")
        assets = artifact / "assets"
        assets.mkdir()
        (assets / "logo.svg").write_text("<svg />", encoding="utf-8")
        release_assets = self.root / "release-assets" / "angular"
        release_assets.mkdir(parents=True)
        (release_assets / ".keep").touch()

        result = build_artifact.prepare_angular_docker_context(
            artifact_dir=artifact,
            context_dir=self.root,
        )

        self.assertTrue(result["available"])
        self.assertEqual(3, result["fileCount"])
        self.assertFalse((release_assets / ".keep").exists())
        self.assertEqual("bundle", (release_assets / "main.js").read_text(encoding="utf-8"))
        self.assertEqual("<svg />", (release_assets / "assets" / "logo.svg").read_text(encoding="utf-8"))

    def test_prepare_angular_context_keeps_fallback_when_bundle_is_missing(self) -> None:
        artifact = Path(self.temp.name) / "missing-angular-artifact"
        release_assets = self.root / "release-assets" / "angular"
        release_assets.mkdir(parents=True)
        placeholder = release_assets / ".keep"
        placeholder.touch()

        result = build_artifact.prepare_angular_docker_context(
            artifact_dir=artifact,
            context_dir=self.root,
        )

        self.assertFalse(result["available"])
        self.assertTrue(placeholder.is_file())

    def test_prepare_angular_context_rejects_symlinked_release_assets_parent(self) -> None:
        artifact = Path(self.temp.name) / "angular-artifact"
        artifact.mkdir()
        (artifact / "index.html").write_text("<html />", encoding="utf-8")
        real_assets = self.root / "actual-release-assets"
        real_assets.mkdir()
        (self.root / "release-assets").symlink_to(real_assets, target_is_directory=True)

        with self.assertRaisesRegex(ValueError, "cannot be symlinks"):
            build_artifact.prepare_angular_docker_context(
                artifact_dir=artifact,
                context_dir=self.root,
            )

    def test_prepare_angular_context_falls_back_for_symlinked_artifact_root(self) -> None:
        artifact = Path(self.temp.name) / "angular-artifact"
        artifact.mkdir()
        (artifact / "index.html").write_text("<html />", encoding="utf-8")
        artifact_link = Path(self.temp.name) / "angular-artifact-link"
        artifact_link.symlink_to(artifact, target_is_directory=True)

        result = build_artifact.prepare_angular_docker_context(
            artifact_dir=artifact_link,
            context_dir=self.root,
        )

        self.assertFalse(result["available"])
        self.assertEqual("downloaded Angular bundle root cannot be a symlink", result["reason"])


if __name__ == "__main__":
    unittest.main()
