# AuditSphere testing strategy and Definition of Done

Functional acceptance expectations come from the [Revision 2.3 approved requirements baseline](../requirements/auditsphere-requirements-index-current.md), subject to applicable approved ADRs and explicitly unresolved qualified decisions in the [canonical decision register](../spec/completion-policy-decisions.json). Passing tests establish only the behavior they exercise; they do not approve a pending professional policy or establish live external acceptance.

**Status: CURRENT · Consolidated testing policy**

`AGENTS.md` controls test selection, safety, and the local/CI boundary. This document combines the strategy, E2E guidance, and test-catalog navigation. All automated test cases run locally; no CI/CD workflow executes cases. Real-user beta acceptance and professional approvals remain separate evidence.

The [historical CI optimization review at revision `0400e2fe`](https://github.com/nirzaf/AuditSphere/blob/0400e2fe11f500dd4ffe0579986c4064c05398ff/docs/auditsphere-ci-optimization-report.md) records its exact source, workflow decisions and run evidence. It proposed no workflow change or measured speedup; its observations do not qualify a later source revision.

## Verification tiers

1. **Local checks:** select the smallest existing named test for routine development and add a minimal regression case when needed. Run complete .NET, Angular, Playwright, Python and PowerShell suites locally when performing full regression verification.
2. **Browser checks:** for a user-visible change, prefer the repository-pinned Microsoft Playwright CLI to exercise the affected local/synthetic workflow, inspect visible results, responsive layout, console and network errors, and persistence/authorization where observable. Reuse a named ephemeral session and active app servers, use bounded semantic waits, and check 320 CSS px and 640 CSS px reflow. State exactly what was and was not exercised.
3. **CI/CD:** `.github/workflows/ci.yml` runs builds, linting, static checks, contract/model drift validation, publication and documentation checks. `.github/workflows/release-verification.yml` repeats exact-source build, lint, contract, model-drift, documentation and publication checks. Neither workflow executes test cases. The complete regression suite is executed locally and recorded against its exact source SHA; GitHub Actions status is reported separately as `FAST_CI_PASS`.
4. **External/professional acceptance:** tenant consent, provider behavior, human audit/accounting decisions, accessibility acceptance, and deployment are separate evidence leaves. Tests and green CI do not supply them.

Pin third-party actions and checkout to full commit SHAs. Prefer native Node 24 actions on GitHub-hosted runners and preserve existing checkout options when updating pins. Pass workflow inputs and upstream step outputs through environment variables before using them as quoted shell arguments.

For ordinary implementation, push the finished slice directly to `master` and follow the [automatic beta rollout](../../infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md#approved-unattended-gbs-beta-policy) through exact image and health verification. A hold prevents deployment. Build, contract, readiness and runtime gates remain required. Full tests run locally and real-user acceptance runs on beta. Production/retained-data releases keep protected approvals, local-suite evidence review and recovery requirements.

CI/CD no longer executes focused or complete application, script, browser or offline-unit test cases. It retains source classification, builds, lint, OpenAPI/EF checks, publication, security/static validation and deployment readiness. Run the affected access, accounting, API, browser and database cohorts locally.

Root `AGENTS.md` guidance and eligible documentation changes use the documentation checks. The beta lane verifies a runtime-equivalent no-op when the deployed inputs match.

For release checks, use the completed fast build for the same commit when its outputs are still available. Exact-source build verification checks artifact provenance and falls back to a clean Release build when reuse is unavailable. Starting workflows in parallel can repeat compilation. The production dispatch records the local full-suite report reference and digest for protected human review.

For a failed local test, retain its command output and TRX, fix the cause, and rerun the affected cohort locally. Workflow artifacts retain build and contract diagnostics, not test results.

## Risk-based coverage

| Change risk | Minimum evidence |
|---|---|
| Domain/calculation | Existing focused test plus requirement-derived boundary cases; no database, clock, network, or randomness in pure calculators |
| Angular decoder or interaction | One affected `.spec.ts`; production build when template or compilation risk warrants it |
| API, persistence, or transaction | Focused API/Domain test against the dedicated local `auditsphere_tests` database; never development or production data |
| Authorization, scope, or session | Positive and negative cases for exact firm/client/engagement/group scope, revocation, stale session, and direct endpoint access as relevant |
| Immutable evidence, money, concurrency, or migration | Focused source-immutability, exact-value/revision, replay, race, and migration checks for the changed invariant |
| API contract | `bash scripts/contracts/verify-openapi.sh`; update the checked-in contract only from the owning API source |
| Documentation | `git diff --check`, Markdown health, filename, narrative, and any specific manifest validator affected by the edit |

Use `./scripts/agent-check --list` to find an existing bounded capability packet. Prefer an existing test file and exact `--filter`/Angular `--include` selection. Restore dependencies only for a fresh environment or changed lock/toolchain. Do not use stale `--no-build` outputs.

## E2E and browser workflow design

E2E journeys should exercise observable user outcomes at a supported boundary with isolated PostgreSQL data, exact source identity, and cleanup. Assertions cover the workflow's original security, scope, persistence, and professional boundary checks. Do not replace a meaningful failure with a weaker selector or status assertion; correct the test only when evidence shows the observed UI contract or timing changed, and retain the unique invariants.

All Playwright journeys use the installed Google Chrome channel (`E2E_BROWSER=chrome`; unset also defaults to Chrome). Other browser engines are rejected by the shared launcher and browser preflight; Edge is neither installed nor used.

For focused Codex browser checks, install the pinned `@playwright/cli` package from `tools/auditsphere-browser/` with Bun and install its agent skill into `.agents/skills/`. The CLI is preferred for interactive browser testing and debugging; it complements locally executed Angular specs and .NET Playwright regression suites. CI verifies only the locked CLI package and skill installation.

The archive handoff journey waits for the deferred planning read to finish before following either engagement link, then verifies the exact handoff URL and archive ID. The variance recovery journey captures the exact receipt response before delivering it to the browser and still verifies the refreshed period, persisted receipt, and absence of a duplicate write.

For offboarding and reconciliation, verify the UI decoder matches the server contract, unknown evidence stays unknown, fee authority is client-scoped, amounts and invoice identity remain exact, bounded previews disclose omitted findings and link to the source workspace, and the digest changes when any included source fact changes. Existing closeout receipts must remain replayable by their exact request identity while stale new requests fail closed.

## Result vocabulary

- `NOT_RUN`: no relevant execution was observed.
- `BLOCKED_TEST_ENV`: an applicable test could not start because its approved test environment was unavailable; assertions did not run.
- `LOCAL_FULL_SUITE_PASS`: all required local .NET, Angular and Playwright suites passed on the recorded source SHA.
- `FAST_CI_PASS`: the required non-test build and contract workflow succeeded on the exact recorded commit.
- `BLOCKED_EXTERNAL`: a dependent acceptance requires unavailable tenant, provider, professional, human, or operator evidence.
- `FAIL`: an observed check failed and remains unresolved; identify the exact step and evidence.

Every report names the source SHA, exact command or workflow, result, and deferred checks. Never claim browser verification without an actual browser session or claim production readiness from a compile, focused test, or static trace.
