# AuditSphereOps — AGENTS.md

**Mission:** implement the smallest correct change and release it to the enrolled beta with the fastest trustworthy feedback. Optimize agent context, local test time and PR scope; never weaken client isolation, accounting integrity, immutable evidence or human audit approvals. Read this file at session start, then only the task-relevant sources.

## 1. Navigate before coding

1. Restate intent, existing behavior, non-goals, acceptance criteria and affected module. For a small fix, implement directly; plan only multi-boundary work.
2. Read the assigned story and `docs/architecture/auditsphere-architecture-code-map.md` before searching. Follow existing code paths, analogous commands, contracts and nearby tests. Prefer targeted `rg`/file reads, not repo-wide dumps.
3. **Functional authority:** apply, in order, (1) explicit product-owner decisions, except that qualified professional decisions remain with their qualified owners; (2) applicable current approved ADRs; (3) the Revision 2.3 approved functional baseline in `docs/requirements/auditsphere-requirements-index-current.md`; (4) current technical architecture and implementation contracts consistent with that baseline; and (5) execution records, task boards and verification evidence. An approved ADR controls over Revision 2.3 only within the ADR's explicit scope. Execution evidence describes implementation, not requirements authority. Non-R2.3 `PROPOSED`, `HISTORICAL_SOURCE` and `SUPERSEDED` material does not authorize implementation.
4. **Task state:** `docs/execution/auditsphere-execution-index-task-board-current.md`. Read only relevant/newest sections of the current-slice handoff; query `docs/execution/status.json` with `jq` for specific fields. Historical verification is not today's verification.
5. If essential context is missing, ask a focused question or report `BLOCKED_CONTEXT`. If authority conflicts, report `BLOCKED_DECISION`. Do not guess paths, signatures, contracts or results.

Apply an approved ADR within its explicit scope without asking for the same decision again. The owner delegates reversible documentation corrections and routine engineering choices that comply with current requirements and approved ADRs: choose the smallest backward-compatible, fail-closed change and record its rationale and acceptance rule. This delegation does not supply professional policy, human review, release evidence or permission for external effects.

## 2. Technical boundaries

**Stack:** pinned .NET 11 / C# 15, ASP.NET Core 11, Angular 22 / Material-CDK, EF Core 11 / Npgsql 11 / PostgreSQL 19.x for local tests, CI and self-managed Hostinger acceptance, .NET Worker and existing durable operations. Azure is reserved for Microsoft Entra and SharePoint integration; do not provision Azure PostgreSQL or change Azure database templates under this scope. Honor `global.json`, `.config/dotnet-tools.json`, `Directory.Packages.props`, NuGet locks and `src/AuditSphereOps.Ui/.nvmrc`.

Backend containers remain framework-dependent and use the standard .NET JIT. Do not enable Native AOT, trimming or ReadyToRun as part of routine dependency updates.

| Directory under `src/` | Owns |
| --- | --- |
| `AuditSphereOps.Domain/` | Domain types, invariants, pure deterministic calculators |
| `AuditSphereOps.Application/` | Static commands/queries, authorization, financial workflows and durable-operation contracts |
| `AuditSphereOps.Infrastructure/` | EF Core, capability-split `AuditSphereDbContext`, providers |
| `AuditSphereOps.Migrations/` | Historical and current EF migrations, model snapshot, migration bundle inputs |
| `AuditSphereOps.Api/` | Authenticated `/api/ui/*` endpoints, HTTP/OpenAPI contracts, Angular serving |
| `AuditSphereOps.Ui/` | Angular staff/client UI, same-origin API, server-projected `can*` states |
| `AuditSphereOps.Worker/` | Durable background work, retries and reconciliation |

Preserve three independent financial domains: firm's own ledger/billing, per-client accounting/TB/GL/adjustments, and group consolidation. Consolidation never writes component books; client books never post into the firm's ledger. Native client bookkeeping requires an explicitly approved service/cutover; import-first clients must continue working. VAT/tax is separately scoped. Inventory/procurement operations, payroll execution, payment initiation and external tax filing are not implied.

Use existing partial capability files (`<Service>.<Capability>.cs`, `AuditSphereDbContext.<Module>.cs`) and stable public APIs. Cross-layer work proceeds only as needed: Domain → Application → Infrastructure → API/OpenAPI → Angular. Never place business-state mutations/authorization solely in UI, or let Angular call Graph, access credentials or bypass API.

