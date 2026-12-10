# AuditSphere — v3 UI design: screen-to-code implementation matrix

**Status:** PROPOSED (design-to-code mapping; not acceptance evidence)
**Authority:** Angular is the only UI (ADR-0002); the Blazor host is retired and is not a target. Pending professional and external decisions that affect these screens are listed in [`completion-policy-decisions.json`](../spec/completion-policy-decisions.json).
**Code baseline:** `master@20706b4f` · prepared 19 October 2026
**Design source:** [v3 code-aligned PDF](../auditsphere-ui-design-v3-code-aligned.pdf) (19 screens) and [editable design source](auditsphere-ui-design-full.figcraft), page "v3 Code-aligned (AS-UX-001)"
**Related:** [Design category index](auditsphere-design-index-current.md) · [current execution task board](../execution/auditsphere-execution-index-task-board-current.md)

## How to read this matrix

Each screen lists the existing Angular route and component, the API endpoints it calls, the server fields that back the design, the permission flags that gate its actions, and the UI changes that remain.

**Method.** Static source scan of `app.routes.ts`, the feature components and their contract files (API URLs, decoder fields, `can*` flags), and `src/AuditSphereOps.Api/Ui/UiEndpoints.*.cs` route templates, with targeted reads of Application records. No application was run. A listed field or flag shows that the contract exists, not that the behaviour was accepted.

**Implementation classes**

| Class | Meaning |
|---|---|
| **R** — Restyle | Data and actions already exist. Apply the v3 visual design to the existing component. |
| **C** — Compose | The design combines data that today lives on more than one route. Either link to those routes or compose existing endpoints; do not duplicate their logic. |
| **P** — Proposed | The design shows a field, projection or action that the current contract does not provide. It needs an approved story and a server change before the UI can show it. |

**Rules for implementers**

- Keep authorization in Application commands and queries. The `can*` flags below are server-projected presentation hints only.
- Reuse the existing component and its contract file. Change the template and styles; do not create a second component for the same route.
- Where a row is marked **P**, show nothing or a neutral placeholder until the server field exists. Never compute it in Angular from partial data.
- Apply the shell tokens from AS-UX-001 (`--as-shell-dark #0f172a`, `--as-canvas #f1f5f9`, `--as-action-primary #2563eb`, 4rem header, 16rem sidebar) in `app.html`, `app.scss` and `core/workspace-navigation.ts`.

## Summary

| # | Screen | Route | Angular component | Primary API | Class |
|---|---|---|---|---|---|
| 01 | Engagement workspace | `app/engagements/:id` | `features/engagements/engagement.ts` · `EngagementDetail` | `GET /api/ui/engagements/{id}` · `/lifecycle` | R · C · P |
| 02 | Engagement activation | `app/engagements/:id/activation` | `features/engagements/activation.ts` · `EngagementActivationReview` | `GET …/activation-review` · `POST …/activation-review/preview` · `POST …/activation-review` · `GET …/activation-review/receipts/{requestId}` | R · P |
| 03 | My work | `app/work` | `features/practice/work-queue.ts` · `WorkflowWorkQueue` | `GET /api/ui/work/tasks` · `/work/reviews` | R |
| 04 | Audit programme library | `app/audit/library` | `features/audit/library.ts` · `AuditProgramLibrary` | `GET /api/ui/audit/library` | R |
| 05 | Workpaper | `app/audit/workpapers/:id` | `features/audit/workpaper.ts` · `WorkpaperEditor` | `GET /api/ui/audit/workpapers/{id}` | R · C |
| 06 | Accounting workspace | `app/accounting` | `features/accounting/workspace.ts` · `AccountingWorkspace` | `GET /api/ui/accounting/clients/{id}` | R · C |
| 07 | Invoice | `app/practice/invoices/:id` | `features/finance/invoice.ts` · `InvoiceDetail` | `GET /api/ui/finance/invoices/{id}` | R · P |
| 08 | Firm books | `app/finance` · `app/finance/books` | `features/finance/ledger.ts` · `FirmLedger`; `features/finance/books.ts` · `FirmBooks` | `GET /api/ui/finance` · `/finance/books` · `/finance/books/trial-balance` | R · C |
| 09 | Group consolidation | `app/consolidation/scopes/:id` | `features/consolidation/scope-workspace.ts` · `ConsolidationScopeWorkspace` | `GET /api/ui/consolidation/scopes/{id}` | R · P |
| 10 | Time & analytics | `app/practice/analytics` | `features/practice/analytics.ts` · `PracticeAnalytics` | `GET /api/ui/practice/analytics` · `/practice/forecasts` | R |
| 11 | Operations | `app/operations` | `features/admin/operations.ts` · `Operations` | `GET /api/ui/operations` · `/operations/discovery` · `/operations/commands/state` | R |
| 12 | Users & access | `app/administration/users` | `features/admin/access.ts` · `UserAccess` | `GET /api/ui/administration/access` · `/administration/microsoft365` | R · C |
| 13 | Client portal | `portal` | `features/portal/home.ts` · `ClientPortalHome` | `GET /api/ui/portal` | R · P |
| 14 | PBC requests | `app/engagements/:id/pbc` | `features/engagements/pbc.ts` · `PbcInbox` | `GET /api/ui/engagements/{id}/pbc` | R |
| 15 | Engagement completion | `app/engagements/:id/completion` | `features/audit/completion.ts` · `EngagementCompletion` | `GET /api/ui/engagements/{id}/completion` | R · C |
| 16 | Financial statements | `app/engagements/:id/statements` | `features/engagements/statements.ts` · `StatementDrillDown` | `GET /api/ui/engagements/{id}/statements` | C · P |
| 17 | Technical library | `app/library` · `app/library/:id` | `features/library/library.ts` · `TechnicalLibrary` | `GET /api/ui/library` | R |
| 18 | Portfolio | `app` | `features/portfolio/portfolio.ts` · `Portfolio` | `GET /api/ui/portfolio/workspace` | R · P |
| 19 | Access denied (state) | any staff route | `core/api.ts` 403 handling · `core/ui.ts` `audit-state` | `ApiError { code, message, correlationId }` | R |

All API paths below are relative to `/api/ui`.

---

## 01 · Engagement workspace — R · C · P

- **Route / component:** `app/engagements/:id` → `features/engagements/engagement.ts` (`EngagementDetail`), with `engagement-lifecycle.ts`, `engagement-contracts.ts`, `engagement-lifecycle-contracts.ts`, `engagement-onboarding-readiness.ts`, `engagement-communications.ts`.
- **Endpoints:**
  - `GET /engagements/{id}` and `GET /engagements/{id}/lifecycle` (seven-phase ribbon).
  - `GET /engagements/{id}/workflow`, `/workflow/tasks`, `/onboarding-readiness`, `/activity`, `/milestones`, `/communications`.
  - `POST /engagements/{id}/task-plan/{action}` and receipts lookup.
  - Procedure table data: `GET /engagements/{id}/fieldwork`, owned by `app/engagements/:id/audit-fieldwork` (`AuditFieldwork`).
  - Manager handover readiness: `GET /engagements/{id}/manager-review`.
- **Server fields behind the design:**
  - Lifecycle: `currentStatus`, `canonicalIndex`, `blockedReasons`.
  - Activation history: `activation`, `advancePayment.allocated`.
  - Archive: `archive.archiveDeadlineDate`, `complianceCountdownDays`.
  - Tasks: assignee, due date and dependency fields from the workflow payload.
- **Actions and flags:** `canActivate`, `canCreatePbcDrafts`, `canExecute`, `canGenerateLetter`, `canPrepareAccounting`, `canViewClientProfile`.
- **Remaining UI changes:**
  - Restyle the lifecycle ribbon as the seven-phase stepper. Phases come only from the lifecycle projection; do not derive them in Angular.
  - **C:** show the procedure summary from `GET …/fieldwork`, or link to `audit-fieldwork`.
  - **P:** "Request Manager review" — there is a `GET …/manager-review` summary but no handover command. Show readiness as text until a command is approved.
  - Split "Current gates" (`blockedReasons`) from "History" (retained activation).

