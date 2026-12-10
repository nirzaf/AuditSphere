# AuditSphere Revision 2.3 requirements baseline adoption

**Status: PARTIAL_SOURCE · Adoption authorized 2026-12-10**

## Authority adopted

The product owner adopted Revision 2.3 as the functional requirements baseline. This establishes requirements authority; it does not establish implementation, professional acceptance, live tenant/provider acceptance, or production readiness.

The canonical sources are:

- [Product brief](../requirements/auditsphere-requirements-specification-product-brief-current.md)
- [Accounting-module requirements](../requirements/auditsphere-accounting-module-requirements-current.md)
- [Complete practice-management requirements](../requirements/auditsphere-requirements-specification-complete-practice-management-current.md)
- [Requirements catalogue and domain glossary](../requirements/auditsphere-requirements-catalog-domain-glossary-current.md)
- [Microsoft 365 onboarding stories](../requirements/auditsphere-m365-onboarding-user-stories.md)

Precedence is: explicitly approved product-owner decisions (with qualified professional decisions reserved to qualified owners); current approved ADRs within their scope; Revision 2.3; aligned technical architecture and contracts; then execution records and verification evidence. An ADR controls only within its explicit scope. Existing implementation does not override the approved baseline.

## Documentation dispositions

| Disposition | Evidence and treatment |
|---|---|
| **KEEP** | Current approved ADRs, the current architecture and implementation contracts, testing policy, operational procedures, and historical/proposal sources that remain non-authoritative and have a current owner or dependency. Their presence does not make a proposal an approved requirement. |
| **UPDATE** | The five canonical Revision 2.3 documents, root agent guidance, README, documentation and requirements indexes, current architecture/testing authority notes, task-library navigation, traceability manifest, canonical decision register, generated task-board guidance, and current execution record now state the adopted authority and preserve implementation/professional boundaries. |
| **CONSOLIDATE** | The detailed D01–D10 and Q01/Q02/Q05/Q06 decision records now point to [`completion-policy-decisions.json`](../spec/completion-policy-decisions.json), which also crosswalks the dated Q01–Q08 evidence snapshot. Current decision status is maintained in that register, not copied into a second active requirements source. |
| **DELETE** | No source content was deleted in this pass. The obsolete `...-complete-practice-management-proposed.md` name was replaced by the approved `...-complete-practice-management-current.md` path. The November 21 PMS decision brief was renamed to an explicitly dated historical filename. No additional file was removed where a source, task-status, API, manifest, or approval dependency had not been ruled out. |
| **PRESERVE AS HISTORICAL** | The supplied v2.2 source is marked non-authoritative and remains because pinned source/traceability material and approved ADR-0017 depend on its provenance. Approved/superseded ADR records, dated execution receipts, source manifests, and the historical task-card corpus remain intact. T010's Blazor target is superseded by ADR-0002; its underlying Angular behavior is not presumed complete. |

The pre-adoption documentation audit completed on 2026-11-28 covered an earlier Markdown inventory and recorded Revision 2.3 as proposed at that time. It is not current adoption evidence. This pass used a tracked-file inventory, scoped authority/status and filename scans, path-reference searches, and targeted reads of the canonical sources and active indexes. It did not perform a line-by-line semantic review of every tracked Markdown, HTML, and JSON file; therefore the repository-wide document classification is not complete. No document was retained solely because of age, and no content was removed solely because it predates Revision 2.3.

## Decisions and implementation reconciliation

Unresolved professional and operational choices remain pending in the [canonical decision register](../spec/completion-policy-decisions.json). At this checkpoint it contains 29 `PENDING` decisions, including D01–D10 and the effective-dated accounting, client-offboarding, records, M365, signing, accessibility, and operational evidence items. Baseline adoption did not change these to approved.

The generated [task board](auditsphere-execution-index-task-board-current.md) contains 75 historical task cards: 2 `COMPLETED`, 5 `BLOCKED`, and 68 `NOT_STARTED` in their source-card status. All 75 code verdicts remain `NOT_AUDITED` because `auditsphere-execution-report-task-codebase-audit-current.json` is absent. Those source statuses are not Revision 2.3 implementation verdicts. The board generator was updated to link the approved baseline and retain the missing-audit warning; no completion status or implementation gap was fabricated. A per-requirement, source-backed implementation audit and reconciliation of every task/story/finding remain open.

Accordingly, this record does not enumerate verified module implementation gaps. Their current state is **not audited** until the missing code-audit source is produced from current code, contracts, models, UI behavior, and focused verification. Existing conflicting application behavior, if found in that audit, must be recorded as an implementation gap rather than allowed to override Revision 2.3.

## Verification and release boundary

Local documentation validators, generated-board freshness, task-status helper tests, JSON/link integrity, and `git diff --check` are recorded in the delivery report for this source. Documentation adoption does not authorize a retained-data production deployment, database reset, live tenant action, or professional decision. No application runtime behavior changed in this documentation slice.
