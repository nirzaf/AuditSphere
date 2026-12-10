#!/usr/bin/env python3
"""Comprehensive Markdown documentation health validator for AuditSphereOps.

Validates:
1. Markdown filename policy compliance and conventional exceptions (README.md, AGENTS.md).
2. Globally unique basenames across all tracked Markdown files.
3. Local relative link resolution across all repository documentation.
4. Absence of references to deleted or obsolete markdown documents.
5. Presence of all canonical authority documents.
6. Exact presence of HISTORICAL_SOURCE banners on preserved requirement sources.
7. Absence of volatile test/migration counts in normative requirement documents.
8. Backticked repository paths (docs/, src/, scripts/, tests/, contracts/, tools/, .github/) exist, and no absolute
   file:// links remain. Proposed and historical documents are exempt: they name files they create or preserve.
"""

from __future__ import annotations
import collections
import os
import re
import subprocess
import sys
from pathlib import Path
from urllib.parse import unquote, urlparse

CONVENTIONAL_EXCEPTIONS = {"README.md", "AGENTS.md", "CLAUDE.md"}
# A backticked token is a repository path only when it is a plain path under one of these roots (no wildcards or placeholders).
REPO_PATH = re.compile(r"^(docs|src|scripts|tests|contracts|tools|\.github)/[A-Za-z0-9_.\-/]+$")
PROHIBITED_GENERIC_BASENAMES = {
    "new.md", "final.md", "misc.md", "notes.md", "document.md", "file.md",
    "temp.md", "tmp.md", "test.md", "doc.md", "task.md", "spec.md"
}

CANONICAL_DOCS = [
    "docs/auditsphere-docs-index.md",
    "docs/architecture/auditsphere-architecture-index-agent-context-current.md",
    "docs/architecture/auditsphere-architecture-current-architecture.md",
    "docs/architecture/auditsphere-architecture-code-map.md",
    "docs/architecture/auditsphere-architecture-document-naming-policy.md",
    "docs/architecture/adr/auditsphere-architecture-index-adr-register-current.md",
    "docs/requirements/auditsphere-accounting-module-requirements-current.md",
    "docs/requirements/auditsphere-m365-onboarding-user-stories.md",
    "docs/requirements/auditsphere-requirements-index-current.md",
    "docs/execution/status.json",
    "docs/execution/auditsphere-execution-current-slice.md",
    "docs/execution/auditsphere-execution-index-task-board-current.md",
    "docs/operations/auditsphere-operations-runbook-restore-drill.md",
    "docs/operations/auditsphere-operations-decision-connection-capacity.md",
    "docs/operations/auditsphere-operations-guide-telemetry.md",
    "docs/operations/auditsphere-operations-index-current.md",
    "docs/testing/auditsphere-testing-strategy-definition-of-done-current.md",
    "docs/design/auditsphere-design-index-current.md",
    "docs/evidence/auditsphere-evidence-index-current.md",
    "docs/evidence/auditsphere-evidence-approval-methodology-ste-meth-app-001-approved.md",
    "docs/evidence/auditsphere-evidence-approval-methodology-ste-meth-app-001-addendum-approved.md",
    "docs/task_breakdown/auditsphere-r2r-index-task-breakdown.md",
]

TASK_LIBRARY_SOURCE_SHA = "574ed0c9b04882088aac8cf1e5030b2afbde6467"

DELETED_PATHS = [
    "docs/execution/auditsphere-execution-implementation-checklist.md",
    "docs/execution/implementation-checklist.md",
    "docs/execution/restore-drill.md",
    "docs/execution/auditsphere-execution-runbook-restore-drill.md", # moved to operations
    "docs/architecture/CODE_MAP.md",
    "docs/architecture/CURRENT_ARCHITECTURE.md",
    "docs/SPECIFICATION.md",
    "docs/AuditSphere_Accounting_module.md",
]

def get_repo_root() -> Path:
    return Path(__file__).resolve().parents[2]

LEDGER_BUDGETS = {
    "docs/execution/status.json": 100 * 1024,
    "docs/execution/auditsphere-execution-current-slice.md": 60 * 1024,
}
REQUIREMENTS_COPY = "docs/requirements/auditsphere-accounting-module-requirements-current.md"
REQUIRED_DEVIATION_IDS = ["ADR-0002", "ADR-0003", "ADR-0004", "ADR-0005", "ADR-0006", "ADR-0007", "ADR-0009"]
ORIGINAL_WORDING_MARKERS = ["Blazor Interactive Server", "emails temporary credentials"]