## 02 · Engagement activation — R · P

- **Route / component:** `app/engagements/:id/activation` → `features/engagements/activation.ts` (`EngagementActivationReview`) and `activation-contracts.ts`.
- **Current workspace endpoints:**
  - `GET /engagements/{id}/activation-review` reads `EngagementActivationState` directly.
  - `POST /engagements/{id}/activation-review/preview` accepts the request ID and current review basis and returns `EngagementActivationPreview` in the UI value envelope.
  - `POST /engagements/{id}/activation-review` executes the exact reviewed request, including `expectedRequestHash`, and returns `EngagementActivationReceipt` in the UI value envelope.
  - `GET /engagements/{id}/activation-review/receipts/{requestId}?requestHash=…` reads `EngagementActivationLookup` for recovery.
- **Separate registered API route:** `POST /engagements/{id}/activate` remains in `UiEndpoints.cs` and the emitted OpenAPI contract, but the Angular workspace has no caller for it. It invokes `EngagementLifecycleService.ActivateAsync`, which requires Partner authority and rechecks current unconditional acceptance, holds, the linked approved offer and fully paid/allocated 50% advance. It is a distinct direct lifecycle operation; it does not replace the workspace's preview, explicit assent, request identity and receipt flow. Existing API coverage checks its antiforgery boundary.
- **Server fields behind the design** (`EngagementActivationState`):
  - `Eligible`, `Blockers[]`, `ActiveHolds`, `Decision`, `ReviewBasis`.
  - `Activation` (`RetainedActivationView`).
  - `Commercial` (`ActivationCommercialView`: quotation version and revision, approval IDs, dispatch ID, offer SHA-256, response ID, accepted time).
  - Preview: `EngagementActivationPreview.RequestHash`.
- **Current action behavior:** the UI offers activation only from the server's eligible, unblocked draft state. It previews the exact review basis, requires explicit assent, then executes with the preview hash. The server rechecks current Partner authority, acceptance and commercial/advance gates; the UI retains the exact receipt identity for recovery.
- **Current projection:** `activation-contracts.ts` decodes nullable commercial identity (proposal and quotation revisions, approval IDs, dispatch, offer hash, response and accepted-at) and retained activation evidence. `activation.html` exposes those identities in a keyboard-operable disclosure.
- **Projection boundary:** the current DTO does not return separate risk-approval detail or net-advance amounts. Keep the exact blocker guidance; do not derive or fabricate those values in Angular. Do not show an activation action for an already active engagement.

## 03 · My work — R

- **Route / component:** `app/work` → `features/practice/work-queue.ts` (`WorkflowWorkQueue`) and `work-queue-views.ts`.
- **Endpoints:**
  - `GET /work/tasks`, `GET /work/reviews`, task activity.
  - `POST …/workflow/tasks/{taskId}/complete`, `…/due-date`, `…/{action}`.
- **Server fields behind the design:**
  - `tasks[]`: `procedureTitle`, `dueDate`, `assigneeDisplayName`, `pbcState`, `reviewState`, `taskRevision`.
  - `reviews[]`, `counts`, `asOfDateUtc`.
- **Actions and flags:** `canAssign`, `canChangeDueDate`, `canComplete`, `canRetryAssignment`.
- **Remaining UI changes:**
  - Restyle the queues.
  - KPI cards must use `counts` only. Show "Overdue" only if it is a server count; otherwise omit it.
  - Build the "Waiting for client" panel from `pbcState`.

## 04 · Audit programme library — R

- **Route / component:** `app/audit/library` → `features/audit/library.ts` (`AuditProgramLibrary`).
- **Endpoints:**
  - `GET /audit/library`, `GET /audit/library/{versionId}/sections/{section}`.
  - `POST /audit/library/versions/prepare`, `POST /audit/library/versions/{versionId}/publish`.
- **Server fields behind the design:**
  - `versions[]`: `version`, `status` (DRAFT, PUBLISHED, RETIRED), `contentDigest`, `sourceHash`, `procedureCount`, `sectionCount`, `approvedAt`, `publicationReviewReference`.
  - `sections[]`.
  - Items: `sourceProcedureId`, `sourceWording`, `assertions`, `expectedEvidence`, `applicabilityCondition`.
- **Actions and flags:** `canPrepare`, `canPublish`.
- **Remaining UI changes:**
  - Restyle.
  - "View catalogue" uses the sections endpoint.
  - Show `publicationReviewReference` beside the version status.
  - Keep engagement tailoring off this screen.

## 05 · Workpaper — R · C

- **Route / component:** `app/audit/workpapers/:id` → `features/audit/workpaper.ts` (`WorkpaperEditor`), with `workpaper-command-state.ts`, `-review.ts` and `-contracts.ts`.
- **Endpoints:**
  - `GET /audit/workpapers/{id}`.
  - `POST /audit/workpapers/{id}/commands` (client side), backed by `…/draft`, `…/draft/discard` and `…/submit`.
- **Server fields behind the design:**
  - `procedure` (`procedureId`, `linkedProcedureTitle`), `objective`, `conclusion`.
  - `evidence[]`: `fileName`, `contentSha256`, `linkedAt`.
  - `submissions[]`: `submittedAt`.
  - `draft`: `lastSavedAt`, `lastSaveId`.
  - `lifecycle`, `blockers`.
- **Actions and flags:** `canSaveDraft`, `canDiscardDraft`, `canSubmit`, `canPrepare`, `canProceed`.
- **Remaining UI changes:**
  - Label submissions as result revisions and show the evidence frozen with each submission.
  - **C:** reviewer identity and review revision come from the fieldwork and review-note owners. Link or compose them; do not add review state to the workpaper contract.

## 06 · Accounting workspace (external-source mode) — R · C

- **Route / component:** `app/accounting` → `features/accounting/workspace.ts` (`AccountingWorkspace`). It composes `lifecycle`, `charts`, `counterparties`, `operational-journals`, `operational-opening-balances`, purchase and sales invoice workflows, and `open-item-allocations` for native bookkeeping.
- **Endpoints:**
  - `GET /accounting/clients`, `GET /accounting/clients/{id}`, `GET /accounting/task-owners`.
  - `POST /accounting/clients/{id}/profile`, `/books`, `/periods`, `/rollforward`, `/restatements`.
- **Server fields behind the design:**
  - `profile`: `sourceMode` (EXTERNAL_SOURCE or NATIVE_BOOKKEEPING), `currency`, `fiscalMonth`, `fiscalDay`, `jurisdiction`, `status`, `revision`.
  - `books`, `periods`, `openingBridges`, `amendments`.
- **Actions and flags:** `canReviewOpening`, plus the flags of each composed sub-component.
- **Remaining UI changes:**
  - **C:** the design's KPI cards (trial balance revision, mapping version, adjustment plans, audit differences) and the work queue come from the engagement-scoped routes, not this payload:
    - `app/engagements/:id/tb-intake`
    - `app/accounting/mappings`
    - `app/accounting/adjustment-plans`
    - `app/accounting/differences`
    - `app/accounting/evidence`

    Compose links or summary calls to those routes.
  - Native-bookkeeping mode needs its own design treatment. This screen covers external-source mode only.

## 07 · Invoice — R · P

- **Route / component:** `app/practice/invoices/:id` → `features/finance/invoice.ts` (`InvoiceDetail`).
- **Endpoints:**
  - `GET /finance/invoices/{id}`, with paging for credit notes and receipts.
  - `POST /finance/invoices/{id}/{action}`, `/credit-notes`, `/payment-terms`.
  - `POST /finance/receipts/{id}/allocations`, `/finance/allocations/{id}/reversals`, `/finance/allocation-reversals/{id}/review`, `/finance/invoice-payment-terms/{revisionId}/review`.
  - `GET /finance/commands/receipts/{requestId}`.