EF migration sources and the model snapshot live in `src/AuditSphereOps.Migrations/Persistence/Migrations/`. Keep Infrastructure model/configuration changes separate; generate migrations and run pending-model checks with `--project src/AuditSphereOps.Migrations --startup-project src/AuditSphereOps.Api`. API and Worker reference the migration assembly so publishing and migration execution carry the same compiled history.

## 3. Fast, minimal implementation

- Change only what the requirement needs. Reuse nearby patterns/services/queries/calculators; no broad refactor, speculative abstraction, generic framework, duplicate workflow or unrelated formatting.
- Complete one coherent behavior per task/PR, including all inseparable layers. Keep diffs reviewable; stop and simplify on scope expansion.
- Keep affected current Markdown aligned with each completed code change: architecture/code owners, contracts, user/operator guidance and verification boundaries. Survey repository-wide references for renamed or changed concepts; preserve historical/source snapshots and approved decisions, and record exact observed evidence separately from implementation claims.
- **Task-first UI:** Use existing Angular Material and workspace tokens for clear headers, one contextual primary action, labelled controls and progressive disclosure. Preserve exact reviewed values, owned drafts, pending request identity and keyboard focus. Verify keyboard access, 320 CSS px reflow and 200% browser zoom on changed screens. Client progress uses derived engagement lifecycle, separate task measures and counts from the complete authorized filtered cohort.
- **UI/UX workflow:** Identify the user, task and permissions. Inspect the source and rendered workspace. Audit usability with the reviewed Impeccable guidance, then consult UI/UX Pro Max alongside the [workspace visual foundation](docs/design/auditsphere-design-ui-visual-foundation-current.md). Use Taste for approved customer-facing visual differentiation and relevant Emil skills for interaction, mobile resilience and motion. Make the smallest component change, exercise the rendered workflow and finish with an accessibility and regression review. Load only the guidance relevant to the change.
- **Targeted browser verification before pushing UI changes:** use the repository-pinned Microsoft Playwright CLI and its installed agent skill against a local or synthetic app. Reuse a named ephemeral session (`-s=auditsphere-ui`) and running app servers; wait for semantic readiness with a bounded wait, never a fixed sleep. Exercise the changed route, inspect console errors and failed network requests, verify keyboard access, and check reflow at 320 CSS px and 640 CSS px (200% zoom equivalent of 1280 CSS px). Close the session after the check. Keep authentication and test data local; never use production or customer data. Install with `bun install --cwd tools/auditsphere-browser --frozen-lockfile` and `./tools/auditsphere-browser/node_modules/.bin/playwright-cli install --skills=agents`. The CLI is preferred for focused Codex browser checks and debugging; it does not replace Angular specs or the .NET Playwright regression suite.
- **Restore/install once:** `dotnet tool restore`, `dotnet restore AuditSphereOps.slnx --locked-mode`, `npm --prefix src/AuditSphereOps.Ui ci` and (for the separate browser CLI package) `bun install --cwd tools/auditsphere-browser --frozen-lockfile` only for a fresh environment or changed toolchain/lockfiles. Do not reinstall dependencies for every edit.
- Diagnose with the smallest applicable build/test, preferably once after the coherent edit. On failure rerun only the failed check after fixing it; don't rerun already-passing suites without relevant new changes.
- **Development loop:** reuse the active backend/Angular servers. For a fresh loop use `scripts/dev/backend-watch.sh` (Debug, no restore, process-local noncanonical Angular routes) and `npm --prefix src/AuditSphereOps.Ui start`. Do not run competing builds against the same project/configuration outputs. Avoid a separate build when the selected test already compiles the affected code. Never use stale `--no-build` binaries.
- Never claim a simulation, TODO, proposed story, UI route or passing compile proves production readiness.

## 4. Test policy — local targeted; full suite in CI/CD

**Default:** full test suites run through CI/CD only. Do not run the complete .NET, Angular, Playwright, Python, or PowerShell suites locally. For a coherent development slice, select the smallest credible local checks that cover the changed behavior and risk; run them once after the slice rather than after every edit. Real-user beta acceptance is separate and never replaces required engineering verification or professional approvals.