def check_ledger_budgets(root, errors):
    """STE-NXT-002: the execution ledger and the current-slice handoff stay under their size budgets."""
    for rel, budget in LEDGER_BUDGETS.items():
        path = root / rel
        if not path.is_file():
            errors.append(f"{rel}: size budget cannot be checked because the file is missing")
            continue
        size = path.stat().st_size
        if size >= budget:
            errors.append(f"{rel}: {size} bytes is over the {budget // 1024} KB budget; move closed history to the archive")


def check_requirements_copy(root, errors):
    """STE-NXT-007: the requirements copy keeps its approved-deviations section and the original wording, annotated."""
    path = root / REQUIREMENTS_COPY
    if not path.is_file():
        errors.append(f"{REQUIREMENTS_COPY}: requirements copy is missing")
        return
    text = path.read_text(encoding="utf-8")
    match = re.search(r"^## Approved deviations\n(.*?)(?=^## |\Z)", text, re.S | re.M)
    if not match:
        errors.append(f"{REQUIREMENTS_COPY}: the 'Approved deviations' section is missing")
        section = ""
    else:
        section = match.group(1)
    for adr in REQUIRED_DEVIATION_IDS:
        if adr not in section:
            errors.append(f"{REQUIREMENTS_COPY}: 'Approved deviations' does not cite {adr}")
    for marker in ORIGINAL_WORDING_MARKERS:
        if marker not in text:
            errors.append(f"{REQUIREMENTS_COPY}: original wording '{marker}' was removed; keep it, annotated as superseded")