- **Server fields behind the design:**
  - `invoiceNumber`, `currency`, `postedAt`, `dueDate`.
  - `lines[]` (`description`, `quantity`, `lineTotal`).
  - `allocations[]`, `appliedAfterReversals`, `outstanding`, `credited`, `creditNotes[]`, `paymentTerms[]`.
- **Actions and flags:** `canApproveInvoice`, `canPostInvoice`, `canSendInvoice`, `canIssueCreditNote`, `canSubmitPaymentTerms`, `canReviewPaymentTerms`, `canRequestReversal`, `canReviewReversal`, `canAct`.
- **Remaining UI changes:**
  - Map "Net applied after reversals" to `appliedAfterReversals`.
  - **P:** "Outstanding cash advance" is an engagement-level gate, not an invoice field. Link to the engagement instead.
  - **P:** there is no tax field in the invoice decoder. Remove the tax caption until a tax contract exists.
  - Send is a status transition today, not evidenced dispatch (gap AUD-WF-03). Do not show dispatch evidence.

## 08 · Firm books — R · C

- **Route / component:**
  - `app/finance` → `features/finance/ledger.ts` (`FirmLedger`).
  - `app/finance/books` → `features/finance/books.ts` (`FirmBooks`).
  - Related: `app/finance/receivables-aging`, `app/finance/end-of-service`.
- **Endpoints:**
  - `GET /finance`.
  - `POST /finance/accounts`, `/finance/journals`, `/finance/journals/{id}/submit|review|post|evidence`, `/finance/periods/{id}/close|reopen`, `/finance/postings/{id}/reverse`.
  - `GET /finance/books`, `/finance/books/trial-balance`.
- **Server fields behind the design:**
  - `accounts[]`, `periods[]`, `postings[]`.
  - `journals[]`: `journalNumber`, `lines`, `postedAt`, `approvedAt`, `revision`.
- **Actions and flags:** `canCreateJournals`, `canReviewJournals`, `canPostJournals`, `canReversePostings`, `canClosePeriod`, `canReopenPeriod`, `canCreateSetup`.
- **Remaining UI changes:**
  - **C:** the KPI cards and ageing panel come from `receivables-aging` and `end-of-service`. Compose or link them.
  - Keep the end-of-service figure as a posted balance with its evidence.

## 09 · Group consolidation — R · P

- **Route / component:** `app/consolidation/scopes/:id` → `features/consolidation/scope-workspace.ts` (`ConsolidationScopeWorkspace`), with `scope-contracts.ts`, `ownership.ts`, `scope-intercompany-state.ts`, `scope-journal-state.ts`, `external-packs.ts`.
- **Endpoints:**
  - `GET /consolidation/scopes/{id}`, paged for components, runs, journals, readiness and eligible packages.
  - `POST /consolidation/scopes/{id}/approve`, `/scopes/{id}/run`, `/components/{id}/approve`, `/runs/{id}/approve`.
  - Intercompany match endpoints.
- **Server fields behind the design:**
  - `components[]`: `clientLegalName`, `currency`, `currencyCompatible`, `mappingVersion`, `hasApprovedComponent`.
  - `groupRevision`, `runs[]` (`calculationHash`), `journals[]`, readiness rows.
- **Actions and flags:** `canPrepare`, `canSubmit`, `canApprove`, `canSubmitIntercompanyMatch`, `canApproveIntercompanyMatch`.
- **Remaining UI changes:**
  - **P:** "Stale · newer source" needs a component-currentness field (gap AUD-FIN-08).
  - **P:** "Build group package" has no route yet (gap AUD-FIN-11). Hide the button until both exist.

## 10 · Time & analytics — R

- **Route / component:** `app/practice/analytics` → `features/practice/analytics.ts` (`PracticeAnalytics`).
- **Endpoints:** `GET /practice/analytics`, with engagement page size up to 100.
- **Server fields behind the design:**
  - `capacityMinutes`, `chargeableMinutes`, `actualMinutes`, `budgetMinutes`, `billed`, `collected`, `collectionPercent`.
  - Completion counts, `departments[]`, `engagements[]`, `definitions`.
- **Actions and flags:** read-only.
- **Remaining UI changes:**
  - Use the server `definitions` for utilisation and realisation captions.
  - The "By team" table comes from `departments[]`.
  - Unbilled time stays off this screen. It is `GET /finance/unbilled-time`, restricted to FinanceManager and FinanceReviewer.

## 11 · Operations — R

- **Route / component:** `app/operations` → `features/admin/operations.ts` (`Operations`), with `operations-contracts.ts` and `operations-command-*`.
- **Endpoints:**
  - `GET /operations`, `GET /operations/discovery` (older unresolved operations).
  - `GET /operations/commands/state`, `GET /operations/commands/receipts/{requestId}`.
  - `POST /operations/commands/preview`, `/operations/commands/actions`, `/operations/lift-quarantine`.
- **Server fields behind the design:** `id`, `kind`, `attemptCount`, `nextAttemptAt`, `errorCode`, `correlationId`, `hasResultEvidence`, `disposition`, `blockers`.
- **Actions and flags:** `canRetry`, `canCancel`, `canLiftQuarantine`, `canApproveRecoveryRestart`, `canPrepare`, `canProceed`, `canPreviousDiscovery`.
- **Remaining UI changes:**
  - Restyle.
  - KPI cards must come from server counts or the discovery result, not a client-side count of one page.

## 12 · Users & access — R · C

- **Route / component:**
  - `app/administration/users` → `features/admin/access.ts` (`UserAccess`) and `access-contracts.ts`.
  - Microsoft 365: `app/administration/microsoft365/tenant-connection` → `features/admin/tenant.ts` (`TenantConnection`).
- **Endpoints:**
  - `GET /administration/access`.
  - `POST /administration/access/preview`, `/assign`, `/assign-invitation`, `/revoke`, `/bind-manual`, invitation endpoints.
  - `GET /administration/microsoft365`.
- **Server fields behind the design:** `displayName`, `accountType`, `currentAccess`, `grantHistory`, `expiresAt`, `invitationStatus`, `directoryStatus`, `independenceImpact`, `blockingReasons`.
- **Actions and flags:** server preview and `blockingReasons`. There are no client `can*` flags.
- **Remaining UI changes:**
  - **C:** the tenant-check card must show the environment, capability and time taken from the Microsoft 365 payload, never a generic "verified".
  - Derive "Expiring grants" from `expiresAt` within the server-returned page only, or request a server count.

## 13 · Client portal — R · P

- **Route / component:** `portal` → `features/portal/home.ts` (`ClientPortalHome`), with `documents.ts`, `finance.ts`, `journals.ts`, `report-action.ts`, `branding.ts`, `contracts.ts`.
- **Endpoints:** `GET /portal` (paged), `POST /portal/first-sign-in`.
- **Server fields behind the design:**
  - `requests[]`: `objective`, `state`, `transferState`, `requestedFormat`, `instructions`.
  - `uploads[]`, `packages[]`, `conversation`, `delegations`, `pendingOnboarding`, `asOfDateUtc`.
- **Actions and flags:** `canWrite`, `canComplete`, `canProvideDocument`, `canDelegate`.
- **Remaining UI changes:**
  - Use the client-only shell. The sidebar shows only "Client portal" (matches `WorkspaceNavigation` for client sessions).
  - "Messages" maps to `conversation`.
  - **P:** the upload limit should come from the server rather than be hard-coded. Current policy is 250 MiB per PBC file and 10 MiB for a signed representation letter. Show text only after a policy field exists, or link to help.

## 14 · PBC requests — R

- **Route / component:** `app/engagements/:id/pbc` → `features/engagements/pbc.ts` (`PbcInbox`).
- **Endpoints:**
  - `GET` and `POST /engagements/{id}/pbc`.
  - `POST /pbc-drafts`, `/pbc-requests/{id}/state`, `/pbc-requests/{id}/more-files`, `/pbc-uploads/{id}/complete`.
