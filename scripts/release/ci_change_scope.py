#!/usr/bin/env python3
"""Select fast CI paths while keeping every unapproved or ambiguous diff fail-closed."""

from __future__ import annotations

import os
import subprocess
import sys
from pathlib import Path, PurePosixPath


PG19_PREFLIGHT_PATHS = frozenset(
    {
        "scripts/db/postgresql_major_upgrade_preflight.py",
        "scripts/db/tests/test_postgresql_major_upgrade_preflight.py",
    }
)
FAST_GATE_PATHS = frozenset({"scripts/release/ci_change_scope.py", ".github/workflows/ci.yml"})
TASK_BOARD_GENERATOR = "scripts/docs/build-task-board.py"
LOCAL_PACKET_PATHS = frozenset({"scripts/agent/agent-check.py", "scripts/agent/test_agent_check.py"})
UI_APP_SPEC_PREFIX = "src/AuditSphereOps.Ui/src/app/"
# This timing input is validated by the always-on release-helper test cohort and is not shipped.
E2E_TIMING_PROFILE_PATH = "scripts/release/e2e_test_collection_duration_profile.json"
# These files only collect diagnostic counters. They are never copied into runtime images.
CI_SAMPLER_PATHS = frozenset({"scripts/release/ci-api-resource-sampler.py",
                              "scripts/release/test_ci_api_resource_sampler.py"})


def classify_paths(paths: list[str], *, preflight_files_present: bool = True) -> str:
    """Classify only known documentation and isolated verification paths as narrow."""
    if not paths:
        return "application-paths"

    has_pg19_preflight = False
    has_local_packet = False
    has_ui_specs = False
    has_e2e_timing_profile = False
    has_ci_sampler = False
    for raw_path in paths:
        path = PurePosixPath(raw_path)
        if path.is_absolute() or ".." in path.parts or "\\" in raw_path:
            return "application-paths"
        if raw_path in {"AGENTS.md", "docs/execution/status.json", TASK_BOARD_GENERATOR}:
            continue
        if raw_path in PG19_PREFLIGHT_PATHS:
            has_pg19_preflight = True
            continue
        if raw_path in LOCAL_PACKET_PATHS:
            has_local_packet = True
            continue
        if raw_path == E2E_TIMING_PROFILE_PATH:
            has_e2e_timing_profile = True
            continue
        if raw_path in CI_SAMPLER_PATHS:
            has_ci_sampler = True
            continue
        if raw_path.startswith(UI_APP_SPEC_PREFIX) and raw_path.endswith(".spec.ts"):
            has_ui_specs = True
            continue
        # API publication includes the task cards as runtime content.
        if raw_path.startswith("docs/task_breakdown/tasks/"):
            return "application-paths"
        docs_markdown = path.suffix.lower() == ".md" and (
            raw_path == "README.md"
            or raw_path.startswith("docs/")
            or path.parts[:2] == ("infra", "hostinger-acceptance")
        )
        if not docs_markdown:
            return "application-paths"
    if has_ci_sampler and (has_ui_specs or has_pg19_preflight or has_local_packet or has_e2e_timing_profile):
        return "application-paths"
    if has_ci_sampler:
        return "ci-sampler-only"
    if has_ui_specs and (has_pg19_preflight or has_local_packet):
        return "application-paths"
    if has_pg19_preflight:
        return "pg19-preflight-only" if preflight_files_present else "application-paths"
    if has_local_packet:
        return "local-packet-only"
    if has_ui_specs:
        return "ui-tests-only"
    if has_e2e_timing_profile:
        return "e2e-timing-profile-only"
    return "docs-content-only"


def requires_application_checks(paths: list[str]) -> bool:
    """Keep the complete Angular gate for production UI and UI-spec changes."""
    return classify_paths(paths) in {"application-paths", "ui-tests-only"}


def requires_dotnet_build(paths: list[str]) -> bool:
    """Compile .NET only when a server, shared, or release path is in the diff."""
    return classify_paths(paths) == "application-paths"


def requires_integrity_checks(paths: list[str]) -> bool:
    """Run a small PostgreSQL denial cohort for changed trust or ledger boundaries."""
    prefixes = (
        "src/AuditSphereOps.Application/Security/", "src/AuditSphereOps.Domain/Security/",
        "src/AuditSphereOps.Api/Authentication/", "src/AuditSphereOps.Api/HttpBoundary/",
        "src/AuditSphereOps.Application/Accounting/", "src/AuditSphereOps.Domain/Accounting/",
        "src/AuditSphereOps.Application/Practice/Ledger", "src/AuditSphereOps.Domain/Practice/FirmLedger",
        "src/AuditSphereOps.Application/Practice/PracticeTimeService",
        "src/AuditSphereOps.Migrations/",
    )
    owners = FAST_GATE_PATHS | {
        "src/AuditSphereOps.Api/Ui/UiEndpoints.Administration.cs",
        "src/AuditSphereOps.Application/Practice/EngagementWorkflowTaskService.cs",
        "tests/AuditSphereOps.Domain.Tests/PracticeTimeTests.cs",
    }
    markers = ("Authorization", "TrustedActorResolver", "DbContext.Security", "UiEndpoints.Finance")
    return not paths or any(
        path in owners or path.startswith(prefixes) or any(marker in path for marker in markers)
        for path in paths
    )