| Change | Minimal local verification |
| --- | --- |
| Docs/comments/formatting | `git diff --check`; specific documentation validator if affected. Zero tests for nonbehavior changes. |
| Styles/markup only | Visual/targeted check; test only if interaction, a11y or contract behavior changed. |
| Calculator/domain rule | Existing focused xUnit class/method and a boundary assertion only if new behavior is uncovered. |
| Angular behavior/decoder | One affected `.spec.ts` with `--include`; Angular build when template/compilation risk warrants. Use the repository-pinned Playwright CLI for dynamic local/synthetic UI checks. |
| Command/API/persistence | Focused existing .NET test against dedicated test DB; only critical changed-behavior cases. |
| Authorization, ledger, approval, concurrency, migration, provider | Small focused positive/negative cohort covering the affected high-risk invariant. Never waive meaningful protection. |

Prefer existing bounded task packets when relevant:

```bash
./scripts/agent-check --list
./scripts/agent-check <capability>          # prerequisite check; runs no tests
./scripts/agent-check <capability> --run    # only the selected cohort
```

Database packets pin `127.0.0.1:5433/auditsphere_tests`. Set `AUDITSPHERE_TEST_DB_ROLE` to an existing local role when the test cluster uses a role other than `postgres`. Leave `AUDITSPHERE_TEST_CONNECTION` unset for these packets.

For routine development select one named test. The complete regression suite runs in the exact-source nightly/manual release-verification workflow, not locally:

```bash
# Substitute an existing class/method name.
dotnet test tests/AuditSphereOps.Domain.Tests/AuditSphereOps.Domain.Tests.csproj \
  --no-restore -c Release --maxcpucount:1 --filter 'FullyQualifiedName~ChangedBehaviorTests'

# Substitute the existing affected Angular spec path.
npm --prefix src/AuditSphereOps.Ui run test:ci -- --include 'src/app/**/affected.spec.ts'

git diff --check
```

Use `tests/AuditSphereOps.Api.Tests/` or `tests/AuditSphereOps.E2E.Tests/` only when the modified HTTP/browser behavior needs that boundary. Do not use `--no-build` if changed source/test binaries were not rebuilt. PostgreSQL tests use `auditsphere_tests` on local port 5433 (or the approved isolated test setting), never development/production. Report `BLOCKED_TEST_ENV` if unavailable.

For browser-visible changes, use the repository-pinned Microsoft Playwright CLI for focused dynamic verification: open the target local/synthetic page, exercise the relevant flow, check responsive rendering and inspect console/network errors. Use the built-in browser when the CLI cannot expose required runtime evidence. Record what was and was not verified.

Run additional checks only when impacted: EF model drift after model/migration changes, `bash scripts/contracts/verify-openapi.sh` after API contract changes, targeted .NET Release build for changed project, Angular build after substantive template changes. Full unfiltered suites run only in CI/CD release verification.

### Minimize the number of tests, not their value

- Extend a nearby existing behavior test before adding a new test file. Prefer one high-signal regression per changed behavior; add a distinct denial/boundary test where security, money, staleness or retries demand it. Parameterize equivalent cases rather than duplicating fixtures.
- Avoid unit/API/E2E copies of identical assertions, tests for trivial accessors, mass snapshots, implementation-mirroring tests, speculative case explosions and artificial coverage targets.
- Do not remove, skip, weaken or alter expected results to reduce test count. Consolidate genuine duplicates only when every unique invariant remains covered and the reduction is reviewed.
- New tests must derive expected results from requirements/accounting rules, not from whatever the new code happens to return. Test count is never a success metric.
- **Correctness over count:** Prioritize correctness against requirements over test quantity. Run relevant existing tests and add minimal, behavior-focused tests where they provide meaningful regression protection. Derive expected outcomes from requirements and established domain rules, not merely from the generated implementation. Do not weaken tests solely to make a failing patch pass. Validate end-to-end behavior where unit tests or mocks cannot establish correctness.

### CI/CD responsibilities (existing workflows)