- **Server fields behind the design:**
  - `requests[]`: `area`, `objective`, `state`, `dueDate`, `requestRevision`, `acceptance.acceptedAt`, `reviewerUserId`.
  - `intents[]`: `fileName`, `byteCount`, `contentSha256Hex`, `providerIdentity`, `providerReceiptDigest`, `transferState`.
  - `timeline`.
- **Actions and flags:** `canAccept`, `canRequestMore`, `canStartReview`.
- **Remaining UI changes:**
  - Restyle.
  - Keep "Received" (`transferState` and provider receipt) and "Accepted" (`acceptance`) as separate columns and counts.

## 15 · Engagement completion — R · C

- **Route / component:** `app/engagements/:id/completion` → `features/audit/completion.ts` (`EngagementCompletion`).
- **Endpoints:**
  - `GET /engagements/{id}/completion`, `GET …/fieldwork`, `GET …/early-lock/readiness`.
  - `POST …/completion/srm|clearance|opinion|reports|bundle|release-candidate|workprogram-approval`.
  - `/deliverables/{id}/signature`, `/representation-scans/…`, `…/holding-letter/dispatch`.
- **Server fields behind the design:**
  - `clearance.clearedAt`.
  - `release`: `candidateStatus`, `checkpointState`, `checkpointMatchesCandidate`, `checkpointReadBackMatchesManifest`, `issueState`, `releaseManifestDigest`.
  - `bundles.blockers`, `deliverables[]`, `holdingLetter`, `blockers`.
- **Actions and flags:** `canApprove`, `canApproveCurrentWorkprograms`, `canManageFieldwork`, `canPrepareRelease`.
- **Remaining UI changes:**
  - Map each release-gate row to the fields above.
  - Keep "Release" disabled unless `canPrepareRelease` is true and the gates are satisfied.
  - **C:** freeze timing (`ReportSignedAt`, `DueAt`, local and external state) lives with records archives (`app/records/archives/:id`, `FileFreezeService`). Link or compose it.

## 16 · Financial statements — C · P

- **Route / component:** `app/engagements/:id/statements` → `features/engagements/statements.ts` (`StatementDrillDown`), with `statement-contracts.ts` and `tb-source.ts`.
- **Endpoints:**
  - `GET /engagements/{id}/statements`, `/statements/workspace`, `/statements/contributions`, `/statements/split`.
  - `POST /engagements/{id}/statements/export`.
  - Procedure link: `POST /procedures/{id}/review`.
- **Server fields behind the design:**
  - `financialPosition`, `profitOrLoss`.
  - `lines[]` with `priorAmount` and `variance`.
  - `procedures[]` with `currentResult` and `reviewedAt`.
  - `mappingVersion`, `datasetRevision`.
- **Actions and flags:** none on this screen. Review actions belong to the procedure and package owners.
- **Remaining UI changes:**
  - **C:** changes in equity, cash flows, notes and package approval state are **not** in this contract. They live in the financial package and presentation owners:
    - `app/engagements/:id/financial-package`
    - `app/accounting/packages/:id`
    - `features/accounting/presentation.ts`

    The v3 screen merges these. Implement it as a composition or as links.
  - **P:** the "Reviewed object / content revision" column needs a per-statement review field from the presentation contract. Verify before display.

## 17 · Technical library — R

- **Route / component:** `app/library` and `app/library/:id` → `features/library/library.ts` (`TechnicalLibrary`).
- **Endpoints:**
  - `GET /library`, `/library/search`, `/library/{id}`.
  - `POST /library`, `/library/{id}/versions`, `/library/versions/{versionId}/publish`.
- **Server fields behind the design:** `code`, `title`, `category`, `audience`, `status`, `publishedVersion`, `hasDraft`, `history[]`, `effectiveFrom`, `contentSha256`.
- **Actions and flags:** no client flags. The server enforces authority.
- **Remaining UI changes:**
  - Restyle.
  - Use `category` and `audience`. There is no "owner" field.
  - Version history comes from `history[]`.

## 18 · Portfolio — R · P

- **Route / component:** `app` → `features/portfolio/portfolio.ts` (`Portfolio`) and `portfolio-contracts.ts`.
- **Endpoints:** `GET /portfolio/workspace`, `POST /portfolio/export`.
- **Server fields behind the design:**
  - `metrics`: `clients`, `engagements`, `openHolds`, `pendingOperations`, `readyCandidates`, `issuedReleases` (`PortfolioMetrics`).
  - `clients` page, `candidates[]`, `packages[]`, `hasActiveMicrosoftConfiguration`.
- **Actions and flags:** export and navigation only.
- **Remaining UI changes:**
  - The six KPI cards match `PortfolioMetrics`.
  - **P:** the engagement table's lifecycle-phase and per-row hold columns are not in `PortfolioWorkspace`. It returns a client page, not engagement rows with lifecycle state. A new authorized projection is needed.
  - **P:** "Waiting for client", "Awaiting my review" and "Blocked gates" also need a new authorized projection.

## 19 · Access denied (state) — R

- **Route / component:** no dedicated route.
  - `core/api.ts` maps 403 to a "forbidden" resource state ("Not available in your current scope.").
  - `core/ui.ts` provides the shared `audit-state` component.
- **Contract:** errors use `ApiError { code, message, correlationId }` (`src/AuditSphereOps.Api/Contracts/ApiContract.cs`).
- **Remaining UI changes:**
  - Render the v3 generic state through `audit-state`: "Engagement unavailable", no protected names, and a back-to-portfolio action.
  - "Copy reference ID" copies `correlationId` only.

---

## Cross-cutting work (all screens)

| Item | Owner files | Notes |
|---|---|---|
| Dark shell, 4rem header, 16rem sidebar, slate-100 canvas | `app.html`, `app.scss`, `core/workspace-navigation.ts`, `core/navigation.ts` | AS-UX-001 UX-01/UX-02. Preserve session, sign-out and pending-outcome behaviour. |
| Engagement context in header | `app.html` | Display only. A global engagement selector is a new feature, not restyling. |
| Status badges, page header, notices | `core/ui.ts` (`audit-status`, `audit-page-header`, `audit-command-message`) | Restyle the shared components once instead of per screen. |
| Disabled actions with reason | Each feature component | Bind `disabled` and the explanation text to the server `can*` flag and blockers. |
| Responsive, keyboard and accessibility | All | Not covered by the PDF. Required by the AS-UX-001 tracker before acceptance. |

## Proposed server work collected from this matrix

| ID | Screen | Needed | Related gap |
|---|---|---|---|
| P-01 | 01 | Manager-review handover command, or explicit confirmation that readiness is display-only | — |
| P-02 | 02 | Add risk-approval or net-advance detail only if a reviewed server contract supplies those exact fields; never derive them in Angular | AUD-WF-01 |
| P-03 | 07 | Tax fields on invoices before any tax display; evidenced invoice dispatch | AUD-WF-03 |
| P-04 | 09 | Component-currentness field; group financial package route | AUD-FIN-08, AUD-FIN-11 |
| P-05 | 13 | Server-provided upload-policy field per workflow | — |
| P-06 | 16 | Per-statement review identity in the presentation contract | AUD-FIN-04 |
| P-07 | 18 | Authorized engagement-row projection with lifecycle phase and holds; waiting/review/blocked counts | — |

## Verification boundary

- Static mapping only. No build, test or browser run was performed for this document.
- Field lists come from decoder and contract files and may include nested names. Confirm exact paths against the contract file before binding a template.
- Routes and endpoints were read at `master@20706b4f`. Re-check them if the contracts change.

## Current-source reconciliation (2026-12-05)

The entries above preserve the proposed design and the original 19 October 2026 source scan. This dated reconciliation records differences verified against `master@e541c7a1597704a5a8f0cf28a24793d565495483`; it does not convert proposed visual or workflow requirements into approved product behavior.

