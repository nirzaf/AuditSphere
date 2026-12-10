# AuditSphere requirements index

**Status: CURRENT · Revision 2.3 approved baseline navigation**

The product owner adopted Revision 2.3 as AuditSphere's functional requirements baseline on 2026-12-10. Adoption establishes requirements authority; it does not prove implementation, professional acceptance, or approval of decisions explicitly left open below.

| Source | Declared role | Use |
|---|---|---|
| [Product brief](auditsphere-requirements-specification-product-brief-current.md) | **APPROVED BASELINE · Revision 2.3** | Product context, scope, outcomes, priorities and non-goals |
| [Accounting-module requirements](auditsphere-accounting-module-requirements-current.md) | **APPROVED BASELINE · Revision 2.3** | Functional and accounting requirements across existing modules, subject to higher-priority owner decisions and ADRs |
| [Complete practice-management requirements](auditsphere-requirements-specification-complete-practice-management-current.md) | **APPROVED BASELINE · Revision 2.3** | Canonical detailed functional requirements, controls and acceptance criteria |
| [Requirements catalogue and domain glossary](auditsphere-requirements-catalog-domain-glossary-current.md) | **APPROVED BASELINE · Revision 2.3** | Shared terms, control ownership and traceability |
| [Microsoft 365 onboarding stories](auditsphere-m365-onboarding-user-stories.md) | **APPROVED BASELINE · Revision 2.3** | Baseline identity, SharePoint, access and recovery stories; live tenant actions still require separate authorization and acceptance |

## Preserved historical source material

| Source | Classification | Use |
|---|---|---|
| [STE audit-management specification v2.2](auditsphere-requirements-source-ste-audit-management-specification-v22.md) | **HISTORICAL_SOURCE · non-authoritative for current requirements** | Preserved for provenance and approved-decision traceability. ADR-0017 remains an approved decision within its explicit scope; the v2.2 source itself is not an active baseline. |
| [Original combined HTML requirements/architecture atlas](../../architecture_and_requirements.html) | **HISTORICAL_SOURCE · non-authoritative source atlas** | Retained because `scratchpad/build_openui.py` consumes it and the complete specification records its source hash. Its former “proposed Revision 2.3” wording is historical; the five Markdown documents above are the adopted requirements. |

## Requirements precedence

1. Explicitly approved product-owner decisions, except qualified professional accounting, auditing, legal and operational decisions remain subject to their qualified owners.
2. Current approved ADRs, within their explicit scope.
3. The five canonical Revision 2.3 documents listed above.
4. Current technical architecture and implementation contracts aligned with Revision 2.3.
5. Execution records, task boards and verification evidence; these report implementation state and do not alter requirements authority.

## Decision boundary

The [ADR register](../architecture/adr/auditsphere-architecture-index-adr-register-current.md) records approved decisions within their explicit scope. The [canonical decision register](../spec/completion-policy-decisions.json) retains unresolved professional and operational decisions, including D01–D10. Baseline adoption does not approve those decisions, partner/client assent, live provider behavior, or external acceptance. Do not infer them from implementation behavior or a passing test.
