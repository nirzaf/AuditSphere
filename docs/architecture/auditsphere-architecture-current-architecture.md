# AuditSphereOps — Current Architecture Authority

**Status: CURRENT.** This document governs technical architecture; [`AGENTS.md`](../../AGENTS.md)
governs engineering and safety rules. Functional behavior follows explicit approved
product-owner decisions, applicable approved ADRs, and the Revision 2.3 approved
requirements baseline in the [requirements index](../requirements/auditsphere-requirements-index-current.md).
Where an ADR conflicts with Revision 2.3, the ADR controls only within its explicit
scope and the requirements are interpreted accordingly. Historical task/source
material remains provenance, not current requirements authority. Verified project
state (test counts, verified SHA, migration count, external blockers) is recorded
in [`docs/execution/status.json`](../execution/status.json).

## Document authority vocabulary

Every architecture-sensitive document carries one status:

| Status | Meaning |
| --- | --- |
| `CURRENT` | The implemented architecture and its binding rules. Authoritative. |
| `APPROVED` | A human decision that binds future work (for example an accepted methodology). |
| `PROPOSED` | Not implemented; requires a reviewed change before being cited as available. |
| `HISTORICAL_SOURCE` | Preserved original requirements or blueprint text. Not implementation authority. |
| `SUPERSEDED` | Replaced by a later decision; kept for lineage only. |

For technical architecture, this document and applicable approved ADRs control over
historical implementation proposals. For functional behavior, Revision 2.3 controls
below explicit owner decisions and approved ADRs. Preserved source text is provenance;
it does not override that hierarchy.

## The architecture

The API, worker, migration bundle, test projects and backend tools target .NET 11. The repository pins SDK 11.0.101 and runtime 11.0.1; the target framework selects C# 15. EF Core and its CLI are 11.0.1, and the Npgsql EF provider and driver are 11.0.0. ASP.NET Core, pinned Microsoft.Extensions packages, and cryptography packages use 11.0.1; IdentityModel OpenID Connect is 8.25.0, Microsoft.Identity.Web is 4.19.0, and Serilog.AspNetCore is 11.0.1. Central pins and locked dependency graphs are in `Directory.Packages.props` and project `packages.lock.json` files.

```text
           Angular UI
               │
               ▼
        ASP.NET Core API
               │
               ├──────────── Worker
               ▼               │
          Application ◀────────┘
     capability services / queries / pure calculators
               │
       Domain + Infrastructure
                      │
                 PostgreSQL
```