| Screen | Current-source observation | Reconciled status |
|---|---|---|
| 02 · Engagement activation | `EngagementActivationWorkspace` returns `Commercial`, but `features/engagements/activation-contracts.ts` does not decode or render it. | Still a proposed UI gap. Do not add a card or change activation behavior without an approved story. |
| 07 · Invoice | `features/finance/invoice.ts` decodes and renders `tax`; allocations decode `appliedAfterReversals` and label it “Applied after reversals”. | The two “Remaining UI changes” bullets about adding that mapping and removing tax are stale for the current source. The engagement-level advance and lack of evidenced invoice dispatch remain separate concerns; this reconciliation does not claim either is solved. |
| 18 · Portfolio | The overview still uses `PortfolioWorkspace`. A separate client-first tracker now calls `GET /portfolio/client-progress` and its bounded per-client continuation. It pages 10 clients, returns exact filtered client/visible-engagement totals, includes at most three engagement summaries per client, and exposes authorized filtering and expansion. `EngagementProgressView` supplies phase, lifecycle stage when available, required-task measures, gate/disclosure, due date, next action and responsible role/name. | P-07’s basic lifecycle/task projection is implemented; a second engagement projection is not needed for those fields. The global “Waiting for client”, “Awaiting my review” and “Blocked gates” totals are not returned by this tracker contract and must not be inferred from the loaded page or 3-item previews. Keep those cohort metrics proposed unless an authorized complete-cohort projection is approved and implemented. |

### Supplementary current-source reconciliation (2026-12-06)

This pass checked P-01 through P-06 against `master@7a6019686a6702cd80ccff87ed89bc022b823bcb`. These rows remain proposed design observations; they do not approve new business behavior.

| ID | Current-source evidence | Reconciliation |
|---|---|---|
| P-01 | `ManagerReviewSummaryQuery` and the Fieldwork “Manager review and handoff” panel expose read-only completion/Partner-handoff readiness, blockers and SRM currentness. Manager workprogramme approval, SRM generation and Partner clearance remain distinct commands in the completion workflow. | The existing panel is a readiness summary, not a missing handover command. Keep it read-only; do not add a duplicate command. |
| P-02 | At the `master@7a601968` source baseline, `EngagementActivationWorkspace` returned `Commercial` with exact proposal, quotation, approval, dispatch, offer-hash and response identities, while the Angular decoder and template did not project it. | The baseline gap is resolved by the implementation follow-up below. The current DTO does not contain explicit risk-approval or net-advance fields; do not derive them in the UI. |
| P-03 | `invoice.ts` decodes and displays subtotal, tax and total. Its SENT state explicitly says AuditSphere did not dispatch the invoice. `BillingService.SendInvoiceAsync` only transitions POSTED to SENT and stamps `SentAt`; no dispatch receipt is produced by that action. | Tax display is already implemented. Dispatch evidence remains absent; the current UI warning must remain truthful. The proposed matrix alone does not authorize adding an external delivery workflow. |
| P-04 | Consolidation scope contracts include `currentnessState` and blocker code, and the scope workspace renders that state. Staff routes include the engagement package builder and generic accounting package detail; group consolidation has its own scope workspace. | Component currentness is implemented for consolidation components. No dedicated group financial-package route was found; the existing generic package and consolidation routes remain separate. Do not infer a new route requirement from this proposal. |
| P-05 | Portal UI hard-codes 250 MB for PBC uploads and 10 MB for signed representation letters. The server independently enforces `PbcService.MaxUploadBytes` and `AuditDeliverableService.MaxSignedLetterBytes`; no per-workflow upload-policy field is exposed in the inspected portal contracts. | Limits are enforced server-side but are duplicated in presentation. A server-projected policy remains a proposed contract improvement; keep current limits and validation aligned until an approved change adds that field. |
| P-06 | The statement presentation payload has statement rows without per-statement reviewer identity. The separate content-review workspace is bound to an exact presentation revision and exposes reviewer ID, decision, reason and timestamp for each presentation review. | Review identity exists at presentation-revision scope, not per statement. The per-statement identity remains unverified/absent; do not attribute a presentation-level decision to individual statements. |

### Consolidation read-only reason follow-up (2026-12-06)

At `master@e043d149d41026a60c8a26f351e701db07390ec5`, `ConsolidationScopeWorkspaceDto` projected nullable `accessReason`, and the query returned `Administrator oversight` when an administrator received the audited read-only projection. The Angular decoder retained `accessMode` but dropped `accessReason`; the template repeated the same current phrase as a literal. This was not a current text or authorization defect, but it left a response field outside the decoder trace and could hide a future server-side reason change.

The follow-up now decodes and displays the projected reason, requires it when `accessMode` is `READ_ONLY`, and preserves the existing no-capability behavior. `CompletionContractTraceTests.ConsolidationScopeWorkspaceDecoderPropertySets_MatchEmittedOpenApi` covers component and scope-workspace property parity and the optional/nullable reason. The focused Angular workspace spec passed 46/46; the focused API/OpenAPI and read-only HTTP tests passed 2/2 with the local `qts` PostgreSQL test role; `bash scripts/contracts/verify-openapi.sh` reported the checked-in contract current. This is local verification; browser and beta rollout verification remain pending.

The reconciliation above is a source trace, not a browser or runtime acceptance. The prior WU-003 route/method parity results and OpenAPI check are recorded separately; they do not establish decoder parity for these proposed fields. Browser and beta acceptance remain separate evidence for each exact source.

The focused WU-003 run on `master@e541c7a1597704a5a8f0cf28a24793d565495483` passed 5/5 tests. It resolved 600 Angular API literals to 791 normalized non-root OpenAPI paths with no unmatched literals; 163 direct Angular HTTP request expressions matched emitted verb/path operations; 12 variable-built route fragments were covered by 30 source-backed concrete variants. The negative boundary test exercises malformed JSON, missing antiforgery proof and an out-of-scope command. `bash scripts/contracts/verify-openapi.sh` reported the generated contract current. This establishes route and method parity for the traced calls; it does not claim a complete generated request/response decoder crosswalk or browser acceptance. Full WU-003 acceptance remains pending while decoder parity and the remaining route/action inventory are reconciled.

The client progress projection remains read-only and preserves the existing authorization snapshot and final scope fence. It does not create a client-wide lifecycle stage or percentage. Stage and task completion remain separate; non-audit routes retain their service-specific phase/disclosure. No client records, real-provider effects or professional decisions were used for this reconciliation.

### P-02 implementation follow-up (2026-12-06)

`EngagementActivationReview` now decodes the server's nullable `ActivationCommercialView` and presents its exact proposal/quotation revisions and accepted-at timestamp. The keyboard-operable “Review commercial evidence identities” disclosure exposes the fee-agreement, proposal, quotation-version and approval, dispatch, offer-hash, and response identities. The API contract, Partner authorization, activation review basis, assent, command, and receipt are unchanged. Focused Angular activation tests passed 10/10, scoped lint passed, and the Angular production build passed. This source/test evidence does not substitute for an authenticated activation record; the currently authorized beta Portfolio scope contained no engagements during browser inspection.

The follow-up adds a focused WU-003 property-set regression for the eight activation response decoder objects against emitted OpenAPI, including nested decision, retained-activation and blocker shapes. Proposal and quotation revision fields are asserted to remain strings in OpenAPI and use the decimal-string decoder. The WU-003 API cohort passed 6/6 and its TRX assertion reported all tests executed; this is source-contract coverage, not an authenticated browser check or completion of the broader WU-003 crosswalk.

### AR/AP control reconciliation response trace (2026-12-07)

At `master@8e59f79f97cd73f4db51f3e664d3a6e5461d61fd`, the authorized `GET /api/ui/accounting/clients/{clientId}/open-item-control-reconciliation` response was assigned directly from `HttpClient` as a TypeScript interface. The server returns the selected client, reporting period, currency, as-of date, AR/AP account rows, exact decimal strings, and a reconciliation summary. A malformed or stale response could therefore have been displayed as a current reconciliation without validating its identity or relationships.