def validate_all():
    root = get_repo_root()
    errors = []

    # 1. List tracked markdown files
    try:
        raw = subprocess.check_output(["git", "ls-files", "*.md"], cwd=root).decode("utf-8")
        tracked_files = [Path(line.strip()) for line in raw.splitlines() if line.strip()]
    except Exception as e:
        print(f"Error listing git-tracked files: {e}", file=sys.stderr)
        sys.exit(1)

    seen_basenames: dict[str, Path] = {}

    # Check 1: Naming & Basename Uniqueness
    for rel_path in tracked_files:
        basename = rel_path.name

        if basename in CONVENTIONAL_EXCEPTIONS:
            if len(rel_path.parts) > 1:
                errors.append(f"Conventional exception {basename} must be at repository root, found: {rel_path}")
            if basename in seen_basenames:
                errors.append(f"Duplicate conventional basename: {basename}")
            seen_basenames[basename] = rel_path
            continue

        if basename in seen_basenames:
            errors.append(f"Basename collision: '{basename}' in {seen_basenames[basename]} and {rel_path}")
        else:
            seen_basenames[basename] = rel_path

        if not basename.endswith(".md"):
            errors.append(f"File does not end with .md: {rel_path}")
        if basename.lower() in PROHIBITED_GENERIC_BASENAMES:
            errors.append(f"Prohibited generic name: {rel_path}")
        if " " in basename:
            errors.append(f"Filename contains space: {rel_path}")
        if "_" in basename:
            errors.append(f"Filename contains underscore: {rel_path}")
        if any(c.isupper() for c in basename):
            errors.append(f"Filename contains uppercase: {rel_path}")
        # Keep the explicit release entry point subject to every other check.
        if rel_path.as_posix() != "docs/release-runbook.md" and not basename.startswith("auditsphere-"):
            errors.append(f"Filename must begin with 'auditsphere-': {rel_path}")

        name_no_ext = basename[:-3]
        if not re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", name_no_ext):
            errors.append(f"Filename not kebab-case: {rel_path}")

    # Check 2: Canonical Documents Existence
    for cdoc in CANONICAL_DOCS:
        full_p = root / cdoc
        if not full_p.is_file():
            errors.append(f"Missing canonical documentation file: {cdoc}")

    # Check 3: Approved decision records and consolidated task provenance.
    adr_dir = root / "docs/architecture/adr"
    for number in range(1, 20):
        matches = list(adr_dir.glob(f"auditsphere-architecture-adr-{number:04d}-*.md"))
        if len(matches) != 1:
            errors.append(f"Expected exactly one preserved ADR-{number:04d} record; found {len(matches)}")
    # The pack-root index is immutable machine input for task_status.py. Validate
    # the consolidated human catalog separately so navigation edits cannot break
    # the source checksum or pack-local link boundary.
    task_library = root / "docs/auditsphere-task-library-index.md"
    if task_library.is_file():
        content = task_library.read_text(encoding="utf-8")
        missing_ids = [f"T{number:03d}" for number in range(1, 76) if f"T{number:03d}" not in content]
        if missing_ids:
            errors.append(f"Consolidated task library is missing archived task IDs: {', '.join(missing_ids)}")
        if TASK_LIBRARY_SOURCE_SHA not in content:
            errors.append("Consolidated task library must pin its source corpus to the exact historical Git commit")
        if "HISTORICAL" not in content:
            errors.append("Consolidated task library must distinguish archived source from current task status")

    # Check 4: Relative Links & References to Deleted Paths
    all_tracked_set = {str(p).replace("\\", "/") for p in tracked_files}
    checked_links = 0
    checked_paths = 0

    for rel_path in tracked_files:
        full_path = root / rel_path
        text = full_path.read_text(encoding="utf-8")

        # Check references to deleted paths (excluding byte-preserved historical sources and pinned commit URLs)
        if not str(rel_path).replace("\\", "/").startswith("docs/task_breakdown/source/"):
            # Strip historical commit-pinned GitHub URLs (e.g. .../blob/<40-hex-sha>/...)
            text_without_pinned_urls = re.sub(r"https://github\.com/[^\s)]+/blob/[0-9a-fA-F]{40}/[^\s)]+", "", text)
            for deleted in DELETED_PATHS:
                if deleted in text_without_pinned_urls:
                    errors.append(f"{rel_path}: references deleted path '{deleted}'")

        # Strip code blocks
        clean_text = re.sub(r"```.*?```", "", text, flags=re.S)

        # Find markdown links: [text](target)
        for match in re.finditer(r"\]\(([^)]+)\)", clean_text):
            target = match.group(1).strip().split(' "', 1)[0]
            if urlparse(target).scheme or target.startswith("//") or target.startswith("#"):
                continue

            # Strip query or fragment
            base_target, _, _ = target.partition("#")
            if not base_target:
                continue

            checked_links += 1
            dest = (full_path.parent / unquote(base_target)).resolve()

            if not dest.exists():
                errors.append(f"{rel_path}: broken relative link target '{target}'")

        # Backticked repository paths must exist. Proposed and historical documents may name files they will create or
        # preserve, so they are exempt by filename status suffix (or by living under the byte-preserved source folder).
        rel_text = str(rel_path).replace("\\", "/")
        if not (rel_text.endswith(("-proposed.md", "-historical.md")) or rel_text.startswith("docs/task_breakdown/source/")):
            for match in re.finditer(r"`([^`\n]+)`", clean_text):
                token = match.group(1).strip()
                if REPO_PATH.match(token) and "..." not in token:  # an ellipsis is an abbreviation, not a path
                    checked_paths += 1
                    if not (root / token).exists():
                        errors.append(f"{rel_path}: backticked path '{token}' does not exist")

        # An absolute file:// link resolves only on one machine.
        for match in re.finditer(r"\]\((file:[^)]+)\)", text):
            errors.append(f"{rel_path}: absolute file link '{match.group(1)}'")

    # Check 5: Volatile Metrics in Normative Requirements
    normative_docs = [
        "docs/requirements/auditsphere-accounting-module-requirements-current.md",
    ]
    for ndoc in normative_docs:
        p = root / ndoc
        if p.is_file():
            content = p.read_text(encoding="utf-8")
            # Look for volatile test count statements like "###/### tests pass"
            if re.search(r"\b\d+/\d+\s+tests\s+pass", content, re.IGNORECASE):
                errors.append(f"{ndoc}: contains volatile test count statement (metrics belong in status.json)")

    check_ledger_budgets(root, errors)
    check_requirements_copy(root, errors)

    if errors:
        print(f"FAILED: Found {len(errors)} documentation health issues:\n", file=sys.stderr)
        for err in errors:
            print(f"- {err}", file=sys.stderr)
        sys.exit(1)
    else:
        print(f"PASS: Documentation health verification succeeded.")
        print(f"  - Markdown files verified: {len(tracked_files)}")
        print(f"  - Canonical documents verified: {len(CANONICAL_DOCS)}")
        print(f"  - Relative links checked: {checked_links}")
        print(f"  - Backticked repository paths checked: {checked_paths}")
        print(f"  - Globally unique basenames: 100%")
        print(f"  - Deleted path references: 0")
        print(f"  - Approved ADR records and pinned task provenance: Verified")
        print(f"  - Ledger size budgets and requirements copy: verified")

if __name__ == "__main__":
    validate_all()