```mermaid
flowchart TB
    subgraph ACTORS["Users and external actors"]
        STAFF["Firm staff: scoped roles and separate engagement staffing"]
        CLIENT["Client liaison, CFO, management"]
        OPERATOR["Tenant / deployment operator"]
    end

    subgraph UI["AuditSphereOps.Ui — Angular 22 + Material/CDK"]
        STAFF_UI["Staff portal: practice, audit, accounting, consolidation"]
        CLIENT_UI["Client portal: PBC, finance documents, responses"]
        ADMIN_UI["Admin: users, tenant, permissions, operations"]
        UX["Seven-phase engagement tracker and task queues — Revision 2.3"]
    end

    subgraph API["AuditSphereOps.Api — ASP.NET Core 11"]
        HTTP["Same-origin /api/ui + /api/setup; SPA /ui"]
        SESSION["OIDC sign-in, secure cookie, anti-CSRF, session freshness"]
        CONTRACTS["OpenAPI 3.1, exact decimal-string contracts, bounded uploads"]
    end

    subgraph APP["AuditSphereOps.Application — static capability commands/queries"]
        ACCESS["Trusted actor + scoped RoleGrant and business authorization"]
        CRM["Commercial CRM, proposals, quotations, dual-key acceptance"]
        ACTIVATE["Fee agreement, advance gate, engagement activation"]
        PLAN["Staffing, budgets, materiality, risk, workflow templates"]
        FIELD["Audit programme, workpapers, sampling, confirmation, review"]
        PBC["PBC requests, client reviews, evidence and secure documents"]
        COMPLETE["SRM, Partner opinion, signing, bundles, release, archive"]
        FIRM["Practice time, billing, collections, firm ledger and reporting"]
        ACCOUNT["Client source intake, native books, journals, statements"]
        GROUP["Group consolidation, intercompany, FX, eliminations"]
        ADMIN["Microsoft tenant administration, directory, selected sites"]
        DURABLE["Durable intent, idempotency, receipts and recovery"]
    end

    subgraph LOWER["Domain + Infrastructure (separate projects)"]
        DOMAIN["Domain rules and pure deterministic calculators"]
        EF["EF Core 11 / Npgsql — one capability-split AuditSphereDbContext"]
        ADAPTERS["Providers, rendering, signing credential source"]
    end

    subgraph WORK["AuditSphereOps.Worker — isolated executable groups"]
        LOCAL["general / processing / records: local durable work"]
        MAIL["mail: separately enabled outbound delivery"]
        DOC["pbc: Sites.Selected, exact-site evidence transport"]
        SITES["client-sites: privileged site provisioner, isolated"]
    end

    subgraph DATA["Authoritative application data / document evidence"]
        PG[("PostgreSQL 19.0 project target: firm, client, group, audit, receipts, history")]
        RELEASE["Authoritative issued bytes and manifest, SHA-256 lineage"]
        FREEZE["Local file freeze and immutable archive evidence"]
    end

    subgraph EXTERNAL["Externally controlled services (consent and evidence required)"]
        ENTRA["Microsoft Entra ID / OIDC"]
        GRAPH["Microsoft Graph: capability-specific app identities"]
        SP["SharePoint: client sites, workpapers, secondary archive copy"]
        MAIL_PROVIDER["Configured provider: Graph Mail / SMTP / Resend"]
    end

    STAFF --> STAFF_UI
    CLIENT --> CLIENT_UI
    OPERATOR --> ADMIN_UI
    STAFF_UI --> HTTP
    CLIENT_UI --> HTTP
    ADMIN_UI --> HTTP
    UX --> STAFF_UI
    HTTP --> SESSION --> ACCESS
    HTTP --> CONTRACTS
    SESSION <-->|"server-side sign-in"| ENTRA
    ACCESS --> CRM --> ACTIVATE --> PLAN --> FIELD --> COMPLETE
    PLAN --> PBC
    FIELD --> PBC
    FIELD -.->|"approved source / FSLI"| ACCOUNT
    ACCOUNT -.->|"read-only component inputs"| GROUP
    FIELD -.->|"approved time"| FIRM
    COMPLETE -.->|"fee/release evidence"| FIRM
    ACCESS --> ACCOUNT
    ACCESS --> GROUP
    ACCESS --> ADMIN
    ACCESS --> FIRM
    ACCESS --> DURABLE
    CRM --> DOMAIN
    ACCOUNT --> DOMAIN
    GROUP --> DOMAIN
    COMPLETE --> DOMAIN
    ACCESS --> EF
    DURABLE --> EF
    EF --> PG
    COMPLETE --> RELEASE
    RELEASE --> FREEZE
    LOCAL --> DURABLE
    MAIL --> DURABLE
    DOC --> DURABLE
    SITES --> DURABLE
    LOCAL --> EF
    MAIL --> MAIL_PROVIDER
    DOC --> GRAPH
    DOC --> SP
    SITES --> SP
    SITES --> GRAPH
    ADMIN --> GRAPH
    PBC -.->|"verified provider receipts"| DOC
    RELEASE -.->|"secondary copy; verify bytes and grants"| DOC
    ADAPTERS --> GRAPH
    ADAPTERS --> SP
    ADAPTERS --> RELEASE
```