The follow-up uses the existing runtime decoder helpers, binds the response to the selected client/period/code/currency/as-of date, preserves all balance values as strings, and checks row status and aggregate `reconciled` consistency before rendering. The API contract and accounting calculation are unchanged. Synthetic Angular regression cases reject a foreign client and malformed decimal; the WU-003 API contract test compares the row and report decoder fields with generated OpenAPI. Focused UI tests passed 10/10, production Angular build and scoped lint passed, WU-003 API tests passed 11/11 with all 11 confirmed executed by the TRX validator, and OpenAPI regeneration reported current. These checks do not complete the remaining all-screen action/decoder crosswalk or establish browser/live financial-record behavior; WU-003 acceptance remains pending.

### Manual settlement option response trace (2026-12-07)

At the `master@3a4676e8a8031c04581a4bff6ceb8520226e1c9d` baseline, `GET /api/ui/accounting/clients/{clientId}/manual-settlement-options` was assigned directly from `HttpClient` to a TypeScript interface. It had no runtime shape/semantic decoder or request-generation fence, so a malformed response or a delayed response after changing client, session, posting date, or settlement kind could leave irrelevant selectors available.

The UI now decodes the existing nested option schemas, validates canonical period dates and posting-date coverage, unique selectors, currency shape and party role against the requested settlement kind, clears old options while loading, and ignores responses outside the exact current client/session/date/kind context. No API, persistence, ledger or settlement-command contract changed. The focused Angular spec passed 13/13, scoped ESLint and the Angular production build passed, the focused WU-003 OpenAPI property-set test passed 1/1, and `bash scripts/contracts/verify-openapi.sh` reported the checked-in contract current. This is local candidate evidence; authenticated settlement-record browser verification and exact-source beta deployment are recorded separately, and WU-003 remains pending.

### Manual settlement preview intent binding (2026-12-07)

At the `master@306fa4528835f74d2f2574167720bca5aad03303` baseline, `POST /api/ui/accounting/clients/{clientId}/manual-settlements/preview` accepted a response when its digest and intent-hash header were well-formed, without binding the returned client, period, party, source kind, currency, amount, cash account or references to the submitted request. A slow preview could also return after the user edited the form.

The follow-up runtime-decodes the existing preview response, compares it with the exact authorized period and settlement intent using the existing decimal precision helper, and discards a response if the form changed while the request was pending. A mismatch leaves no usable preview, so the existing settlement command cannot be submitted from it. The generated API contract and server workflow are unchanged. Synthetic Angular tests cover ten mismatched response fields and a delayed edited-form response; the focused UI spec passed 15/15, the API/OpenAPI property-set test passed 1/1, scoped lint and production build passed, and the checked-in OpenAPI verification passed. This is local candidate evidence; authenticated interaction with an authorized settlement record remains unverified, and WU-003 acceptance remains pending.

### Practice-management workflow trace (2026-12-07)

This current-source pass is bound to `master@450b8ca9618778e1af35594b736365331800d7d1`. It maps the recently added practice-management experiences to their existing Angular surfaces, HTTP operations, decoder owners, and Application query/service owners. It records implemented behavior; it does not convert proposed design details into approved workflow policy.

| Capability | Angular surface and request/decoder | Application/API owner and enforced boundary |
|---|---|---|
| Annual engagement renewals | Portfolio `view=renewals`; `features/portfolio/annual-renewals.ts` reads `GET /portfolio/renewals` and `decodeAnnualRenewals` in `portfolio-contracts.ts`. Preparation remains a separate existing client-scoped command. | `UiEndpoints.Portfolio.cs` → `PortfolioQuery.RenewalsAsync` / `PortfolioQuery.Renewals.cs`. The read requires current client-wide or firm-wide engagement-preparation scope, uses a repeatable-read snapshot and final authorization fence; prior fees are included only when their separate fee-agreement read is authorized. Period overlap and successor state are server-derived. |
| Deadline and exception centre | Portfolio `view=deadlines`; calendar uses `GET /portfolio/deadlines` plus `decodeDeadlineCalendar`; task exceptions use the existing `GET /work/tasks` projection; pending procedure approvals use `GET /work/reviews`. `deadline-centre.ts` validates the returned filter/page identity and bounded row sets. | `UiEndpoints.Portfolio.cs` / `PortfolioQuery.DeadlinesAsync` owns recorded milestone and open-task dates, with `StatutoryMilestoneService` and `EngagementDeadlineReminderQuery` under exact engagement scope, repeatable-read and final authorization/freeze checks. Work-task and review modes retain their existing query owners and scopes. |
| Reusable PBC request packs | Engagement Task plan; `engagement-task-plan.ts` reads the retained template catalog, posts selected pack data to `POST /engagements/{engagementId}/task-plan/pbc-pack/preview`, then separately submits `POST .../pbc-drafts` and recovers through `GET .../receipts/{idempotencyKey}`. The review, plan and receipt use runtime decoders bound to the engagement, template revision, digest and selected items. | `UiEndpoints.WorkflowTasks.cs` → `EngagementWorkflowPlanService.PreviewPbcPackAsync` / `CreatePbcDraftsAsync`, `WorkflowTemplateService`, and `EngagementWorkflowPlanService.PbcPacks.cs`. Execution requires the current active engagement and retained plan; delivery queueing is a separate reviewed option and uses the existing durable path. It does not send from a tab switch or preview. |
| Profitability forecast | Practice Forecast page; `practice-forecast.ts` reads `GET /practice/forecasts` and decodes the page, engagement and resource projections with `decodeForecast`. | `UiEndpoints.PracticeInsights.cs` → `PracticeAnalyticsQuery.ForecastAsync` / `PracticeAnalyticsQuery.Forecast.cs`. It estimates from approved time, planned tasks and recorded rates; its own endpoint description states that it creates no accounting records. Forecast fields remain estimates and are not posted ledger actuals. |
| Engagement communication register | Engagement communication-register panel; `communication-register.ts` reads and appends at `/engagements/{id}/communication-register`, and reads `/receipts/{requestId}` after an uncertain write. Page, entry, eligible staff and receipt shapes are decoded; request identity and engagement ownership are checked. | `UiEndpoints.cs` → `EngagementCommunicationRegister` in the Application layer. The POST appends an internal note/follow-up and does not contact external recipients. Existing timeline/outbound-mail history remains a separate read model. |
| Global workspace search | Shared shell search; `features/search/search.ts` calls `GET /search` and `decodeSearch` for bounded, typed result records and in-app destinations. | `UiEndpoints.cs` → `GlobalSearchQuery` and its evidence extension. Each result kind applies the destination's corresponding role/scope; client identities and stale/disabled sessions are refused. Search is metadata-only: file contents and email are excluded. |
| Deterministic audit investigation suggestions | Engagement fieldwork investigation panel; `fieldwork-investigations.ts` reads `GET /engagements/{id}/fieldwork/investigations` and `decodeInvestigations`, validating engagement identity and bounded groups/items. | `UiEndpoints.Fieldwork.cs` → `AuditFieldworkWorkspaceQuery.InvestigationsAsync`. Suggestions are limited to exact-scope recorded evidence and current read permissions; the projection is read-only and does not create findings, audit conclusions, or professional decisions. |
| Client progress tracker | Portfolio `view=progress`; `portfolio-contracts.ts` decodes the client page, bounded preview and filtered per-client continuation. | `UiEndpoints.Portfolio.cs` → `PortfolioQuery.ClientProgressAsync` and the existing progress query. Counts share the authorized filtered cohort; lifecycle stage and task completion are separate server projections. No client-wide averaged percentage or mutation is introduced. |