- `.github/workflows/ci.yml`: fast push/PR gate with Angular lint/build, Release compilation, EF/OpenAPI drift, publication, static validation and docs. It does not run complete test suites.
- For workflow edits, validate affected YAML with `./scripts/agent/actionlint.sh .github/workflows/<workflow>.yml`; the wrapper downloads only the checksum-verified pinned actionlint release into ignored `.local/` state.
- The `Verify · Codex browser tooling` CI check verifies the locked CLI package and installed agent skill; it does not execute browser tests.
- `.github/workflows/release-verification.yml`: nightly/manual full exact-source gate: complete unfiltered Domain, API via verified process-isolated shards, Angular specs, Playwright/PostgreSQL suites, release contracts and evidence reconciliation. All cases must be assigned and pass.
- `.github/workflows/release.yml`: protected production release requires successful fast CI and complete release-verification evidence for the exact source SHA.
- `.github/workflows/hostinger-acceptance-images.yml`: evaluate the environment-scoped beta hold in a job with `deployment: false` before building images. Beta iterations use trusted exact-source fast CI, immutable image provenance and the existing smoke/readiness checks; the workflow records full-regression status separately. Do not add a second full-suite certification gate to each low-risk beta iteration. A held or invalid candidate must create no deployment status; the rollout helper also fails closed if reached while held.
- Do not put complete suites in routine fast CI. Keep them in scheduled/manual release verification and run them for owner-designated high-risk changes. Focused local checks may reproduce the failed cohort. Record exact commands, outcomes, source SHA and any blocked environment.
- Report tests executed with results, deferred suites and exact SHA. Distinguish `NOT_RUN`, `BLOCKED_TEST_ENV`, `FAST_CI_PASS`, `FULL_CI_PASS` and `BLOCKED_EXTERNAL`.

## 5. Product invariants — never compromise

- **Authorization:** Application commands/queries enforce current `FIRM_WIDE`, `CLIENT`, `ENGAGEMENT`, `GROUP` grants, session freshness and professional-work holds. Never widen sibling engagement/client scope; Angular `can*` flags are presentation only.
- **Immutability:** sealed datasets, approved mappings, posted journals, reviews, issued artifacts and release evidence retain append-only revision/hash lineage. No silent overwrite or self-approval.
- **Transaction safety:** revision/generation fences; appropriate existing lock order; idempotent retries and reconciliation of unknown external outcomes. Fail closed on stale/missing/unsupported evidence or rates.
- **Accounting:** balanced postings, correct money precision/rounding, controlled mapping/adjustment application, no invented balances/FX rates; consolidation does not modify client source data. Pure calculators have no EF, network, clocks or random IDs.
- **Audit:** professional opinions and final sign-offs are decisions by authorized humans, never generated autonomously.
- **M365:** obey `docs/architecture/auditsphere-m365-tenant-administration-permissions.md` and separately approved selected-client-sites exception. Least-privilege per-capability identities, verified grants and exact-resource boundaries; no broad tenant scopes or Entra administrator-role assignment. External effects remain off in local simulations; unverified live gates are `BLOCKED_EXTERNAL`.
- **External-provider boundaries:** Purview and eSignature provider integrations are out of scope. Preserve exact uploaded signed-document evidence, SHA-256 identities, human decisions and release manifests without claiming provider acceptance.

## 6. Prohibitions, approvals, completion

Do not introduce Frappe/ERPNext, a second ERP, React/Python backend, microservices, brokers, Kubernetes, MediatR/Wolverine/MassTransit, AutoMapper, generic repositories/UnitOfWork, event sourcing, ClamAV/antivirus or rate-limit infrastructure without separately approved scope. No incidental npm/NuGet packages. Never log/commit secrets, tokens, financial data or live tenant credentials.

AuditSphere is in active beta. Work directly on `master` in the existing main checkout. Fetch, inspect and safely integrate `origin/master` before editing and pushing. Preserve concurrent work, scope commits by path and serialize shared outputs. Routine implementation has no feature branch, worktree, PR or release approval checkpoint. Never force-push or rewrite history. A direct owner merge instruction authorizes an ordinary merge subject to the actual technical and platform checks. **PR-specific exception:** when the owner explicitly requests a reviewable PR, create that PR and stop before merging or releasing it. For that PR, merge and beta release require the owner to explicitly say **“JUST APPROVE & RELEASE”** or **“Approve and Release”**. This wording authorizes only the identified software PR's beta release; production data, provider effects and professional decisions retain their separate approval boundaries.

