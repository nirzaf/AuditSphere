#!/usr/bin/env python3
"""Build the source-pinned Revision 2.3 census and static code-path trace.

The older completion-requirement-manifest.json remains a historical v2.2
inventory. Requirement text is pinned to its approved source commit; the
separate trace overlay records hashed owning paths without claiming behavioral,
professional, browser, database, CI, or live-provider acceptance.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import subprocess
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
AUTHORITY_INDEX = Path("docs/requirements/auditsphere-requirements-index-current.md")
PRODUCT_BRIEF = Path("docs/requirements/auditsphere-requirements-specification-product-brief-current.md")
ACCOUNTING_REQUIREMENTS = Path("docs/requirements/auditsphere-accounting-module-requirements-current.md")
SPEC = Path("docs/requirements/auditsphere-requirements-specification-complete-practice-management-current.md")
DOMAIN_GLOSSARY = Path("docs/requirements/auditsphere-requirements-catalog-domain-glossary-current.md")
M365 = Path("docs/requirements/auditsphere-m365-onboarding-user-stories.md")
DECISIONS = Path("docs/spec/completion-policy-decisions.json")
OUTPUT = Path("docs/spec/completion-requirement-manifest-r2.3.json")
TRACE_OVERLAY = Path("docs/spec/completion-requirement-traces-r2.3.json")
# Advance this only when an approved canonical requirements or ADR source changes.
PINNED_SOURCE_SHA = "37be471d685cca94bacddff3a5b3ff70d79118df"
# Requirement text and implementation traces have separate immutable sources.
TRACE_SOURCE_SHA = "a1b7605bbe1037b1ab5941c7b9230d4fbf2a7e23"

CONTROL_HEADING = re.compile(r"^###\s+(?P<id>(?:ARCH|CTRL|M[1-5]|SEC|OPS|UX)-\d{2})\s+(?P<title>.+?)\s*$")
WF_HEADING = re.compile(r"^###\s+(?P<id>WF-\d{2})\s+·\s+(?P<title>.+?)\s+\((?P<detail>[^)]*)\)\s*$")
WF_PROCEDURE = re.compile(
    r"^\s*\d+\.\s+<a id=\"(?P<id>WF-\d{2}-\d{2})\"></a>\*\*(?P=id)\*\*\s+(?P<title>.+?)\s*$"
)
ACCEPTANCE_ROW = re.compile(r"^\|\s*<a id=\"(?P<id>AC-\d{2})\"></a>(?P=id)\s*\|")
M365_HEADING = re.compile(r"^##\s+(?P<id>M365-S\d{2})\s+(?P<title>.+?)\s*$")


def git(*args: str) -> str:
    return subprocess.run(
        ["git", *args], cwd=ROOT, check=True, text=True, capture_output=True
    ).stdout.strip()


def source_commit(adr_sources: list[Path]) -> tuple[str, str]:
    sources = [
        AUTHORITY_INDEX,
        PRODUCT_BRIEF,
        ACCOUNTING_REQUIREMENTS,
        SPEC,
        DOMAIN_GLOSSARY,
        M365,
        DECISIONS,
        *adr_sources,
    ]
    git("cat-file", "-e", f"{PINNED_SOURCE_SHA}^{{commit}}")
    for path in sources:
        try:
            pinned = subprocess.run(
                ["git", "show", f"{PINNED_SOURCE_SHA}:{path.as_posix()}"],
                cwd=ROOT,
                check=True,
                capture_output=True,
            ).stdout
            current = (ROOT / path).read_bytes()
        except (OSError, subprocess.CalledProcessError) as exc:
            raise ValueError(f"cannot read pinned canonical source {path}") from exc
        if current != pinned:
            raise ValueError(
                f"canonical manifest source {path} differs from {PINNED_SOURCE_SHA}; "
                "review the approved source change and advance PINNED_SOURCE_SHA"
            )
    return PINNED_SOURCE_SHA, git("rev-parse", f"{PINNED_SOURCE_SHA}^{{tree}}")


def read_lines(path: Path) -> list[str]:
    return (ROOT / path).read_text(encoding="utf-8").splitlines()


def apply_source_traces(
    rows: list[dict[str, object]]
) -> dict[str, object]:
    overlay_bytes = (ROOT / TRACE_OVERLAY).read_bytes()
    overlay = json.loads(overlay_bytes)
    if overlay.get("schemaVersion") != 1 or overlay.get("sourceSha") != TRACE_SOURCE_SHA:
        raise ValueError("source trace overlay schema or sourceSha does not match the pinned implementation source")
    git("cat-file", "-e", f"{TRACE_SOURCE_SHA}^{{commit}}")
    if not isinstance(overlay.get("traces"), list):
        raise ValueError("source trace overlay must contain a traces array")

    by_id = {str(item["id"]): item for item in rows}
    traced_ids: set[str] = set()
    all_source_paths: set[str] = set()
    path_reference_count = 0
    for trace in overlay["traces"]:
        requirement_id = trace.get("id")
        if requirement_id in traced_ids or requirement_id not in by_id:
            raise ValueError(f"duplicate or unknown source trace ID: {requirement_id}")
        traced_ids.add(requirement_id)
        row_item = by_id[requirement_id]
        if row_item.get("kind") != "control" or not requirement_id.startswith("M1-"):
            raise ValueError(f"only approved M1 control rows may use this source trace overlay: {requirement_id}")

        source_paths: list[str] = []
        path_hashes: dict[str, str] = {}
        for field in ("ui", "api", "services", "data", "tests"):
            paths = trace.get(field)
            if not isinstance(paths, list) or not paths or any(not isinstance(path, str) for path in paths):
                raise ValueError(f"{requirement_id}: {field} must be a non-empty path list")
            if len(paths) != len(set(paths)):
                raise ValueError(f"{requirement_id}: duplicate paths in {field}")
            path_reference_count += len(paths)
            for path in paths:
                if path.startswith("/") or ".." in Path(path).parts:
                    raise ValueError(f"{requirement_id}: unsafe repository path {path}")
                try:
                    pinned_bytes = subprocess.run(
                        ["git", "show", f"{TRACE_SOURCE_SHA}:{path}"],
                        cwd=ROOT,
                        check=True,
                        capture_output=True,
                    ).stdout
                except subprocess.CalledProcessError as exc:
                    raise ValueError(f"{requirement_id}: {path} is absent from pinned implementation source {TRACE_SOURCE_SHA}") from exc
                source_paths.append(path)
                all_source_paths.add(path)
                path_hashes[path] = hashlib.sha256(pinned_bytes).hexdigest()
            row_item[field] = paths

        row_item["status"] = "SOURCE_TRACED"
        row_item["traceDisposition"] = "STATIC_PATHS_RECONCILED_ONLY"
        row_item["evidence"] = [
            {
                "kind": "PINNED_SOURCE_FILE_SHA256",
                "path": path,
                "sha256": path_hashes[path],
            }
            for path in dict.fromkeys(source_paths)
        ]

    deltas = {
        "path": str(TRACE_OVERLAY),
        "sha256": hashlib.sha256(overlay_bytes).hexdigest(),
        "sourceSha": TRACE_SOURCE_SHA,
        "tracedRequirementIds": sorted(traced_ids),
        "pathReferenceCount": path_reference_count,
        "uniqueSourceFileCount": len(all_source_paths),
        "limitations": overlay["scope"],
    }
    return deltas


def row(
    *,
    requirement_id: str,
    title: str,
    source_path: Path,
    source_line: int,
    source_section: str,
    source_text: str,
    kind: str,
    profile: str,
    related_requirements: list[str] | None = None,
) -> dict[str, object]:
    return {
        "id": requirement_id,
        "kind": kind,
        "sourcePath": str(source_path),
        "sourceSection": source_section,
        "sourceLine": source_line,
        "sourceText": source_text,
        "sourceTextSha256": hashlib.sha256(source_text.encode("utf-8")).hexdigest(),
        "authorityStatus": "APPROVED BASELINE · Revision 2.3",
        "profile": profile,
        "required": True,
        "relatedRequirements": related_requirements or [],
        "ui": [],
        "api": [],
        "services": [],
        "data": [],
        "tests": [],
        "status": "UNVERIFIED",
        "traceDisposition": "NOT_AUDITED_AT_PINNED_SOURCE",
        "evidence": [],
        "workUnits": [],
    }


def span_until(lines: list[str], start: int, stop: re.Pattern[str]) -> int:
    for index in range(start + 1, len(lines)):
        if stop.match(lines[index]):
            return index
    return len(lines)


def manifest_rows(spec_lines: list[str], m365_lines: list[str]) -> list[dict[str, object]]:
    rows: list[dict[str, object]] = []
    section_heading = re.compile(r"^#{1,3}\s+")

    for index, line in enumerate(spec_lines):
        match = CONTROL_HEADING.match(line)
        if not match:
            continue
        end = span_until(spec_lines, index, section_heading)
        text = "\n".join(spec_lines[index:end])
        req_id = match.group("id")
        profile = "conditional-on-separate-approval" if req_id == "M3-03" else "core"
        rows.append(
            row(
                requirement_id=req_id,
                title=match.group("title"),
                source_path=SPEC,
                source_line=index + 1,
                source_section=req_id,
                source_text=text,
                kind="control",
                profile=profile,
            )
        )

    procedure_indexes = [
        index for index, line in enumerate(spec_lines) if WF_PROCEDURE.match(line)
    ]
    for index, line in enumerate(spec_lines):
        match = WF_HEADING.match(line)
        if not match:
            continue
        first_procedure = next((item for item in procedure_indexes if item > index), None)
        if first_procedure is None:
            raise ValueError(f"workflow {match.group('id')} has no procedures")
        if any(WF_PROCEDURE.match(spec_lines[item]) for item in range(index + 1, first_procedure)):
            raise ValueError(f"unexpected procedure before the first item in {match.group('id')}")
        family_text = "\n".join(spec_lines[index:first_procedure]).rstrip()
        modules = sorted(set(re.findall(r"\bM[1-5]\b", match.group("detail"))))
        family_row = row(
            requirement_id=match.group("id"),
            title=match.group("title"),
            source_path=SPEC,
            source_line=index + 1,
            source_section=match.group("id"),
            source_text=family_text,
            kind="workflow-family",
            profile="core; procedure applicability is engagement-specific",
        )
        family_row["modules"] = modules
        rows.append(family_row)

    for position, start in enumerate(procedure_indexes):
        match = WF_PROCEDURE.match(spec_lines[start])
        assert match is not None
        end = span_until(
            spec_lines,
            start,
            re.compile(r"^\s*\d+\.\s+<a id=\"WF-\d{2}-\d{2}\"></a>|^#{1,3}\s+"),
        )
        family_id = match.group("id").rsplit("-", 1)[0]
        text = "\n".join(spec_lines[start:end]).rstrip()
        rows.append(
            row(
                requirement_id=match.group("id"),
                title=match.group("title"),
                source_path=SPEC,
                source_line=start + 1,
                source_section=family_id,
                source_text=text,
                kind="workflow-procedure",
                profile="core; applicability and due phase are source-defined",
            )
        )

    for index, line in enumerate(spec_lines):
        match = ACCEPTANCE_ROW.match(line)
        if not match:
            continue
        cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
        related = sorted(set(re.findall(r"\b(?:ARCH|CTRL|M[1-5]|SEC|OPS|UX)-\d{2}\b", cells[1])))
        rows.append(
            row(
                requirement_id=match.group("id"),
                title=cells[2] if len(cells) > 2 else match.group("id"),
                source_path=SPEC,
                source_line=index + 1,
                source_section=match.group("id"),
                source_text=line,
                kind="acceptance-scenario",
                profile="core; acceptance evidence remains independently required",
                related_requirements=related,
            )
        )

    for index, line in enumerate(m365_lines):
        match = M365_HEADING.match(line)
        if not match:
            continue
        end = span_until(m365_lines, index, re.compile(r"^##\s+"))
        text = "\n".join(m365_lines[index:end]).rstrip()
        rows.append(
            row(
                requirement_id=match.group("id"),
                title=match.group("title"),
                source_path=M365,
                source_line=index + 1,
                source_section=match.group("id"),
                source_text=text,
                kind="m365-story",
                profile="core; live capability effects require separate authorization",
            )
        )

    ids = [str(item["id"]) for item in rows]
    duplicates = sorted({item for item in ids if ids.count(item) > 1})
    if duplicates:
        raise ValueError(f"duplicate requirement IDs: {', '.join(duplicates)}")
    return sorted(rows, key=lambda item: str(item["id"]))


def build() -> dict[str, object]:
    rows = manifest_rows(read_lines(SPEC), read_lines(M365))
    decisions = json.loads((ROOT / DECISIONS).read_text(encoding="utf-8"))["decisions"]
    adr_sources = [
        Path(item["evidenceReference"])
        for item in decisions
        if str(item.get("decisionId", "")).startswith("ADR-")
    ]
    commit, tree = source_commit(adr_sources)
    trace_summary = apply_source_traces(rows)
    overlays = [
        {
            "id": item["decisionId"],
            "title": item["title"],
            "status": item["status"],
            "sourcePath": item["evidenceReference"],
            "scope": item.get("scope", ""),
        }
        for item in decisions
        if str(item.get("decisionId", "")).startswith("ADR-")
    ]
    open_decisions = [
        {
            "id": item["decisionId"],
            "title": item["title"],
            "status": item["status"],
            "ownerRole": item.get("ownerRole"),
            "sourcePath": str(DECISIONS),
        }
        for item in decisions
        if re.fullmatch(r"D\d{2}", str(item.get("decisionId", "")))
    ]
    counts: dict[str, int] = {}
    for item in rows:
        kind = str(item["kind"])
        counts[kind] = counts.get(kind, 0) + 1
    expected = {
        "control": 50,
        "workflow-family": 20,
        "workflow-procedure": 165,
        "acceptance-scenario": 54,
        "m365-story": 10,
    }
    if counts != expected:
        raise ValueError(f"Revision 2.3 ID census changed: expected {expected}, found {counts}")
    return {
        "schemaVersion": 1,
        "baseline": "Revision 2.3 · APPROVED BASELINE",
        "sourceSha": commit,
        "gitTree": tree,
        "authorityIndex": str(AUTHORITY_INDEX),
        "canonicalSources": [
            str(PRODUCT_BRIEF),
            str(ACCOUNTING_REQUIREMENTS),
            str(SPEC),
            str(DOMAIN_GLOSSARY),
            str(M365),
        ],
        "idScope": "Unique stable control, workflow-family, workflow-procedure, acceptance-scenario, and M365-story IDs defined in the detailed Revision 2.3 specification and its M365 companion. Repeated references in companion documents are not duplicate requirements. Unnumbered product-brief prose remains governed source text and is not split into invented IDs.",
        "generatedBy": "scripts/verification/build-r23-requirement-manifest.py",
        "statusLegend": {
            "UNVERIFIED": "Requirement is extracted from the pinned approved source; current UI/API/service/data/test trace and acceptance evidence have not been audited.",
            "SOURCE_TRACED": "Owning implementation paths were reconciled to a pinned source; behavior, current CI and professional/live acceptance are not established by this status.",
        },
        "counts": {"total": len(rows), **counts},
        "traceabilityStatus": (
            f"SOURCE_CENSUS_COMPLETE; {len(trace_summary['tracedRequirementIds'])} M1 CONTROL PATH SETS "
            "SOURCE_TRACED; behavior, acceptance, and work-unit ownership remain unverified"
        ),
        "sourceTraceOverlay": trace_summary,
        "approvedAdrOverlays": overlays,
        "unresolvedDecisions": open_decisions,
        "requirements": rows,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="fail if the generated artifact is stale")
    args = parser.parse_args()
    try:
        content = json.dumps(build(), ensure_ascii=False, indent=2) + "\n"
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as exc:
        print(f"manifest generation failed: {exc}", file=sys.stderr)
        return 1
    destination = ROOT / OUTPUT
    if args.check:
        if not destination.exists() or destination.read_text(encoding="utf-8") != content:
            print(f"{OUTPUT} is stale; regenerate it without --check", file=sys.stderr)
            return 1
        print(f"{OUTPUT}: current")
        return 0
    destination.write_text(content, encoding="utf-8")
    print(f"{OUTPUT}: wrote {json.loads(content)['counts']['total']} source requirements")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