- **One modular monolith**, with `Domain`, `Application`, `Infrastructure`, `Api`
  and `Worker`. `AuditSphereOps.Api` is the HTTP host and serves
  `AuditSphereOps.Ui` (Angular) as the canonical presentation. The owner authorized
  physical retirement of the Blazor rollback host on 2026-10-17; its removal was
  merged to `master` as `e7ebe27c`. No Blazor project or `.razor` files remain in
  the current tree. This physical removal does not establish source-action parity
  or operational rollback acceptance. No microservices, no message broker, no
  second ERP. [ADR-0002](adr/auditsphere-architecture-adr-0002-angular-canonical-ui-blazor-rollback-approved.md)
  records the canonical Angular decision, retirement authorization and the unverified
  parity/rollback conditions.
- **Microsoft tenant administration** follows the
  [capability permission decision](auditsphere-m365-tenant-administration-permissions.md):
  each Microsoft capability (directory read, optional user creation, guest
  invitation, managed-group membership, outbound mail) has its own app identity
  with exactly one Graph role, is disabled by default and is usable only after a
  nonce-bound consent flow and a recorded `VERIFIED` capability check. Microsoft
  mutations use the `m365_external_operations` lifecycle (idempotency key,
  UNKNOWN reconciliation, separate local binding transaction) and append-only
  `m365_administration_events`. Document effects retain exact-site
  `Sites.Selected` access; PBC documents are written only into a provisioned, capability-verified
  engagement repository by the isolated Acceptance `pbc` worker group (LIVE / LIVE_PROVIDER
  operations), with exact-version SHA-256 read-back receipts. AuditSphere roles never assign Entra administrator roles,
  and Microsoft group membership never grants AuditSphere access. Outbound Graph mail additionally
  requires enrolled, detached-signed mail authorization evidence that the runtime gate re-verifies
  against deployment-owned expected values before token use and before dispatch; enrolled evidence
  is not proof of send or delivery.
- **Worker composition is a pure, fail-closed decision** (`WorkerCapabilityProfile`, WU-007).
  Development and Test compose freely with simulation. Acceptance and Production compose the core
  `general`/`processing`/`records` groups without external effects; the live `mail`, `pbc`,
  `client-sites` and `release-checkpoint` groups each run in their own process, and
  `release-checkpoint` additionally requires `FeatureActivation:LiveAuditRelease`. In Production a live group starts only
  when it is listed in `Worker:ApprovedLiveGroups` and simulation adapters are off. Provider
  credential and resource checks stay with each provider; composition is not live acceptance.
- **Commands and queries are static capability services** returning `CommandResult` /
  `CommandResult<T>`. There is no MediatR/Wolverine handler layer; neither package is pinned.
  This is a recorded variation from R2R-ADR-02 (see
  the archived baseline reference linked from the [consolidated task library](../task_breakdown/auditsphere-r2r-index-task-breakdown.md)).
- **One `AuditSphereDbContext`**, physically split into capability partial files
  (`AuditSphereDbContext.<Module>.cs`), with `OnModelCreating` calling `Configure<Module>(b)`
  methods. No DbContext-per-module.
- **Administrator oversight is a registered read capability**, not a command override. Current firm-wide Staff Administrator authority and session freshness are rechecked before a registered metadata response is disclosed. A separate audit context must first retain its immutable disclosure-authorization event; an audit failure withholds the data. Read-only history uses the same current administrative boundary. Commands, exports and raw files retain their original authorizers; retention/reviewer acceptance remains separate. See the [roles reference](auditsphere-architecture-user-roles-and-privileges-current.md).
- **Conditional operational task applicability is retained evidence**, separate from task status and professional procedure decisions. A source-pinned proposal and independent current decision can affect the progress denominator only while the accepted source, task/template/profile/period basis and separately required professional not-applicable decisions remain current and no hold blocks the work. Stale, returned or revoked evidence restores required work; a task-completed dependency still requires actual completion. Existing scoped management authority governs proposal, review and removal; no second operational lifecycle or professional waiver is introduced.
- **Pure calculators** (`LineTranslationCalculator`, `ConsolidationCalculator`,
  `CurrencyTranslationCalculator`, `TrialBalanceCalculator`, advanced-consolidation
  calculators) contain no EF Core, network, clock or random-ID dependencies.