The focused `CompletionContractTraceTests.PracticeManagementResponseDecoderPropertySets_MatchEmittedOpenApi` test compares 20 listed renewal, deadline-calendar, forecast, search, communication-register, PBC-pack and investigation decoder/interface property sets exactly with generated schemas, also checks the shared PBC definition (21 exact shapes total), and verifies that the task and review card decoders are exact eight-field UI projections contained in their larger emitted API row schemas. The broader WU-003 cohort also checks Angular route/method parity, selected dynamically composed paths and negative command-boundary behavior. On this source, the local focused WU-003 run passed 12/12 with all tests executed, `bash scripts/contracts/verify-openapi.sh` reported the contract current, the focused practice-management/domain cohort passed 55/55, and the retained PBC-pack durable-flow test passed 1/1. These checks do not prove every screen's complete UI action/authorization/decoder graph, every semantic invariant, or a positive live record journey; WU-003 remains open for that full crosswalk.

The built-in browser on the enrolled beta showed the tracker finished loading at `2026-12-07 08:15 UTC`, with exact authorized filtered totals of zero clients, zero engagements and zero clients without visible engagements. The page displayed “No clients match these filters in your current scope.” Opening Annual renewals displayed “Annual renewals require current client-wide or firm-wide engagement preparation access.” No protected renewal data or client records were available to inspect, and no business mutation was made. These are genuine empty-scope and access-boundary observations, not positive workflow acceptance. The exact-source deployment receipt for `450b8ca9618778e1af35594b736365331800d7d1` is recorded with that release; its authenticated smoke and full regression fields were `NOT_RUN` at release time. The interactive browser observation happened afterward; it does not change the receipt or establish full regression.

### Annual renewal preparation handoff trace (2026-12-08)

At `master@da1e27f8caafc5712278f51f7b30cd5ac06cb821`, I traced the renewal row's “Prepare next period” link through the client workspace. The link carries the client ID and exact source engagement ID into `/app/clients/{clientId}/engagements/new`; the workspace reads `/api/ui/clients/{clientId}/annual-engagement/{sourceEngagementId}` and binds the decoded `AnnualEngagementPreparationState` to both route identities. It separately reads the creation review basis, previews the submitted fields, sends the reviewed create request, and recovers an uncertain result by the original request ID and hash. `UiEndpoints.EngagementCreation.cs` dispatches preview/create to the annual preparation owner only when that exact source ID is present. The command records a blocked draft; activation and professional acceptance remain separate.

WU-003 now explicitly checks the five emitted route variants for this handoff and compares the five response decoder property sets, the request type, and nested field interface against OpenAPI. Its TypeScript property scanner also recognizes optional fields such as `expectedRequestHash`. The focused WU-003 API cohort passed 15/15; the TRX validator confirmed all 15 executed. `bash scripts/contracts/verify-openapi.sh` reported the checked-in contract current, and `git diff --check` passed. The first local cohort attempt used the absent default `postgres` role and failed two database fixtures; rerunning with the existing local role `qts` passed. The existing synthetic `AngularAnnualEngagementJourneyTests.PriorPeriodReferenceCreatesOneReviewedBlockedAnnualShellWithoutCopyingApprovals` journey also passed 2/2 for Manager and RelationshipManager, including the foreign-source 403 and reviewed blocked-draft path. This automated browser journey used isolated fixtures; no authenticated live-beta browser journey was run here. No product/API behavior or live records changed in this slice. The complete all-screen crosswalk remains open, so WU-003 acceptance stays pending.

### Deadline centre read variants (2026-12-08)

The same source pass traced all three Portfolio deadline-centre read modes. Calendar uses `GET /api/ui/portfolio/deadlines` with days/timing/page echoed through `decodeDeadlineCalendar`. Holds, waiting-for-client and rework filters map to `GET /api/ui/work/tasks?view=ON_HOLD|WAITING_FOR_CLIENT|CHANGES_REQUIRED&pageSize=25`; under-review maps to the same authorized queue with `view=UNDER_REVIEW`. `decode(exceptionShape)` checks the returned view and duplicate task identities. Pending procedure approvals use `GET /api/ui/work/reviews?pageSize=25`; `decode(approvalsShape)` rejects duplicate results. Both queue decoders intentionally consume eight-field projections of their larger emitted row schemas; the WU-003 test asserts these exact UI subsets. `UiEndpoints.Portfolio.cs` owns the calendar query, while `UiEndpoints.WorkflowTasks.cs` owns the task and review reads; the shared workflow-experience flag and each query's existing authorization remain server enforced. The current generic Angular/OpenAPI path and verb checks, selected decoder-shape checks, WU-003 cohort and generated OpenAPI check passed as recorded above. No workflow policy or runtime behavior changed; broader all-screen traceability remains open.

### Global search and task activity trace (2026-12-08)

At local `master@d2bfe596d9db8abcad4d636adbaa6bcfd39cf44e`, the shared shell search submits `GET /api/ui/search?term=…`. `UiEndpoints.cs` rejects raw terms over 100 characters, resolves the trusted actor before and after `GlobalSearchQuery.SearchAsync`, and retains administrator-oversight read evidence. The query refuses disabled, stale-session and client identities; scopes candidate sets by each result kind's route roles; then applies a repeatable-read authorization snapshot before disclosure. Invoice and technical-library hits use their existing read owners. `GlobalSearchQuery.Evidence.cs` adds bounded local metadata for accepted PBC filenames, workpapers, financial packages and specialist evidence references; contents, email, provider paths and SharePoint identifiers are not returned. The Angular `decodeSearch` bounds the result and accepts only local `/app` destinations. The current WU-003 `PracticeManagementResponseDecoderPropertySets_MatchEmittedOpenApi` test includes exact property parity for `GlobalSearchHit` and `GlobalSearchResult`. At this SHA, `AUDITSPHERE_TEST_DB_ROLE=qts dotnet test tests/AuditSphereOps.Api.Tests/AuditSphereOps.Api.Tests.csproj --no-restore -c Release --maxcpucount:1 --filter 'CompletionUnit=WU-003'` passed 15/15 with zero failures or skips; `dotnet build tools/AuditSphereOps.OpenApiEmitter/AuditSphereOps.OpenApiEmitter.csproj --no-restore -c Release --maxcpucount:1` passed with 0 warnings and 0 errors; and `bash scripts/contracts/verify-openapi.sh` reported the checked-in contract current. The TRX validator confirmed all 15 tests executed. Existing `GlobalSearchJourneyTests` cover openable-result scope, keyboard/context behavior, stale-session late-response clearing, and firm/identity boundaries; those journeys were located but not run in this source-trace pass. These focused checks do not complete WU-003's all-screen traceability acceptance.

The My Work task detail reads the bounded task timeline from `GET /api/ui/engagements/{engagementId}/workflow/tasks/{taskId}/activity`. `UiEndpoints.WorkflowTasks.cs` applies the existing workflow-experience availability gate. `WorkflowTaskActivityQuery` validates page size, paired date/cursor inputs and a UTC range of at most 90 days, verifies the exact task binding under an internal engagement grant, selects at most page size plus one, and reauthorizes before returning the page. `work-queue.ts` requests 50 events only for the selected task while task access remains current; `decodeActivity` restricts event kinds and requires the recorded reasons for cancellation, reopening and hold transitions. `ActivityTimelineDiscardsRowsWhenGrantIsRevokedDuringRead` covers revocation during the read; focused component cases are in `work-queue.spec.ts`. These test sources were inspected, not executed in this pass. No workflow behavior or protected records changed; this is a source trace only, not browser or live-record acceptance.

### Core engagement, audit and accounting contract trace (2026-12-08)

At local `master@d2bfe596d9db8abcad4d636adbaa6bcfd39cf44e`, I reconciled the primary response and command contracts for matrix screens 01–06 against the current Angular callers, API registrations, Application owners and emitted OpenAPI:

