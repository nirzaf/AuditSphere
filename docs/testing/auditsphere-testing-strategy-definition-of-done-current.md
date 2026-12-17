# AuditSphere testing strategy and Definition of Done

Functional acceptance expectations come from the [Revision 2.3 approved requirements baseline](../requirements/auditsphere-requirements-index-current.md), subject to applicable approved ADRs and explicitly unresolved qualified decisions in the [canonical decision register](../spec/completion-policy-decisions.json). Passing tests establish only the behavior they exercise; they do not approve a pending professional policy or establish live external acceptance.

**Status: CURRENT · Consolidated testing policy**

`AGENTS.md` controls test selection, safety, and the local/CI boundary. This document combines the strategy, E2E guidance, and test-catalog navigation. Local development runs focused cohorts only; complete .NET, Angular, Playwright/PostgreSQL, and supporting release-contract suites run in the nightly/manual exact-source release-verification workflow. Real-user beta acceptance and professional approvals remain separate evidence.

The [historical CI optimization review at revision `0400e2fe`](https://github.com/nirzaf/AuditSphere/blob/0400e2fe11f500dd4ffe0579986c4064c05398ff/docs/auditsphere-ci-optimization-report.md) records its exact source, workflow decisions and run evidence. It proposed no workflow change or measured speedup; its observations do not qualify a later source revision.

## Verification tiers

1. **Local checks:** select the smallest existing named test for routine development and add a minimal regression case when needed. Do not run complete suites locally; use exact-source release verification for full regression evidence.
2. **Browser checks:** for a user-visible change, prefer the repository-pinned Microsoft Playwright CLI to exercise the affected local/synthetic workflow, inspect visible results, responsive layout, console and network errors, and persistence/authorization where observable. Reuse a named ephemeral session and active app servers, use bounded semantic waits, and check 320 CSS px and 640 CSS px reflow. State exactly what was and was not exercised.
3. **CI/CD:** `.github/workflows/ci.yml` runs fast build, lint, contract/model-drift, publication, static and documentation checks without complete suites. `.github/workflows/release-verification.yml` runs complete Domain coverage through verified collection shards and unfiltered Angular suites, complete API coverage through verified process-isolated shards, every Playwright/PostgreSQL browser shard, release contracts and exact-source evidence reconciliation. The protected release workflow requires successful exact-source release-verification evidence. Report fast and full results separately.
4. **External/professional acceptance:** tenant consent, provider behavior, human audit/accounting decisions, accessibility acceptance, and deployment are separate evidence leaves. Tests and green CI do not supply them.

Pin third-party actions and checkout to full commit SHAs. Prefer native Node 24 actions on GitHub-hosted runners and preserve existing checkout options when updating pins. Pass workflow inputs and upstream step outputs through environment variables before using them as quoted shell arguments.

For ordinary implementation, push the finished slice directly to `master` and follow the [automatic beta rollout](../../infra/hostinger-acceptance/auditsphere-deployment-hostinger-acceptance-current.md#approved-unattended-gbs-beta-policy) through exact image and health verification. A hold prevents deployment. Beta uses trusted exact-source fast CI, immutable image provenance and existing smoke/readiness checks; the full-regression status is recorded separately. Run complete suites through scheduled/manual release verification and for owner-designated high-risk changes, without adding a second full-suite certification gate to each low-risk beta iteration. Real-user acceptance runs on beta. Production/retained-data releases keep their protected approvals and recovery requirements.

Routine fast CI does not run full regression suites. It retains source classification, builds, lint, OpenAPI/EF checks, publication, security/static validation and deployment readiness. Run affected named access, accounting, API, browser and database cohorts locally; release verification retains the complete suites.

Root `AGENTS.md` guidance and eligible documentation changes use the documentation checks. The beta lane verifies a runtime-equivalent no-op when the deployed inputs match.

For release checks, use the completed fast build for the same commit when its outputs are still available. Exact-source build verification checks artifact provenance and falls back to a clean Release build when reuse is unavailable. Starting workflows in parallel can repeat compilation. Production release requires successful full-suite evidence for the exact candidate SHA.

For a failed local or CI test, retain its command output and TRX, fix the cause, and rerun only the affected cohort. Full verification artifacts bind all results to the exact source SHA.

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

For focused Codex browser checks, install the pinned `@playwright/cli` package from `tools/auditsphere-browser/` with Bun and install its agent skill into `.agents/skills/`. The CLI is preferred for interactive browser testing and debugging; it complements targeted local checks and the .NET Playwright regression suite in full CI. CI verifies the locked CLI package and skill installation.

The archive handoff journey waits for the deferred planning read to finish before following either engagement link, then verifies the exact handoff URL and archive ID. The variance recovery journey captures the exact receipt response before delivering it to the browser and still verifies the refreshed period, persisted receipt, and absence of a duplicate write.

For offboarding and reconciliation, verify the UI decoder matches the server contract, unknown evidence stays unknown, fee authority is client-scoped, amounts and invoice identity remain exact, bounded previews disclose omitted findings and link to the source workspace, and the digest changes when any included source fact changes. Existing closeout receipts must remain replayable by their exact request identity while stale new requests fail closed.

## Result vocabulary

Full release verification distributes the complete API inventory across three isolated
PostgreSQL runners. Each runner executes its assigned fresh-process shards serially.
The aggregate requires all three matching source-bound manifests, warmup evidence
and exact test results. This changes runner scheduling only.

- `NOT_RUN`: no relevant execution was observed.
- `BLOCKED_TEST_ENV`: an applicable test could not start because its approved test environment was unavailable; assertions did not run.
- `FAST_CI_PASS`: the required non-test build and contract workflow succeeded on the exact recorded commit.
- `FULL_CI_PASS`: every required release-verification cohort and aggregate passed on one immutable SHA.
- `BLOCKED_EXTERNAL`: a dependent acceptance requires unavailable tenant, provider, professional, human, or operator evidence.
- `FAIL`: an observed check failed and remains unresolved; identify the exact step and evidence.

Every report names the source SHA, exact command or workflow, result, and deferred checks. Never claim browser verification without an actual browser session or claim production readiness from a compile, focused test, or static trace.


### Domain release verification

The complete Domain inventory runs on four isolated PostgreSQL runners. The
existing four-thread collection limit remains in effect within each runner.
Collections stay together, including nonparallel collections. Assignment uses
measured class durations from run 49945228494 and falls back to the measured
median for new classes. Distinct test IDs remain authoritative when theory
display names are truncated. The aggregate requires matching source, run,
assembly and result digests, complete passing TRX and runner events. Missing
or failed shards block release evidence. Reprofile from a successful complete
run when the workload changes materially.


Browser release verification uses eight isolated PostgreSQL/browser runners,
with complete collection assignment and exact result reconciliation. The
duration profile is measured from complete run 49958900999. Additional runners
reduce the expected critical path at the cost of startup overhead; compare
actual job durations and total runner minutes after verification.


Full verification waits up to 90 minutes for an active trusted exact-source
fast-CI producer before starting its existing clean-build fallback. This
avoids competing cold builds during a bounded runner retry. Artifact integrity
and provenance checks still apply, and unavailable or rejected outputs use
the clean fallback.
The observer allows a short grace period for the separately authorized retry
of a confirmed runner disconnect. Deterministic failures and missing evidence
take the existing clean fallback. The observer never requests a retry.