- **Durable work** (for example GL completeness, package build/render, PBC transfer and mail,
  file freeze, workflow reminders and archive copies) runs through the local durable operation
  infrastructure with revision fencing and idempotent retries. Operator retry, cancel,
  quarantine-lift and recovery-restart actions are themselves reviewed commands with immutable
  receipts; queue state is never substituted for a receipt.
- **Reviewed commands recover, they do not blindly retry.** Browser-initiated mutations that can
  lose their response persist an actor-owned receipt keyed by a client-supplied request identity
  and canonical request hash. Many capabilities expose `state`/`preview`/`actions`/`receipts`
  routes (procedures, audit planning, findings, review points, workpapers, operator commands);
  others use comparable preview/receipt routes or request-identity receipts (for example
  assessments, resource planning, staffing, budgets and billing). The
  [HTTP boundary](auditsphere-architecture-http-boundary-and-contract-current.md) lists the
  shared transport shape; Application gates remain authoritative.
- **Audit programme execution** is one reusable procedure workspace over the adopted
  programme: exact command receipts (`audit_procedure_command_receipts`), a
  server-resolved evidence snapshot inside the immutable result, and one shared
  current-evidence evaluator for programme, area, fieldwork and completion views. Direct
  result/review writes fail closed. Links to planning, confirmations, ledger, statements,
  journals, differences and completion are navigation only; opening a tool never completes
  a procedure.
- **Legacy UI component library: MudBlazor 9.10.0, retired with the Web project.**
  The owner-authorized removal was merged to `master` as `e7ebe27c`; the host is
  absent from the current tree. It is excluded from API composition and the
  API-only test project graph. The removal does not establish parity or rollback
  acceptance; the historical parity and operational gaps remain unverified.
  Intentional native HTML exceptions (browser-draft boundaries, raw-value and file-input
  contracts, `<tfoot>`/`colspan` tables) are recorded in
  the retired MudBlazor conventions document (Git history only; current guidance is `docs/architecture/auditsphere-angular-conventions-current.md`).

## Runtime and execution flows

The diagrams below are explanatory. The .NET projects, the API host, the Angular build and the
PostgreSQL schema remain the executable truth.

### Runtime containers and boundaries

```mermaid
flowchart LR
  B["Browser<br/>Angular /ui/app · /ui/portal"] -->|same-origin| A["ASP.NET Core API<br/>minimal APIs + SPA fallback"]
  A -->|static Angular build| B
  A --> DB["PostgreSQL 19.0 project target<br/>EF Core 11, append-only triggers"]
  W["Worker<br/>durable outbox"] --> DB
  A -->|enqueue durable operation| DB
  W -->|claim FOR UPDATE SKIP LOCKED| DB
  A -.->|fail-closed live boundary| X["Microsoft Graph / SharePoint<br/>BLOCKED_EXTERNAL until configured"]
  W -.-> X
```

### Durable outbox lifecycle

```mermaid
sequenceDiagram
  participant C as Command
  participant DB as PostgreSQL
  participant W as Worker
  C->>DB: insert operation + payload in the same transaction
  W->>DB: claim eligible operation FOR UPDATE SKIP LOCKED
  DB-->>W: operation, attempt token and lease
  W->>W: execute provider or local effect
  alt known success
    W->>DB: retain exact receipt and complete
  else unknown outcome
    W->>DB: record unknown outcome and reconcile
    Note over W,DB: No blind retry, expired leases are reclaimed
  end
```

### Trial-balance and general-ledger intake

```mermaid
flowchart TD
  U["Excel/CSV upload"] --> V["Validate headers, currency and control totals"]
  V --> S["Seal exact source revision<br/>SHA-256 and totals"]
  S --> M["Map lines to FSLI<br/>approved mapping version"]
  M --> J["Adjustment journals<br/>balanced and independently approved"]
  S --> G["GL completeness<br/>source-bound totals"]
  G --> R["Financial statements<br/>current approved context"]
  J --> R
```