An authorized implementation request includes focused verification, committing and pushing the intended completed slice and automatically releasing it to the [enrolled Hostinger beta](infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md#approved-unattended-gbs-beta-policy). An ordinary request to release, deploy, ship, or push and release authorizes the same workflow. Read-only audits, plans and drafting do not authorize any implementation or rollout. An explicit deployment hold takes precedence. Use the trusted automatic run or the canonical repair dispatch. No second release approval is required.

Beta data is disposable only for that exact enrolled database. Use the normal migration path first and a fresh isolated volume only for an evidenced data incompatibility with authorized bootstrap. Backup, restore rehearsal, full CI and a maintenance window are not beta deployment gates. Require trusted exact-source fast checks, immutable images, verified host/project/database identity, migration success and observed healthy runtime with the expected image IDs. Keep separate real production, retained-data, tenant/provider, records, security and professional approval boundaries.

On completion report changed files, behavior, focused verification and results, deferred CI, blockers and assumptions. Update `docs/execution/status.json` and current-slice handoff only with relevant observed evidence. Keep this file aligned with `docs/testing/auditsphere-testing-strategy-definition-of-done-current.md`. Wiki is the canonical operator deployment guide: update an existing page only for a material operator change and with explicit authorization; redact secrets and separate local from live instructions.

## 7. Autonomous completion assignment — standing continuation rule

Scope and execution detail: [`docs/architecture/auditsphere-autonomous-completion-remediation-spec.md`](docs/architecture/auditsphere-autonomous-completion-remediation-spec.md). Run state lives in ignored `.local/autonomous/` and is validated by `scripts/agent/verify-completion-state.py`.

The owner authorizes routine, reversible AuditSphere engineering and verification within the current approved scope without per-task review or repeated permission requests. Apply existing approved decisions, choose the smallest correct implementation, run focused checks, conduct technical review, follow the current allowed Git workflow, and continue to the next ready task.

Monitor the exact automated beta release through healthy, source-verified deployment or a verified runtime-equivalent no-op. A push, passing fast CI, published image or pending deployment is an intermediate state. Repair evidenced recoverable failures, verify the affected cohort and retain the runtime receipt. Run full regression through exact-source release verification in CI/CD and report its actual status. Do not ask the owner whether to repair an evidenced in-scope failure.

Write a short entry for each improvement in the [beta release notes](docs/operations/auditsphere-operations-tracker-beta-release-notes-current.md) as part of the delivery slice. Use the verified run summary and receipt to record each release's observed source, outcome and verification. Fold prior verified entries into the history during regular changes. Keep release notes free of client records and credentials, and avoid receipt-only commits.

Let productive CI and verification checks run without project-defined elapsed-time deadlines or fixed speed targets. Retain platform limits, evidence-based stuck-job detection, bounded cleanup, security controls and all required verification. Measure queue time separately from execution and compare exact-source shard variance and artifact reuse before optimizing.

Continuously review and optimize the CI/CD pipeline in every iteration. Reduce execution time, redundant builds, unnecessary tests, dependency restores and resource consumption. Improve caching, parallelization, reliability and feedback speed. Implement only measurable improvements without compromising test coverage, security, deployment integrity or existing quality gates. Follow AGENTS.md.

For each implementation iteration and release, inspect comparable workflow/job/step timings and the request-to-healthy critical path, including queueing, cache reuse, repeated builds/restores/tests and runner resource signals. Record measured before/after results when comparable; otherwise record the bottleneck, why no safe measurable change was justified, and the remaining opportunity in release evidence without a receipt-only commit.

Use terminal/PowerShell and structured tools first. When insufficient, use the available built-in browser, then available computer-use tools, on the same authorized targets. Tool fallback never bypasses scope, consent, MFA, business review, unknown-outcome recovery or managed platform policy.

Separate implementation, local verification, browser verification, exact-source CI and external/professional acceptance. A human screen-reader review or tenant credential can block its dependent acceptance leaf, not all independent engineering. Never fabricate a real human decision or live-provider pass.

Preserve .NET/Angular/PostgreSQL architecture, financial boundaries, authorization, append-only evidence, exact monetary/revision values and idempotency. Reuse existing tests; focused checks may run locally and full suites remain in CI/CD release verification. No test weakening, silent scope reduction, source-history rewriting or invented completion percentage.

When process/context limits intervene, atomically checkpoint task, diff, exact source, pending requests/CI and next action so the configured supervisor can resume without a new user instruction. Exit as completed only when the applicable completion function passes. If every remaining action needs unavailable external input, record WAITING_EXTERNAL truthfully, preserve resume state and issue one consolidated dependency report instead of repeated approval prompts.