def requires_http_boundary_checks(paths: list[str]) -> bool:
    """Select the API host, session and HTTP middleware verification cohort."""
    prefixes = (
        "src/AuditSphereOps.Api/Authentication/",
        "src/AuditSphereOps.Api/HttpBoundary/",
        "src/AuditSphereOps.Api/ApiHost.Authentication",
    )
    owners = FAST_GATE_PATHS | {
        "src/AuditSphereOps.Api/ApiHost.cs",
        "src/AuditSphereOps.Api/ApiHost.ForwardedHeaders.cs",
        "src/AuditSphereOps.Api/ApiHost.HttpBoundary.cs",
        "src/AuditSphereOps.Api/Ui/UiEndpoints.cs",
        "tests/AuditSphereOps.Api.Tests/HttpBoundarySecurityTests.cs",
    }
    return not paths or any(path in owners or path.startswith(prefixes) for path in paths)


def _set_output(
    full_build: bool,
    reason: str,
    *,
    dotnet_build: bool | None = None,
    integrity_checks: bool = True,
    http_boundary_checks: bool = True,
) -> None:
    output_path = os.environ.get("GITHUB_OUTPUT")
    if not output_path:
        raise RuntimeError("GITHUB_OUTPUT is required")
    if dotnet_build is None:
        dotnet_build = full_build
    with open(output_path, "a", encoding="utf-8") as output:
        output.write(f"full_build={'true' if full_build else 'false'}\n")
        output.write(f"dotnet_build={'true' if dotnet_build else 'false'}\n")
        output.write(f"classification={reason}\n")
        output.write(f"integrity_checks={'true' if integrity_checks else 'false'}\n")
        output.write(f"http_boundary_checks={'true' if http_boundary_checks else 'false'}\n")


def main() -> int:
    event_name = os.environ.get("EVENT_NAME", "")
    ref_name = os.environ.get("REF_NAME", "")
    before = os.environ.get("BEFORE_SHA", "")
    head = os.environ.get("HEAD_SHA", "")

    # PRs and operator-dispatched checks always run the full application gate.
    if event_name != "push" or ref_name != "refs/heads/master":
        _set_output(True, "full-event")
        print("Running full application checks for this event.")
        return 0

    if len(before) != 40 or set(before) == {"0"} or len(head) != 40:
        _set_output(True, "missing-or-invalid-sha")
        print("Could not establish a valid push range; running full application checks.")
        return 0

    try:
        exists = subprocess.run(
            ["git", "cat-file", "-e", f"{before}^{{commit}}"],
            check=False,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        ).returncode == 0
        if not exists:
            fetch = subprocess.run(
                ["git", "fetch", "--no-tags", "--depth=1", "origin", before],
                check=False,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            if fetch.returncode != 0:
                raise RuntimeError("push base commit could not be fetched")

        result = subprocess.run(
            ["git", "diff", "--no-renames", "--name-only", "-z", before, head],
            check=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        )
        paths = [item.decode("utf-8", errors="strict") for item in result.stdout.split(b"\0") if item]
    except (OSError, subprocess.SubprocessError, UnicodeDecodeError, RuntimeError) as error:
        _set_output(True, "diff-unavailable")
        print(f"Could not classify the push diff ({error}); running full application checks.")
        return 0

    preflight_files_present = all(path.is_file() for path in map(Path, PG19_PREFLIGHT_PATHS))
    reason = classify_paths(paths, preflight_files_present=preflight_files_present)
    full_build = reason in {"application-paths", "ui-tests-only"}
    dotnet_build = reason == "application-paths"
    if not full_build and TASK_BOARD_GENERATOR in paths:
        # Generator-only pushes still have to reproduce the checked-in task board.
        subprocess.run([sys.executable, TASK_BOARD_GENERATOR, "--check"], check=True)
    _set_output(
        full_build,
        reason,
        dotnet_build=dotnet_build,
        integrity_checks=dotnet_build and requires_integrity_checks(paths),
        http_boundary_checks=dotnet_build and requires_http_boundary_checks(paths),
    )
    print(f"CI classification: {reason}; changed paths: {len(paths)}.")
    if not paths:
        print("An empty diff fails closed to full application checks.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