### Consolidation perimeter

```mermaid
flowchart LR
  F["Firm books<br/>Practice/FirmLedger"] ---|never posts into| C["Client component books<br/>Accounting/"]
  C -->|read-only perimeter| P["Consolidation<br/>scope, rates and eliminations"]
  P --> G["Group statements"]
  P -.->|no write-back| C
```

## Angular presentation migration

The owner-requested [Angular migration](auditsphere-angular-migration-current.md) uses `AuditSphereOps.Api` as the ASP.NET Core HTTP backend and `AuditSphereOps.Ui` as the Angular frontend; [ADR-0002](adr/auditsphere-architecture-adr-0002-angular-canonical-ui-blazor-rollback-approved.md) is the decision record. API owns the authorized contracts, authentication/consent and protected file transports. On 2026-10-17 the owner authorized physical retirement of the Blazor rollback/reference host despite the readiness gate; the removal was merged to `master` as `e7ebe27c`, so no Web project or `.razor` source remains in the current tree. The removed source remains available at commit `c3905e07` as historical evidence only. Operators use the API host with Angular. Domain, Application, Infrastructure, Worker, database and Microsoft permission boundaries remain separate. Source-action parity, operational rollback, production canary, assistive-technology, locale, and live Microsoft acceptance remain unverified or open; physical retirement does not resolve those gates.

Native journal management evidence composes the existing local treatment command in Application.
Client and staff routes derive signed-in versus offline evidence from current identity, preserve
exact draft revision and scoped epoch/period/source guards, and commit immutable evidence with
idempotent receipts. Client disposition grants no technical posting or external-book authority.
The migration detail and code map describe separate reflection/application gates.

## Physical organization rules

1. **Large classes are split into capability-focused partial files** without changing public
   APIs: `ConsolidationService.<Capability>.cs`, `ClientAccountingService.<Capability>.cs`,
   `AccountingAnalysisService.<Capability>.cs`, `AuditFieldworkService.<Capability>.cs`,
   `FinancialStatementService.<Capability>.cs`, `AuditSphereDbContext.<Module>.cs`, and
   `ClientAccountingTests.<Capability>.cs`. Keep new operations in the matching capability file.
2. **File names are business-semantic.** Do not introduce generic names (`Class1.cs`,
   `UnitTest1.cs`, `R2RPass*Tests.cs`); a file name should tell an agent where to look.
3. **One fact, one authority.** Volatile project state (test counts, verified SHA, migration
   count, external blockers, verification dates) lives in `docs/execution/status.json` only.
   Do not copy exact volatile numbers into README or narrative docs.
4. **API and Angular own the presentation boundary.** `AuditSphereOps.Api` composes the
   authenticated HTTP contracts, session/consent boundaries and protected file transports;
   `AuditSphereOps.Ui` owns the Angular routes and presentation and calls the same-origin API.
   Keep authorization and business mutations in Application services, never in browser-only
   state. Do not add a server-side Razor presentation host; ADR-0002 records the canonical
   Angular decision and the later physical retirement of the Blazor host.
5. **Authorization is scope-checked and records are append-only.** Every command, query and
   queue enforces explicit `RoleGrant` scope; sealed datasets, approved mappings, applied
   journals, issued packages and review decisions change only through new revisions. History
   must never gain an update path.

## What this architecture explicitly is not

Not introduced, and not to be introduced: MediatR, Wolverine, MassTransit, Kafka/RabbitMQ,
microservices, a repository pattern wrapping every EF operation, AutoMapper, generic
UnitOfWork abstractions, event sourcing, or a `Features/` vertical-slice rewrite. None of
these solve the navigability problem the physical splits solve.

## Where to look first

Use [`auditsphere-architecture-code-map.md`](auditsphere-architecture-code-map.md) to find the
Domain/Application/Infrastructure/API/Angular/tests files for a business capability before
searching the whole repository. The removed Web/Razor paths in that map are historical references
only, not current owners or evidence of Angular parity.