| Screen | Current request/decoder and server owner | Boundary or excluded behavior |
|---|---|---|
| 01 Engagement workspace | `engagement.ts` reads `GET /engagements/{id}` and checks returned engagement ID plus bounded hold paging with `decodeEngagement` in `engagement-contracts.ts`; its composed lifecycle panel reads the existing lifecycle projection. The detail endpoint calls `WorkspaceQuery.EngagementAsync`. | The query requires an exact internal engagement grant, rechecks the advertised activation/client-profile/accounting capabilities and the engagement grant before returning. Client navigation authority is independently checked; lifecycle remains read-only. |
| 02 Engagement activation | `activation.ts` reads state, previews, executes and looks up the exact receipt through `/engagements/{id}/activation-review`; the five response decoders and request shape are traced in the prior activation and annual-handoff notes. | Preview is read-only; execute requires the exact review basis/request hash and server-side Partner authority, acceptance and commercial/advance gates. |
| 03 My Work | `work-queue.ts` reads the bounded task and review queues, selected task workspace, assignee choices and selected-task activity. Existing queue decoders and eight-field task/review projections are checked by the WU-003 source/property tests; task activity has its own bounded cursor decoder. | Queue and activity routes retain the workflow-experience gate and their existing authorization. Task activity is requested only for the selected task; assignment/completion actions continue through the existing command owner. |
| 04 Audit programme library | `library.ts` decodes the library, selected version, section summaries and paged procedure detail. Prepare/publish payloads are checked against `PrepareAuditProgramInput` and `PublishAuditProgramInput`. API reads call `AuditProgramLibraryQuery`; changes call `AuditProgramService`. | Read scope is internal and rechecked. `canPrepare`/`canPublish` are projected only for the separately authorized firm-wide program owner; publishing records the review reference and does not imply professional acceptance. |
| 05 Workpaper | `workpaper.ts` decodes `WorkpaperRecordView`, including draft, frozen submissions and linked evidence. `workpaper-command-state.ts` uses the separate state/prepare-save/preview/recover/actions/receipt contract and keeps exact request identity. The current API action envelope is `WorkpaperCommandRequest` handled by `WorkpaperCommandWorkspace`. | The current Angular owner uses the exact command/recovery path; the older `/draft`, `/draft/discard` and `/submit` endpoints remain separate compatibility routes. Draft save, final-action assent and submission remain distinct. |
| 06 Accounting workspace | `workspace.ts` reads the bounded accounting client page, engagement-scoped task-owner summary, client workspace and selected detail resources. The manual runtime decoders validate client identity, page bounds, period/book/amendment linkage and exact opening-balance decimal strings. Main Application owners are `AccountingWorkspaceQuery` and `AccountingTaskOwnerQuery`; dimensions and child ledgers remain owned by their feature endpoints. | Client books require existing client-wide authorization. Task-owner summaries use assigned authorized engagements and do not grant client-wide books or period setup. Firm books and consolidation remain separate. |

`CompletionContractTraceTests` now checks the engagement, audit-library, workpaper and accounting property sets represented above against emitted OpenAPI; it also checks the library prepare/publish payloads and workpaper nested command fields/envelopes. The focused `CompletionUnit=WU-003` API cohort passed 18/18 with zero failures or skips, and the TRX validator confirmed all tests executed. `bash scripts/contracts/verify-openapi.sh` reported the checked-in contract current after these source changes; no contract file was modified. This was a source and contract-test pass, not a browser run, positive live-record journey, or full authorization matrix. Remaining screens/actions and their complete semantic decoder coverage remain open under WU-003.

### Operational, analytics and administration contract trace (2026-12-08)

At `master@c0ba34c87648e6ecc3205a2c4f4c277e6872a5a5`, I traced the current read projections for screens 07–12. This supplements the earlier proposal mapping; proposed screen layouts and workflows remain design context, not authorization to change product policy.

| Screen | Angular request and decoder | API/Application owner and boundary |
|---|---|---|
| 07 Invoice | `InvoiceDetail` reads `/finance/invoices/{id}` through `decodeInvoice` in `finance/invoice.ts`. The response covers exact invoice totals/lines, tax, persisted allocations/reversals, receipts, credits, payment terms and server `can*` flags. | `UiEndpoints.Finance.cs` binds the response to `FinanceInvoiceWorkspaceResponse` and `BillingInvoiceWorkspaceQuery`; the exact invoice read remains under existing firm-finance authorization. Invoice `SENT` does not imply provider dispatch. |
| 08 Firm books | `FirmLedger` reads `/finance` with `decodeLedger`; `FirmBooks` reads `/finance/books` with `decodeBooks` and `/finance/books/trial-balance` with `decodeTrialBalance`. Exact decimal values remain strings. | `FirmFinanceQuery`, `FirmBooksWorkspaceQuery` and the existing trial-balance owner keep firm-ledger permissions separate from client books and group consolidation. The three current decoders and their read-only reason shapes are covered against emitted OpenAPI. |
| 09 Group consolidation | `ConsolidationScopeWorkspace` reads `/consolidation/scopes/{id}` through `decodeScopeWorkspace`; component rows use `decodeConsolidationComponent`. | `ConsolidationScopeWorkspaceQuery` retains group/component scope, currentness blockers and its final authorization recheck. It does not open client sibling ledgers. Existing WU-003 coverage checks both decoder shapes and the optional nullable administrator read-only reason. |
| 10 Time & analytics | `PracticeAnalytics` reads `/practice/analytics` through `decodeAnalytics`; its forecast view reads `/practice/forecasts` through the separately decoded forecast component. Analytics pages are cursor-bound and distinguish page rows from period-wide measures. | `PracticeAnalyticsQuery.GetAsync` and its read authorization own these projections. Forecast estimates remain separate from firm-ledger actuals. Forecast decoder parity is covered by the existing practice-management trace; the analytics response now has its own exact property-set assertion. |
| 11 Operations | `Operations` reads `/operations` and bounded `/operations/discovery`; guarded recovery loads `/operations/commands/state`. `decodeOperations`, `decodeOperationDiscovery` and the operation-command decoders retain redacted state and exact string counters. | `OperationRecoveryService` requires the existing firm-wide Administrator assignment for the operation ledger/discovery. `OperationCommandWorkspace` supplies current eligibility and review basis; recovery mutations retain preview, assent and receipt boundaries. Queue/provider state does not claim provider success. |
| 12 Users & access | `UserAccess` reads `/administration/access`; optional Microsoft administration is loaded separately from `/administration/microsoft365`. Access contracts decode users, scoped grants, group/client/engagement options, operation summaries and history. | `UserAccessWorkspaceQuery` checks current firm-wide Administrator authority before materialization and rechecks it before returning the projection. Microsoft directory authority remains a separate capability. Existing role assignment/revocation review and consent controls are unchanged. |

The new `CompletionContractTraceTests.AnalyticsOperationsAndUserAccessDecoders_MatchEmittedOpenApi` assertion compares 17 exact response/row decoder property sets for analytics, firm trial balance, operations/state and Users & Access against generated OpenAPI. During this check, `OperatorOperationSnapshot` exposed a real omission: OpenAPI and the Application snapshot include `requestDigest`, but `decodeOperatorOperation` dropped it. The receipt decoder compares the reviewed and recorded `before` snapshots, so dropping the digest also dropped it from that consistency check. The UI decoder now validates the 64-character SHA-256 value and receipt validation requires the digest to remain unchanged from before to after. `operations-command-contracts.spec.ts` covers malformed, changed-before and changed-after digests; this changes no API, persistence or recovery action.

Focused evidence on the local candidate: the `CompletionUnit=WU-003` API cohort passed 19/19, and `scripts/verification/assert-test-results.py` confirmed 19 executed, 19 passed, zero skipped. The focused Angular operation-contract spec passed 8/8; scoped lint passed for the production decoder; `bash scripts/contracts/verify-openapi.sh` reported the checked-in contract current; and `git diff --check` passed after all source and matrix edits. An ESLint attempt that included the spec path returned its configured ignored-file warning; rerunning lint on the production decoder alone passed. No full CI, live-record journey or built-in browser verification was performed for this decoder/traceability slice. WU-003 remains open for the rest of its crosswalk and runtime acceptance.
