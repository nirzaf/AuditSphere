# AuditSphere documentation index

**Status: CURRENT · Navigation only · Reconciled 2026-12-10**

This index helps developers find the current source of authority. It does not create requirements, approve proposals, or certify release readiness.

## Authority and status

Follow [`AGENTS.md`](../AGENTS.md). Functional requirements follow the hierarchy in the [requirements index](requirements/auditsphere-requirements-index-current.md): explicit owner decisions, applicable approved ADRs, the Revision 2.3 approved baseline, aligned technical architecture/contracts, then execution evidence. Non-R2.3 `PROPOSED`, `HISTORICAL_SOURCE`, and `SUPERSEDED` documents do not authorize implementation. Execution ledgers and CI records describe observed work; they do not supply professional, tenant, provider, or production approval.

When documents differ, use this order:

1. Explicitly approved product-owner decisions, except qualified professional decisions remain with their qualified owners.
2. Current approved ADRs, within their explicit scope.
3. Revision 2.3 functional requirements.
4. Current technical architecture and implementation contracts aligned with Revision 2.3.
5. Execution records, task boards and verification evidence.

## Category entry points

| Category | Consolidated entry point | Detailed sources retained where they carry distinct authority or procedures |
|---|---|---|
| Architecture and decisions | [Architecture guide](architecture/auditsphere-architecture-index-agent-context-current.md) · [ADR register](architecture/adr/auditsphere-architecture-index-adr-register-current.md) | [Current architecture](architecture/auditsphere-architecture-current-architecture.md), [code map](architecture/auditsphere-architecture-code-map.md), [document naming policy](architecture/auditsphere-architecture-document-naming-policy.md), data model, HTTP/OpenAPI, permissions, and individual ADRs |
| Requirements | [Requirements index](requirements/auditsphere-requirements-index-current.md) | Revision 2.3 is the approved functional baseline; the index separates it from preserved v2.2 provenance and unresolved decisions. |
| Design | [Design index](design/auditsphere-design-index-current.md) | Current visual foundation and progress tracker; proposed UX work remains proposed |
| Operations | [Operations index](operations/auditsphere-operations-index-current.md) | Restore, PostgreSQL major-version upgrade, M365, production deployment, telemetry, reminders, evidence, and capacity procedures |
| Release checklist | [Release runbook](release-runbook.md) | Source and evidence checks, beta failure triage, and rollback boundaries |
| Testing | [Testing strategy and Definition of Done](testing/auditsphere-testing-strategy-definition-of-done-current.md) | The [capability packet catalog](testing/agent-check-capabilities.json) is machine input for `scripts/agent/agent-check.py`; `AGENTS.md` controls local versus CI test scope. |
| Execution | [Current-slice handoff](execution/auditsphere-execution-current-slice.md) · [machine-readable status](execution/status.json) · [generated task board](execution/auditsphere-execution-index-task-board-current.md) | The board generator renders available task cards as `PARTIAL_SOURCE` when its code-audit JSON or STE story inputs are missing; code verdicts remain `NOT_AUDITED` and missing findings are never inferred. Regenerate it with `scripts/docs/build-task-board.py`; do not hand-edit it. Use the handoff/status for observed CI and source state. The [Revision 2.3 adoption record](execution/auditsphere-requirements-baseline-adoption-20261210.md) records authority and reconciliation limits. The older [PMS decision evidence snapshot](execution/auditsphere-pms-open-decisions-and-acceptance-20261121-historical.md) is historical; current decisions are in `spec/completion-policy-decisions.json`. The ignored `.local/autonomous/` continuation ledger remains the active detailed task state. |
| Task breakdown and source provenance | [Consolidated task library](auditsphere-task-library-index.md) | One human entry point; immutable task-card and Word-source snapshots remain only because the progress API and source-manifest check consume them. The September snapshot is stale and is not current completion evidence. |
| Evidence | [Evidence index](evidence/auditsphere-evidence-index-current.md) | Approved evidence-methodology records remain separate, unchanged approval artifacts |

## Where to look for work and evidence

- The team’s AuditSphere project in Plane holds the team's actionable assignments and workflow states. It does not replace approved requirements, release evidence, or the generated source-trace board.
- [Execution status](execution/status.json) is the repository record of observed verification and blockers. The [dated execution history snapshot](execution/archive/auditsphere-execution-current-slice-history-20261127.md) records historical observations, not current status. The [2026-11-28 forensic audit](execution/auditsphere-forensic-audit-report.md) is source-bound historical evidence and does not describe current implementation or requirements authority.
- Keep source packs, approved records and machine-consumed manifests at their expected paths. Archive closed snapshots only after checking their consumers and fixing live links.

## Stable technical references

- [Approved product brief, revision 2.3](requirements/auditsphere-requirements-specification-product-brief-current.md)
- [Approved accounting-module requirements, revision 2.3](requirements/auditsphere-accounting-module-requirements-current.md)
- [Approved complete practice-management requirements, revision 2.3](requirements/auditsphere-requirements-specification-complete-practice-management-current.md)
- [Approved domain glossary, revision 2.3](requirements/auditsphere-requirements-catalog-domain-glossary-current.md)
- [Canonical professional and operational decision register](spec/completion-policy-decisions.json)
- [HTTP and OpenAPI boundary](architecture/auditsphere-architecture-http-boundary-and-contract-current.md) · [`contracts/auditsphere-openapi.json`](../contracts/auditsphere-openapi.json)
- [Angular development guide](../src/AuditSphereOps.Ui/auditsphere-angular-development.md)
- [Restore drill](operations/auditsphere-operations-runbook-restore-drill.md)
- [PostgreSQL major-version upgrade](operations/auditsphere-operations-runbook-postgresql-major-upgrade.md)
- [Autonomous continuation rules](architecture/auditsphere-autonomous-completion-remediation-spec.md)

## Consolidation policy

Category entry points are the maintained summaries. Keep a separate detailed file when it is an approved decision, a normative requirement, a proposed source, or an operator procedure with its own scope. Do not copy volatile test counts, run IDs, or changing task status into these summaries; record those in `docs/execution/status.json`. Historical material is referenced at its source commit so consolidation does not rewrite or silently discard its provenance.

One-off review reports and superseded audit findings are not kept at the repository root. Their recoverable copies remain in Git history and removals are recorded in the [current-slice handoff](execution/auditsphere-execution-current-slice.md). The CI optimization review is consolidated in the testing strategy, with its exact historical evidence recoverable from its source commit. Current observations belong in `docs/execution/status.json`.