## Dedicated client SharePoint sites

The owner-approved [client-site decision](auditsphere-client-sharepoint-sites-current.md) adds an isolated Acceptance `client-sites` worker for supported SharePoint site creation, exact document-worker grants and reconciliation of assigned staff into a site group with Full Control. Its privileged certificate was never mounted in the retired Web host and is not mounted in the `pbc` worker. A persisted new-client rollout boundary preserves existing repositories and blocks shared-site fallback for newer clients. Local RoleGrant scopes remain unchanged. Staff have site-wide sharing/deletion authority; external immutable archive protection remains a separately verified requirement.

### STE commercial and completion evidence

CRM discovery now precedes professional evaluation and commercial work. Discovery selects a supported service route, captures and confirms an editable entity scope and reporting period, and resolves the canonical prospective client without pricing or marking the client commercially converted. Within their authorized engagement scope, a RelationshipManager can read the projected discovery and acceptance stage; Partner decision and detailed review permissions remain separately enforced. The existing CE/RV acceptance or continuance workflow evaluates that exact opportunity scope, including required evidence, specialist clearances and independent Partner decision. A retained accepted decision can seed a new continuance only after the current client-input generation changes; the new generation remains commercially blocked until its exact opportunity receives a fresh decision. Only a current unconditional Partner decision for the same canonical client, opportunity, service route, confirmed entity scope and reporting period permits proposal or quotation preparation, review or dispatch. Conditional, deferred, declined or stale decisions leave commercial actions blocked. Commercial acceptance, engagement-letter requirements, the existing dual-key activation controls and the required advance remain downstream prerequisites; professional evaluation is not replaced by a checkbox.

Engagement-letter generation is separate from quotation generation and requires recorded client commercial acceptance plus current unconditional Partner risk approval for the same service. The letter records the exact acceptance, quotation, signature and firm-seal identities. New signed management representations bind their PDF bytes to the exact acknowledged generated letter and require human Partner verification. Five-part bundles reference the current signed report, actual reviewed financial-package release and PDF artifact, management letter, verified signed representation and posted final balance invoice. Scoped downloads reuse local session and RoleGrant authorization; application roles never confer Microsoft authority.

The optional general-worker automatic fee policy creates drafts under captured FinanceManager/Administrator authority only. It is disabled by default; finance review, posting and mail dispatch remain separate. Newly converted-client portal access is withheld until commercial keys, activation and advance payment are current. Existing clients without commercial conversion records retain their original onboarding contract. Client write transactions use the final-release client guard. Signature/seal PNGs are visual credentials, not certificate-backed digital signatures; SharePoint archive retention still requires independently verified external controls.

### Authorized client bookkeeping extension

AuditSphere remains an import-first preparation, audit, and consolidation workspace. For a specifically authorized client accounting service, it may also support native client-owned double-entry bookkeeping, client sales and purchase invoices and credit notes, GL/TB, and financial statements. VAT/tax and ancillary modules are optional, independently gated capabilities; they do not block the core bookkeeping path. This extension does not authorize inventory, procurement operations, payroll execution, payment initiation, external tax filing, or changes to the firm's ledger or group-consolidation boundaries.

Client operational books must remain separate from `Practice` firm billing and from audit/reporting adjustments. Existing clients retain external-source behavior unless an explicit approved cutover changes it. Native bookkeeping must use the existing client identity, scope-checked RoleGrants, acceptance and review controls, accounting package pipeline, and one modular monolith; it must not create a second ERP, weaken source-reflection controls, or imply that a local simulation is production acceptance. Client isolation, balanced postings, maker/checker review, and immutable history are mandatory whether optional modules are enabled or not. The detailed acceptance baseline is the owner-provided proposed epic, with VAT/tax and other ancillary modules designated optional by the product owner; feature availability is established only by implemented and verified vertical slices.
