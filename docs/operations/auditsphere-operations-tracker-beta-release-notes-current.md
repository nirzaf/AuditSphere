# AuditSphere beta release notes

## CI scheduling and verification — 2026-12-17

- [Beta](https://github.com/nirzaf/AuditSphere/actions/runs/50040649090) deployed `14b72c93` with migrations, image identity and readiness passing. Authenticated smoke was not run. [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/50037293662) and [full verification](https://github.com/nirzaf/AuditSphere/actions/runs/50037291690) passed all 3,035 .NET and browser cases.
- Six API runners reduced this sample's full run from 61m16s to 56m32s, with higher aggregate API job time and more shard variance. The manifest handoff was removed in `2298fc0d`. The follow-up removes fixed execution deadlines from productive CI checks while retaining platform limits, stuck-session detection and exact-result gates. Its exact-source outcome remains pending.

[Beta](https://github.com/nirzaf/AuditSphere/actions/runs/49917174910) deployed 73257e26 with migration, image identity and health verified in 253s from request. [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/49911314393) passed 3,035 cases. Authenticated smoke was not run.

## CI scheduling and beta — 2026-12-16

[Beta](https://github.com/nirzaf/AuditSphere/actions/runs/49885578108) deployed 341eb585 with migration, image identity and health passing. Authenticated smoke was not run. [Full verification](https://github.com/nirzaf/AuditSphere/actions/runs/49881332865) passed all 3,035 .NET and browser cases. API verification now uses three isolated runners.

This record starts with the December 2026 sidebar rollout. It covers the enrolled Hostinger beta at [AuditSphere](https://audit.steaudit.com/app).

## CI recovery and beta release — 2026-12-16

- [Beta](https://github.com/nirzaf/AuditSphere/actions/runs/49771228174) deployed `17325eeb` with the expected migration and image identities. Internal and HTTPS health passed in 258 seconds. Sign-in redirected and anonymous workspace access was denied. Authenticated smoke was not run.
- [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/49767612673) and [full regression](https://github.com/nirzaf/AuditSphere/actions/runs/49771397174) passed. The new workflow retries a confirmed master runner disconnect once. A compiler telemetry update records host-wide Roslyn RSS for future diagnosis.

## Regression fixture and keyboard repair — 2026-12-16

- The variance test now attaches required synthetic PDFs to the exact opportunity; the workpaper browser test waits for confirmation to be enabled before tabbing. Focused API and browser checks passed locally. No product behavior changed.
- [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/49712663805) passed on `785f442e` after a runner disconnect. [Beta](https://github.com/nirzaf/AuditSphere/actions/runs/49723789721) verified a runtime-equivalent no-op at `433671ac`, with readiness and image identity passing; authenticated smoke was not run. [Full verification](https://github.com/nirzaf/AuditSphere/actions/runs/49723886569) had two failed test groups; the new repairs await exact-source verification.

## Previous full-regression failure repair — 2026-12-16

- Corrected the PostgreSQL migration refusal test to assert the direct SQLSTATE `55000` exception emitted by the existing safety guard. The rollback refusal and retained-row checks remain intact.
- Made the workpaper discard browser journey wait for its exact asynchronous API response before checking the success UI, with the expected HTTP status asserted and all lifecycle/data checks retained. This changes test synchronization only.
- The two focused checks passed locally: API 1/1; Playwright 1/1 in two consecutive runs. Exact-source Fast CI, complete regression and the new Hostinger runtime-equivalent receipt are pending for this test-only candidate.

## Regression fixture stabilization and beta rollout — 2026-12-15

- Historical migration replay now uses bounded EF service-provider batches in the PostgreSQL test fixture; the firm-books browser journey waits for its asynchronously loaded row. The change retains the full test inventory and assertions and does not alter product behavior. Exact-source Fast CI passed in [run 49637966851](https://github.com/nirzaf/AuditSphere/actions/runs/49637966851); complete release verification [49644844172](https://github.com/nirzaf/AuditSphere/actions/runs/49644844172) was still running when the beta deployed.
- Beta run [49644740625](https://github.com/nirzaf/AuditSphere/actions/runs/49644740625) deployed `433671ac1c75954eae3d2bdac0cfd3413705529a`. Its receipt confirms the hold was false, the current acceptance evidence migration applied, no database reset, exact API/worker/migration image identities and healthy HTTPS readiness. Host rollout took 127 seconds; request-to-healthy took 281 seconds. Sign-in redirect and anonymous API denial were checked; authenticated smoke was not run.

## CI lanes and beta hold status correction — 2026-12-14 (superseded by the rollout above)

- The API test runner candidate treats the 3 GiB process-tree RSS value as a warning threshold for test shards and retains high-water/process detail, while preserving complete test assignment/results, timeouts, cleanup, the separate hard-capped database-template warmup and the 2.5 GiB .NET GC heap setting. Local protocol checks pass (15/15 runner and 11/11 release evidence); exact-source Actions verification is pending. Predecessor run [49346048831](https://github.com/nirzaf/AuditSphere/actions/runs/49346048831) used the older kill policy and failed both API groups at 3,255,201,792 and 3,235,164,160 bytes. E2E shard 1/4 also had a separate firm-books assertion failure; the other browser shards passed. These are not verification of this candidate. No beta release occurred; `AUDITSPHERE_BETA_HOLD=true` remains.
- Routine fast CI remains limited to builds, affected checks and critical safeguards. Full .NET, Angular and Playwright/PostgreSQL regression remains in scheduled/manual exact-source release verification and owner-designated high-risk changes. The beta lane records full-regression status separately and does not add a second full-suite gate to each low-risk iteration.
- Hostinger run [49308322765](https://github.com/nirzaf/AuditSphere/actions/runs/49308322765) on `7ed9ed401bbe08efb738f85373bb9bba2abd143a` built and published images while the environment-scoped `AUDITSPHERE_BETA_HOLD` was `true`. The deploy helper exited successfully before SSH, but the environment job created deployment `8538030138` with status `success`; the beta was not updated. This was a workflow status error, not a deployment.
- The candidate adds a `deployment: false` environment hold gate before image builds, skips image publication and the deployment job while held, and makes the transport-only check create no deployment record. The rollout helper fails closed if invoked while held. Exact-source fast CI [49314137721](https://github.com/nirzaf/AuditSphere/actions/runs/49314137721) passed on `778d35cf8f318310011c38a6ee0c2f37b3d88a49`; held run [49318745595](https://github.com/nirzaf/AuditSphere/actions/runs/49318745595) created no deployment object. Three focused API cases for the current repair passed locally under the unchanged 3 GiB process-tree cap. Exact-source verification of this repair is pending. `AUDITSPHERE_BETA_HOLD=true`; no deployment occurred.

## .NET 11 dependency modernization (PR #63)

- The candidate pins .NET SDK/runtime 11.0.101/11.0.1, EF Core and dotnet-ef 11.0.1, Npgsql 11.0.0, and compatible ASP.NET Core, Microsoft.Extensions, identity, cryptography and Serilog packages. EF Core interpolated SQL call sites use the EF 11 APIs with the same SQL and arguments. Locked restore, tool restore, vulnerability scan (no vulnerable packages in ten projects), Release build of the OpenAPI emitter and referenced API projects, 14/14 focused Domain tests, EF migration-model check, OpenAPI verification, and BuildKit checks for the API, worker, and migrations Dockerfiles passed locally. The focused `CompletionContractTraceTests` run had 17 passing tests and two PostgreSQL-dependent failures because `127.0.0.1:5433` refused the connection; those two cases remain environment-blocked, not verified. The separate OpenAPI contract verification passed. Full database-backed suites and full image builds were not run locally; Dockerfile checks do not establish image-build success.
- Exact-source fast CI for code commit [`188a013`](https://github.com/nirzaf/AuditSphere/commit/188a013af3379550e1b4151edbdcba9c6c6ae029) passed in [run 48489745025](https://github.com/nirzaf/AuditSphere/actions/runs/48489745025). Observed wall time was 22m37s; .NET Release took 17m56s, Angular 4m20s, and Docs Health 2m8s. The .NET build step took 15m58s after a 13s restore. The parallel .NET Release outputs job was skipped as expected for a pull request; no release images or deployment were produced by this run.
- CI acceleration assessment: compilation is the measured critical-path bottleneck. The .NET job consumes the Angular bundle for its publication check, so splitting that job to run earlier would require redesigning the artifact/publication dependency. The current run restored once and reused the exact pinned SDK/cache; this dependency-only change provides no evidence for safely reducing compilation or changing resource limits. No pipeline optimization was justified. The PR is not merged or deployed; local database-dependent verification and full image builds remain unverified.

- Full hosted verification of the earlier PR head caught provider assertion mismatches and two API shard memory stops. The candidate checks exact PostgreSQL refusal types, SQLSTATE and guard messages, and isolates the affected complete fixture collections without changing the 3 GiB budget or omitting cases. Fresh full verification is required before merge.

## CI restore and documentation repair (2026-12-10)

- Pin the serviced .NET SDK/runtime and a patched cryptography dependency; retain locked restore and the NuGet audit. Correct two stale documentation links and align the Markdown filename guard with the existing release-runbook exception. No schema or approved requirements change.

## Revision 2.3 requirements baseline (documentation-only)

- Revision 2.3 is now the approved functional requirements baseline, with applicable approved ADRs retaining scoped precedence and qualified professional decisions remaining pending in the canonical register. This update changes documentation and task-board guidance only; it does not change application behavior, beta data, provider configuration, or production state. No software deployment or runtime receipt is associated with this governance update.

## Beta capacity refusal diagnostics (unreleased)

- The CI wrapper identifies the exact existing beta capacity refusal and points to the [release runbook](../release-runbook.md). It preserves the original failure status, under-lock disk guard, transport retry rules and receipt requirements. No rollout or host change is part of this candidate. The prior symptom is documented in [image run 47604139170](https://github.com/nirzaf/AuditSphere/actions/runs/47604139170).

## Sales credit-note review response shape

- Independent sales credit-note review now receives the exact journal revision string and camelCase manifest required by the UI decoder. Maker/reviewer separation and the submitted manifest remain unchanged. Focused Domain and browser journey regressions pass.

## Bundle readiness authorization fence

- Bundle responses now recheck engagement authority after readiness reads. The focused revocation regression passed on the preceding local master commit.

## CI critical-path assessment

- Exact full-verification run [48327761959](https://github.com/nirzaf/AuditSphere/actions/runs/48327761959) took 4,308 seconds from resolver start to terminal gate. Its four browser shard jobs took 1,428, 1,583, 1,682 and 2,391 seconds; the count-based partitioner assigned tests by xUnit collection size, and the slowest shard was 963 seconds slower than the fastest. No coverage gate or shard algorithm changed in that correctness slice. The subsequent duration-weighted evaluation is recorded below.
- A replay using the passing TRX artifacts from full-verification run [47680537200](https://github.com/nirzaf/AuditSphere/actions/runs/47680537200) kept all 357 tests and 156 xUnit collections intact across the same four shards. Recorded per-test execution totals rebalance from 6,245.4 / 5,216.7 / 5,468.5 / 5,097.5 to 5,518.7 / 5,501.3 / 5,508.6 / 5,499.5 seconds; the maximum accumulated test time is 11.6% lower in this replay. The source-bound class timing profile and deterministic longest-processing-time assignment are covered by 5/5 focused tests. This is test-time replay evidence, not a wall-clock savings claim; exact-source full verification must measure the live effect. Runner count, test inventory, collection boundaries and gates are unchanged.
- Exact-source full verification [48443691988](https://github.com/nirzaf/AuditSphere/actions/runs/48443691988) passed all 3,011 tests: 2,166 Domain, 488 API and 357 E2E. The four E2E jobs took 25:24, 26:35, 36:37 and 37:09; the API critical-path job took 38:59, and the full run took 43:10. Current TRX durations show the stale weighted profile assigned a maximum 8,371 accumulated test-seconds; replaying the count-based partition on the same results yields 7,095 seconds. The profile is refreshed from this successful run’s 156 classes. Replaying that profile yields a maximum 6,847.7 seconds (18.2% below the stale-profile assignment, 3.5% below count-based). This is test-time replay evidence only; the next exact-source full run must establish the wall-clock effect. The API suite remains the longest measured stage.

## WU-015 protected-read authorization fences — local verification

- Five local commits (`ebd78757`, `cb4c7dff`, `1b2c6d1e`, `d11e3832`, `ff3759fc`) add final current-scope checks to manager review summary, materiality source/context, confirmation register, risk routing and audit planning summary reads. Six synthetic revocation-race cases verify that a revoked grant returns `ScopeDenied` with no projection; authorized summary, multi-period, confirmation API and opening-balance paths also passed focused tests. No API schema or database migration changed.
- Focused Domain checks passed 9/9 across the changed read boundaries and their positive paths; the confirmation lifecycle API test passed 1/1. `git show --check` passed on the five commits. Release status is `LOCAL_ONLY` at `ff3759fce35924f06f691e7db3049a898b42201e`; no beta workflow, deployment receipt or live runtime verification is associated with this source.

## .NET Release runner diagnostics

- The fast CI Release-output job separates locked dependency restore from compilation and retains fixed-field resource samples plus compiler timing output when compilation fails while its runner remains available. The current sampler suite passed 7/7, `actionlint` passed, and its environment-secret sentinel was absent from serialized output. This is diagnostic coverage, not a proven prevention for runner disconnection. In run [47852291363](https://github.com/nirzaf/AuditSphere/actions/runs/47852291363), attempts 1 and 2 ended with GitHub's generic lost-communication annotation after 61m01s and 60m00s; attempt 3 succeeded in 35m35s. The annotation lists termination, resource starvation and network blocking as possible causes; it does not identify which occurred. Exact-source run [48085450932](https://github.com/nirzaf/AuditSphere/actions/runs/48085450932) passed at `c0ba34c8`; its Release outputs job took 35m56s (compile step 35m03s), and the failure-only diagnostic artifact step was skipped on success. The successful run validates the current workflow path, not the artifact upload after a failed compile. A disconnected runner cannot upload its local artifact, and no root cause is established.
- Exact-source run [48102142420](https://github.com/nirzaf/AuditSphere/actions/runs/48102142420) was for `36b6f127` (the GitHub run metadata did not match the `0761c1a4` SHA cited in the handoff). Its .NET Release outputs job passed in 38m04s; compile took 37m19s. MSBuild attributed 2,044,642 ms to `AuditSphereOps.Infrastructure` and 2,230,733 ms to `Csc`. Across 38 runner samples, minimum host `MemAvailable` was 19,744 KiB and minimum `SwapFree` was 13,895,384 KiB; host OOM-kill and cgroup CPU-throttle deltas were zero, while cgroup memory counters were unavailable. The NuGet cache hit, locked restore ran once, compilation used `--no-restore`, and publication reused the build with `--no-build`. No safe measurable acceleration was justified from this run; increasing build parallelism or adding compiled-output caching needs a separate controlled correctness and resource experiment. The compile succeeded, so the failure-only diagnostics artifact was skipped; the data does not establish why earlier hosted runners disconnected.

## UI-spec CI scope optimization

- Exact-source fast CI [48112479131](https://github.com/nirzaf/AuditSphere/actions/runs/48112479131) on `eb2cf74778b7f2f9ce8f4cd8cba3b0fc0a5631c3` passed Angular in 3m09s and Docs, MCP and M365 safety checks. Its .NET Release outputs job failed after 61m02s; locked restore took 5s and the compile step ran for 60m26s before GitHub reported that the hosted runner lost communication. The runner did not complete the compile step or upload its diagnostic artifact, so no compiler error, resource cause or runner-side termination detail is available. Automatic Hostinger run [48124843115](https://github.com/nirzaf/AuditSphere/actions/runs/48124843115) was skipped after the fast-CI failure; no deployment occurred for this candidate.
- This measured waste came from a UI `*.spec.ts` fixture and documentation being classified as application paths. The classifier now recognizes only `src/AuditSphereOps.Ui/src/app/**/*.spec.ts` (plus already-allowlisted documentation) as `ui-tests-only`: the complete Angular lint, production build and spec suite remain required, while unrelated .NET compilation and its dependent fast checks are skipped. Production UI, release/workflow tooling, mixed or special verification paths, and any unknown/malformed diff continue to fail closed to the full path. The beta runtime fingerprint excludes these test-only files so the existing exact-source probe can verify an unchanged runtime without rebuilding images; exact-source CI, current-master checks and live health remain required.
- Focused local verification passed: change-scope tests 26/26, beta-release tests 30/30, `actionlint .github/workflows/ci.yml`, Python compilation and `git diff --check`. The optimization is prepared for exact-source CI and beta verification; no runtime savings are claimed until an eligible follow-up run records the skipped .NET stage and no-op receipt.

## Operations recovery receipt digest integrity

- The operations recovery decoder now retains the server-projected SHA-256 `requestDigest` and rejects a receipt if that immutable request identity changes between reviewed before/after snapshots. Focused Angular coverage rejects malformed and changed digests; the focused WU-003 API cohort checks exact decoder/OpenAPI property parity. This changes no API, persistence, authorization, or recovery command. Local verification passed: Angular spec 8/8, WU-003 API cohort 19/19 with all tests executed, scoped production lint, OpenAPI drift check and `git diff --check`. Implementation commit [05580758](https://github.com/nirzaf/AuditSphere/commit/05580758488fe90d647654e8f3246b09b77425a9); exact-candidate CI and beta receipt are pending.
- The first exact-candidate fast-CI run [48102142420](https://github.com/nirzaf/AuditSphere/actions/runs/48102142420) failed Angular because existing `operations-command-state.spec.ts` fixtures omitted the newly required digest; the .NET Release outputs passed, while the Hostinger workflow [48110141821](https://github.com/nirzaf/AuditSphere/actions/runs/48110141821) was skipped, so this candidate did not deploy. Local commit `9bed3d3e` adds `requestDigest` to the shared fixture, and the focused state-machine spec passed 23/23 without changing assertions. No CI rerun was started for that corrected commit in this task.

## Annual renewal handoff contract traceability

- The renewal dashboard’s “Prepare next period” path now has explicit OpenAPI route and shape checks from the source-period link through annual preparation, preview, reviewed creation and request-hash receipt recovery. Five response decoders and the request/field shapes are compared with emitted schemas. The focused WU-003 cohort passed 15/15, the isolated Manager/RelationshipManager browser journey passed 2/2 (including foreign-source denial), and the OpenAPI drift check reported current. This is contract-test and documentation coverage only; application behavior is unchanged.

## Renewal workspace access-denied state

- When the server denies annual-renewal access, the workspace now removes its search/status filter form while retaining the explicit access explanation. Normal, loading and retryable states keep their filters. Authorization and API behavior are unchanged. The focused Portfolio workspace spec passed 22/22 and the renewal template lint passed; the exact-source beta workflow receipt records the rollout outcome.

## Optional FSLI attribution for manual workflow tasks

- Manual workflow task creation can optionally select an FSLI destination from the exact engagement's latest approved mapping. The request retains that mapping identity for safe retry, and the server revalidates it at task creation; the mapping read is on demand, and task creation remains available without attribution. Focused Angular tests (33), the isolated API regression (1), production UI build, scoped lint and generated OpenAPI verification passed. The automatic exact-source beta workflow will record deployment/health evidence; no financial or professional decision was made.

## Workspace search readability

- Global search text, label and caret remain legible on the navy shell; the results panel now aligns to the field's inline start so it stays in view at the tested 1094px desktop viewport. Search routes, authorization and API behavior are unchanged.

## API regression shard resource isolation

- Exact full-verification run [47810473057](https://github.com/nirzaf/AuditSphere/actions/runs/47810473057) reached API shard 026's enforced 3 GiB process-group limit while co-locating `AdjustmentPlanCommandApiTests`, `CompletionPortfolioProjectionTests` and `PbcHttpTests`; other API shards and all Domain, Angular and Playwright shards passed. Local focused runs passed `PbcHttpTests` 12/12 at 1.42 GB peak resident memory and the other two classes 7/7 together at 2.91 GB. The shard planner now gives `PbcHttpTests` its own process while preserving every test and the existing two-runner layout. No application/API behavior or database schema changed. Exact-source CI and beta verification determine whether the resource fix resolves the runner failure.

## WU-015 consolidation revocation lock-race coverage

- Added `ExternalComponentPacks_PageEveryLineAndSerializeConcurrentReviewWithRetainedLineage` to the focused WU-015 API cohort. Its synthetic integration scenario revokes a reviewer grant while reconciliation is waiting on the firm safety lock, then verifies refusal and no reconciliation or journal side effects. The exact filtered test passed 1/1 and the TRX verifier confirmed it executed. Fast CI [47843286420](https://github.com/nirzaf/AuditSphere/actions/runs/47843286420) passed for `3d89e1098ac291117390b3fb07f223c0f7447c4f`; the automatic Hostinger run [47850351842](https://github.com/nirzaf/AuditSphere/actions/runs/47850351842) recorded `VERIFIED_NO_OP`. Runtime inputs were unchanged: requested source was `3d89e109…`, deployed source remained `450b8ca9618778e1af35594b736365331800d7d1`, and the enrolled target `https://audit.steaudit.com` / Compose project `auditsphere-gbs-beta` passed image identity, internal health, HTTPS readiness and applied migration checks with `betaReset=false`. Request-to-healthy was 47s; image publication was skipped and Cloudflare setup cache hit. The receipt marks authenticated smoke and full verification `NOT_RUN`; a separate built-in-browser reload restored the authorized session and rendered the Analytics workspace. CI took 35m04s overall: .NET Release outputs 32m21s, final .NET gate 1m52s, and Angular 4m18s in parallel. The .NET build was the bottleneck. No safe CI edit was made during this test/docs-only release because the shared CI workflow already had concurrent local edits; no speedup is claimed. Runtime, API and schema behavior are unchanged.

## WU-015 cross-firm approval cohort

- Added `ConsolidationJournalApproval_ReservesEachMatchOnceAndRollsBackConflictingMultiMatch` to the focused WU-015 API cohort. The synthetic case checks wrong-group and wrong-firm denial without exposing the match ID, then confirms the authorized reviewer path. The focused test passed 1/1 and its TRX was validated. Runtime, API and schema behavior are unchanged; exact-source fast CI and automatic beta verification are pending.

## Deadline-centre response-shape coverage

- Added a regression for the deadline centre's task and approval cards: each verifies its exact eight-field UI projection is a subset of the emitted `WorkflowTaskQueueRow` or `ProcedureReviewInboxRow` contract. This preserves intentional partial rendering while catching drift. The focused WU-003 API cohort passed 12/12, the TRX verifier confirmed all tests executed, and OpenAPI regeneration reported current. No runtime behavior or database schema changed; the broader screen/action decoder crosswalk remains open.
- Exact-source fast CI [47781132039](https://github.com/nirzaf/AuditSphere/actions/runs/47781132039) passed for `52a294956134eae6de3177b9d1b47db3f5547eab`. The automatic beta run [47787033101](https://github.com/nirzaf/AuditSphere/actions/runs/47787033101) recorded `VERIFIED_NO_OP`: the request changed only contract tests and documentation, so the runtime-equivalent deployed source stayed at `450b8ca9618778e1af35594b736365331800d7d1`. The enrolled target and Compose project matched; image identity, internal health, HTTPS readiness and migration state passed; migration `20261202071747_EngagementCommunicationRegister` was already applied and `betaReset=false`. Request-to-healthy was 56s; exact-source image builds were skipped and the Cloudflare tunnel setup cache hit. The receipt marks authenticated smoke and full regression `NOT_RUN`; a separate read-only built-in-browser check loaded the tracker and showed the current authorized empty result. Fast CI took 37m37s (the Release outputs job 35m30s), versus 48m37s (45m45s) in the immediately previous run. This unpaired run-to-run decrease is not attributed to an optimization; the .NET output build remains the bottleneck and no safe in-scope workflow change was justified for this test/docs-only slice.

## PBC inbox OpenAPI decoder parity

- The WU-003 decoder-shape test now compares the PBC inbox envelope, request, upload intent, timeline, acceptance evidence and participant projections with their six emitted OpenAPI schemas. The focused `PracticeManagementResponseDecoderPropertySets_MatchEmittedOpenApi` test passed 1/1. Runtime behavior, API schemas and database state are unchanged; the complete action/decoder crosswalk remains open.
- Exact-source CI [47788900931](https://github.com/nirzaf/AuditSphere/actions/runs/47788900931) passed for `9e608b4f67072265b3a05a530630efac324f0c3b`. Beta run [47796025771](https://github.com/nirzaf/AuditSphere/actions/runs/47796025771) recorded `VERIFIED_NO_OP` because the candidate changed tests and release notes only; deployed runtime SHA remained `450b8ca9618778e1af35594b736365331800d7d1`. The enrolled Hostinger target and Compose project matched; image identity, internal health, HTTPS readiness and applied migration passed with `betaReset=false`. Exact-source image builds were skipped and the Cloudflare tunnel setup cache hit. Request-to-healthy was 40s. Full regression and receipt authenticated smoke were `NOT_RUN`; a separate read-only built-in-browser reload verified the tracker rendered its current authorized empty state. Fast CI took 41m54s, with .NET Release outputs at 39m04s and the final .NET job at 2m28s, versus 37m37s and 35m30s in the preceding run. This run-to-run difference is observational; .NET compilation remains the bottleneck and no safe workflow acceleration was justified for this test/docs-only slice.
- A second regression now binds the four PBC write actions to `PbcCreateInput`, `PbcMoreInput`, `PbcStateInput` and `PbcCompleteInput` in the emitted OpenAPI contract, then verifies each Angular payload has the exact request property set. `PbcCommandPayloadProperties_MatchEmittedOpenApiRequestSchemas` passed 1/1 locally. No application behavior, endpoint or schema changed. WU-003's full screen/action decoder crosswalk remains open.

## Task-plan PBC pack command parity

- Added a WU-003 contract regression for task-plan PBC pack preview and draft creation. It matches both POST callers to their emitted request schemas, verifies the selected pack shape, and keeps `pack` optional only on the draft path where the UI adds it conditionally. The focused WU-003 API cohort passed 14/14; the TRX verifier confirmed all 14 executed. No application behavior, API schema or database changed; WU-003 remains pending.
- The preceding PBC payload candidate `6d840d187a1704092f3ee244f808a3300b6668cd` passed [fast CI run 47798214365](https://github.com/nirzaf/AuditSphere/actions/runs/47798214365), attempt 2. Attempt 1 ended after 59m02s when the hosted runner lost communication; GitHub reported no source/test failure, and its log blob was unavailable. The failed cohort retry passed: .NET Release outputs took 36m39s (35m46s for restore/build), final .NET gate 2m22s, and Angular 3m13s in parallel. Push-to-fast-CI-success elapsed 1h39m54s including the runner interruption and retry; this is not a comparable successful-run speed measurement. No workflow optimization was justified during this test-only slice; the memory-bounded .NET compile remains the bottleneck.
- Automatic beta run [47814768594](https://github.com/nirzaf/AuditSphere/actions/runs/47814768594) recorded `VERIFIED_NO_OP`: requested SHA `6d840d187a1704092f3ee244f808a3300b6668cd` was runtime-equivalent to deployed SHA `450b8ca9618778e1af35594b736365331800d7d1`. The enrolled `auditsphere-gbs-beta` target passed image identity, internal health and HTTPS readiness; migration `20261202071747_EngagementCommunicationRegister` was applied and `betaReset=false`. Image builds were skipped and the Cloudflare tunnel cache hit; request-to-healthy was 60s. The receipt's authenticated smoke is `NOT_RUN`; a separate built-in-browser visit and manual refresh of `/app?view=progress` loaded the tracker and returned an empty result for the signed-in user's current scope. Full verification remains pending in scheduled run [47810473057](https://github.com/nirzaf/AuditSphere/actions/runs/47810473057); no full-regression pass is claimed.

## Exact PBC revision transport

- PBC request, upload and acceptance revisions now cross the API/UI boundary as canonical decimal strings, preserving exact signed-64-bit identities beyond JavaScript's safe-integer range. Reviewer state commands accept canonical positive revision strings and keep the existing assigned-reviewer and provider-verified source checks. The focused Angular contract spec passed 2/2; the isolated PostgreSQL 19 API review/receipt scenario passed 1/1; scoped ESLint, the Angular production build and OpenAPI drift verification passed.

## Purchase invoice response basis validation

- Client purchase invoice history, posting previews and independent-review previews now fail closed when response fields or record identities do not match the selected draft/submission. Late posting-preview responses are cancelled when the draft or payable role changes; the exact preview digest and existing server-side decision controls remain authoritative. Focused Angular verification passed 14/14, production-file ESLint passed, and `git diff --check` passed.

## Renewal access recovery clarity

- Annual renewal authorization denials now appear as a neutral status without a retry action. Retry is offered for temporary read failures; server authorization and renewal data scope are unchanged. The focused portfolio workspace spec passed 22/22, changed-source ESLint passed, and the Angular production build passed.

## Settlement recovery intent fence

- Added a focused Angular regression proving that a retained draft with a mismatched intent hash cannot clear the original settlement fence or trigger a new preview. The current runtime checks already fail closed; this change strengthens regression coverage without changing settlement behavior.

## Server-projected read-only explanations

- Consolidation schedule, membership and ownership workspaces, plus firm books, ledger and invoice views, now display the API-projected reason for read-only access. Their decoders reject a `READ_ONLY` response with a missing or blank reason. Operational access and existing capability guards are unchanged. Focused Angular verification passed 67/67, the OpenAPI decoder-shape crosswalk passed 1/1, scoped source lint and the production Angular build passed. The exact-source beta run and runtime receipt are recorded by the release workflow.
- Exact-source delivery of `8e59f79f97cd73f4db51f3e664d3a6e5461d61fd` passed [fast CI run 47701751050](https://github.com/nirzaf/AuditSphere/actions/runs/47701751050) and [Hostinger beta run 47705629558](https://github.com/nirzaf/AuditSphere/actions/runs/47705629558), attempt 1. Receipt: target `https://audit.steaudit.com`, Compose project `auditsphere-gbs-beta`, deployed SHA matched, image identity/internal health/HTTPS readiness passed, migration `20261202071747_EngagementCommunicationRegister` applied, and `betaReset=false`. API, Worker and migration digests were `sha256:4c73ff7bf9883422905f63e752f3b68e6510343ba931d03121f83de9ea1ea470`, `sha256:cb285fab0977aa641cbec3c59529a44673135fe0f5ac2c71dea804f46a46d542`, and `sha256:934a5e1f195de0913cf32726aa047aa8faa349878ccf4189f10e84165af3249e`. The receipt measured 93.01s for host rollout and 221s request-to-healthy. The authenticated built-in-browser smoke opened the deployed tracker and observed its authorized empty result (0 clients and 0 engagements); no reconciliation row was available in that scope. Full verification was `NOT_RUN`.
- **Critical-path assessment.** Fast CI took 37m07s end to end; .NET Release outputs took 34m34s, including 33m48s in restore/build, Angular build/specs took 3m21s in parallel, and the final .NET gate took 2m14s. The comparable prior run [47695497180](https://github.com/nirzaf/AuditSphere/actions/runs/47695497180) took 27m17s overall with a 24m32s .NET output job, so this run was 9m50s slower; this is an observation, not a controlled speed comparison. Exact-source image builds ran in parallel (API 53s, Worker 43s, migrations 58s). The .NET stage remains the bottleneck; workflow safeguards cite severe runner memory pressure, so no safe topology change was justified and no speedup is claimed.

## Full API regression shard memory isolation

- Exact-source full verification for `0049838810a063bb6c6734d0f76a1d46f98aee55` found API shard 27 crossing its 3 GiB process-group RSS ceiling while running 16 cases across workpaper receipts, budget approval and completion variance. The API runner now keeps those fixture collections in separate processes without dropping or changing any cases. Its focused protocol suite passes 6/6; the failure evidence is in [run 47650904288](https://github.com/nirzaf/AuditSphere/actions/runs/47650904288). This is a CI reliability change only; application behavior and database state are unchanged.
- The deployed candidate `eb54b490` then passed fast CI and Hostinger beta deployment. Exact-source full verification passed on attempt 2: 2,151 Domain, 461 API and 357 browser tests, with the full release contract successful. The rerun was limited to the first E2E shard after one initial timeout; that shard passed on retry. The process-isolated API suite's 40 subshards all exited cleanly, with a highest recorded shard RSS of 2,866.6 MiB. [Beta run 47658771109](https://github.com/nirzaf/AuditSphere/actions/runs/47658771109) · [Full verification 47659365080](https://github.com/nirzaf/AuditSphere/actions/runs/47659365080).

## Portfolio progress response contract

- `canonicalStage` is now required-but-nullable in the generated progress response contract, matching the Angular decoder and the field the API already serializes. `evaluationComplete` remains optional. A six-schema decoder/OpenAPI crosswalk and a PostgreSQL-backed response assertion cover the client-progress page, continuation, engagement summary and step shapes. Focused checks passed 2/2, the complete WU-003 contract trace class passed 7/7, and OpenAPI regeneration is current. This clarifies response requiredness; progress values, permissions and serialized fields are unchanged.
- Exact-source delivery is complete for `e043d149d41026a60c8a26f351e701db07390ec5`: [fast CI run 47670039623, attempt 2](https://github.com/nirzaf/AuditSphere/actions/runs/47670039623/attempts/2) passed, [Hostinger beta run 47679758102](https://github.com/nirzaf/AuditSphere/actions/runs/47679758102) deployed the same SHA, and [full verification 47680537200](https://github.com/nirzaf/AuditSphere/actions/runs/47680537200) passed in 51m32s. The beta receipt records HTTPS/internal health and image identity PASS, migration `20261202071747_EngagementCommunicationRegister` applied, no database reset, and 213 seconds request-to-healthy. API, worker and migration image refs are pinned by digest in the retained run receipt. The later built-in browser check saw the authorized empty Client progress view; no engagement row existed to observe `canonicalStage` in rendered data.
- **Critical-path assessment.** Fast CI attempt 2 ran 34m49s from 16:57:53Z to 17:32:42Z. The .NET Release outputs job took 32m24s; Angular took 3m08s and the final .NET release gate took 2m19s. Exact-source images were built in parallel; the longest image build took 43s. The beta deployment job took 2m12s and the receipt measured 213s request-to-healthy. An earlier fast-CI attempt lost runner communication, so this successful-attempt timing is not presented as an end-to-end improvement. This contract-only slice did not justify changing CI topology; continue to investigate the measured .NET compile stage while preserving exact-source artifact reuse and all gates.

## Consolidation scope read-only reason

- The scope workspace now decodes and displays the API-projected `accessReason` for audited read-only views instead of repeating a matching literal. The decoder requires a nonblank reason in `READ_ONLY` mode; existing capability and command guards are unchanged. Angular scope-workspace tests passed 46/46, the focused API/OpenAPI property-parity and administrator oversight response tests passed 2/2, scoped lint passed, and OpenAPI generation reported current. The source reconciliation is recorded in the proposed UX matrix; exact-source runtime health and the authenticated browser observation are verified separately from these local checks.

## Practice management response decoder trace

- Expanded WU-003 response-shape coverage to compare 20 Angular decoder/interface shapes across annual renewals, deadline calendar, profitability forecasts, global search, communication register, PBC pack review and fieldwork investigation suggestions with their generated OpenAPI schemas. The exact WU-003 API cohort passed 9/9 locally against the isolated PostgreSQL test database, the TRX validator confirmed all nine tests executed, and OpenAPI regeneration reported current. This adds contract regression coverage only; application behavior is unchanged. The all-screen UI action and API-only route crosswalk remains open.

## Activation commercial evidence

- Added a WU-003 regression that compares the top-level property sets for eight activation response decoders with their emitted OpenAPI schemas, including nested decision, activation and blocker shapes. It also asserts that proposal and quotation revisions remain decimal strings. The focused API cohort passed 6/6, the TRX validator confirmed all six executed, and `bash scripts/contracts/verify-openapi.sh` reported the checked-in contract current. This adds contract-test coverage only, with no API, UI or schema behavior change. Exact-source verification and the automatic beta no-op/deployment result remain pending for the delivery commit.
- The Partner activation review now validates and displays the current accepted commercial key returned by the existing API: exact proposal and quotation revisions, acceptance time, and the linked fee-agreement, proposal, quotation-approval, dispatch, offer-hash, and response identities. Technical identities are in a native keyboard-operable disclosure. No endpoint, authorization, approval, activation, or receipt behavior changed. The focused activation spec passed 10/10, scoped lint passed, and the Angular production build passed. Authenticated beta activation-screen verification is unavailable in the current authorized scope because it contains no engagements; beta rollout evidence is pending.
- Corrected the current-source activation crosswalk to map the Angular review, preview, execute and receipt operations separately from the still-registered Partner-gated direct lifecycle endpoint. No application or API behavior changed. The focused route-trace and activation API cohort passed 6/6 with the local PostgreSQL 19 test role, and the emitted OpenAPI contract matched the checked-in file.
- **Release acceleration assessment.** The latest comparable application CI, [run 47596354808](https://github.com/nirzaf/AuditSphere/actions/runs/47596354808) at `d3abb080`, took 1h31m35s end to end. Its exact-source .NET output job ran for 27m26s; the Angular job took 4m22s; the later .NET verification job took 1m40s. The .NET output job was runnable after the fast change-scope check but did not start until about 62 minutes after the workflow began; the cause is not established. [Image run 47604139170](https://github.com/nirzaf/AuditSphere/actions/runs/47604139170) built and manifested the candidate, then failed its Hostinger rollout preflight. The latest docs-only runs (1m51s CI and 47s image lane) are not comparable. This UI slice still needs its exact Angular bundle and source-bound API packaging, and no safe runner-capacity change is available within this product change; no pipeline modification is justified. Reassess the next comparable code release.

## Disabled identities invalidate existing sessions

- Added `HttpBoundarySecurityTests.DisabledIdentityRevokesAnExistingCookieWithoutChangingItsSessionEpoch`: an authenticated synthetic staff cookie can read the session and portfolio and export before disablement; disabling the local identity without changing its session epoch makes those same requests return generic `401 session.unavailable` responses with no client data. The focused API test passed 1/1 against the isolated local PostgreSQL fixture with external effects disabled. The initial run used the cluster's absent default `postgres` role and failed before test execution; rerunning with the configured local `qts` test role passed. This is regression coverage only; no runtime/API/schema behavior changed.

## Account menu keyboard access

- Removed the negative tab index from the account disclosure container and moved Escape handling to its component host so the profile summary stays in the normal keyboard tab sequence. The focused shell journey verifies Search → account summary, Enter to open the profile, and Escape to close and restore focus. Angular component test, build, scoped lint and the two canonical/non-canonical journey cases passed; exact-source beta verification is pending.
- **Release timing assessment.** Comparable source `d3abb080` fast CI run [47596354808](https://github.com/nirzaf/AuditSphere/actions/runs/47596354808) took 1h31m35s wall-clock; .NET Release outputs took 27m26s and Angular took 4m22s. Exact-source image run [47604139170](https://github.com/nirzaf/AuditSphere/actions/runs/47604139170) completed image preparation and manifest in 2m11s, but deployment preflight stopped on insufficient free capacity. This small UI fix does not justify a CI topology change; the next exact-source run will determine its actual critical path.

## Exact sampling receipt verification

- The sampling workspace now validates a successful write receipt against the reviewed preview's digest, selected/population counts and coverage at persisted precision before clearing the preview or opening the persisted selection. A malformed or unknown outcome refreshes the read-only workspace and retains the unchanged, idempotent preview for reconciliation. The focused fieldwork spec passed 45 tests; beta verification is pending for the pushed candidate.
- **Six-place coverage correction.** The first receipt comparison normalized coverage to four decimal places even though the sampling calculator and persisted PostgreSQL column use six (`numeric(19,6)`). A synthetic persisted receipt such as `29.047619` was therefore rejected after a successful write. The decoder now applies the persisted six-place scale with midpoint-to-even rounding while retaining the digest and count checks. `fieldwork.spec.ts` passed 45/45; the Angular production build passed; the isolated `SeniorUploadsDrillsSamplesIndexesAndInsertsAStep` browser journey passed 1/1 twice. No API or database change was made. Exact-source CI and beta verification are pending for this correction.

## Engagement progress applicability batching

- The portfolio progress query now resolves reviewed audit-procedure applicability for its bounded engagement result set, instead of reading decisions and client input generation separately for each engagement. A focused PostgreSQL regression compared the existing per-engagement helper with the batch helper across two synthetic engagement scopes and confirmed identical `NotApplicableApproved` and `Pending` results with 4 versus 3 SQL reader commands. The applicability and exact-cohort paging tests passed (2/2). This is query-count evidence only; no wall-clock latency improvement is claimed. No schema or API contract changed. Exact-source beta verification is pending.

## Client open-item allocation request validation

- Allocation preview now rejects JSON `lines: null` as `400 request.invalid` before entering the workflow. The focused API boundary test reproduced a generic `503` before the null guard and passes after the fix. Beta verification is pending for the exact pushed source.

## Client settlement option response integrity

- Manual settlement choices are now runtime-decoded against the existing OpenAPI shape and checked for valid period dates, posting-date coverage, unique selectors, and a customer/supplier role compatible with the selected settlement type. Responses from a previous client, session, date, or settlement type are ignored, and stale options are cleared while a current read loads. The existing API and settlement command remain unchanged. Focused UI verification passed 13/13, scoped lint and production build passed, OpenAPI decoder parity passed 1/1, and the generated contract is current. The automatic exact-source run records CI and beta receipt; live interaction with an authorized settlement record was not exercised.

## Client settlement preview integrity

- Settlement previews are now decoded against the exact client, reporting period, counterparty, settlement kind, currency, amount, cash account, and references submitted for review. A response arriving after the user edits the form is discarded. Mismatched evidence leaves no preview that can authorize the existing settlement command; server, ledger and API contracts are unchanged. Synthetic UI verification passed 15/15, the focused API/OpenAPI property-set check passed 1/1, and scoped lint, production build and OpenAPI verification passed. The exact-source workflow summary records deployment evidence; no authorized live settlement record was available for interactive testing.

## Workspace search contrast

- The global workspace-search field now sets the native input and caret colors directly as well as its Material form-field tokens, preventing dark entered text on the dark shell. The floating label stays muted at rest and turns white on focus; palette contrast is 13.98:1 for entered text and 9.85:1 for the label. Search behavior and authorized result handling remain unchanged.

## Beta probe capacity separation — host update pending

- The repository helper now keeps the disk reserve on actual image rollouts while allowing its read-only target/health probe and verified no-op path to run without that rollout reserve. A fresh transport-only run (47545993303) showed the currently installed host helper still applies the old coupled check. This source change is **not live** until the root-owned helper is updated through the enrolled administrative path and the read-only probe passes; changed-runtime rollouts retain the existing capacity threshold and mutation ordering.

## HTTP and OpenAPI trace coverage

- The WU-003 trace now reconstructs direct Angular HTTP paths through string and template concatenation, compares verbs and paths with the emitted OpenAPI contract, and enumerates variable-selected route/action variants. The negative boundary cohort continues to cover malformed payloads, absent antiforgery proof and a denied out-of-scope command.
- The UX matrix now records current-source corrections for invoice tax/reversal fields and the existing client-first Portfolio progress projection. It keeps proposed full-cohort waiting/review/blocked totals explicitly unimplemented.
- This is contract-test and documentation work; no UI behavior or API schema changed. Focused and exact-source beta verification evidence is recorded with the delivery candidate.
- **Exact-source release.** Fast CI retry [47496102610](https://github.com/nirzaf/AuditSphere/actions/runs/47496102610) passed for `a9276871c57d9625db85908c0a73f2719582ad68`; its prior attempt [47490814907](https://github.com/nirzaf/AuditSphere/actions/runs/47490814907) ended with a hosted-runner communication loss. The canonical exact-SHA repair dispatch [47500542669](https://github.com/nirzaf/AuditSphere/actions/runs/47500542669) deployed to `auditsphere-gbs-beta` at `https://audit.steaudit.com`. HTTPS readiness, internal health and image identity passed; migration `20261202071747_EngagementCommunicationRegister` was applied, and `betaReset` was `false`. Full regression and authenticated browser smoke were `NOT_RUN`.
- **Measured release path.** Fast CI took 50m33s: .NET Release outputs 44m03s, final .NET gate 6m07s and Angular 2m54s. The beta workflow took 3m58s, with 234s request-to-healthy; image pulls took 33.11s, migration/database switch 31.47s and core rollout/health 45.13s. API, worker and migration images were built in parallel in 42–45s, and Cloudflare tunnel-client cache was `HIT`. The .NET output build dominated the observed path.
- **Runtime-equivalence optimization.** Test files do not change deployed application bytes, so the beta fingerprint now excludes `tests/` while keeping application and release-tooling files bound. After successful exact-source CI, the resolver checks the previously verified runtime fingerprint before staging new images and uses the host probe only when the same runtime inputs are confirmed. Fast CI still performs the test/build gates; current master, exact-source evidence and live image/health checks remain required. This `a927…` release predates that optimization, so no savings are claimed here; its behavior is covered by focused release-helper tests and will be measured on a future runtime-equivalent candidate.

## Account-role request contract coverage

- The Angular account-role workspace spec now asserts the exact client-scoped proposal POST path and reviewed request body against the existing API/OpenAPI contract. This is regression coverage only; no API or runtime behavior changed. The focused account-role spec passed 5/5; the three-spec accounting trace batch passed 27/27.

## Beta transport timing and pinned tunnel client

- **Measured baseline.** On exact source `54965c59b291399adc197715bded2be9b5f77424`, the 4 December beta workflow took 49s end to end and reported 44s request-to-healthy. The source resolver job took 16s; deployment took 25s; its SSH rollout step took 12s. The host-side verified no-op took 2.29s and returned an empty stage breakdown. [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47430184859) · [Beta workflow](https://github.com/nirzaf/AuditSphere/actions/runs/47430557110)
- **Change.** The beta lane caches the pinned Cloudflare tunnel client by version and SHA-256, verifies its digest on every use, and keeps the verified download as the clean-cache fallback. The receipt now includes measured source-evidence, client-setup, host-request and receipt-validation seconds, plus cache state.
- **Assessment.** The first rollout after this change may use a cold cache; no savings are claimed until a comparable cache-hit deployment is observed. Source resolution and the serialized job boundary remain opportunities to assess after the transport measurement is available.

## Engagement hold paging focus

Beta verified `60af9cbd4ccd7ecc3c5a7c7fa304a5a202c92a8b`. [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47382941358) · [Beta deployment](https://github.com/nirzaf/AuditSphere/actions/runs/47410644224)

- **Engagement holds.** Paging retains the section heading and focus during authorized revalidation, while protected hold details remain hidden until the new read completes.
- **Runtime receipt.** The enrolled `auditsphere-gbs-beta` target at `https://audit.steaudit.com` reports HTTPS readiness, internal health and exact image identity passing. Migration `20261202071747_EngagementCommunicationRegister` applied; no database reset occurred. The API, worker and migration image digests are `sha256:cb5f64e630ae9000a6724580d73172b6d9631ed6a41d0bc2c5f32a1108739fae`, `sha256:edb057b8b80e2ecaeaee4160b500d9fb545e31b34474562d1510c17fdf34a7a9` and `sha256:2acd69114e3f509b4f85b1e5b48812a5940c12806596149a71f16b39c3fe37a6` respectively.
- **Observed release timing.** Fast CI took 2h35m40s end to end, including two hosted-runner communication losses before the third attempt passed. On the successful attempt, .NET Release outputs took 30m33s, the final .NET gate 2m16s and Angular 4m20s. The beta receipt recorded 229s request-to-healthy: image pull 34.85s, migration/database switch 26.22s and core rollout/health 35.27s. The three image builds ran in parallel and completed in 46–47s. Exact-source Release artifacts were reused; no safe further pipeline change was justified by this run. Full regression and authenticated browser smoke were not run.

## Client relationship candidate paging

Beta verified `b2ce207f65e8682a5420de103c9782d7d19da503`. [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47412224875) · [Beta deployment](https://github.com/nirzaf/AuditSphere/actions/runs/47428913930)

- **Relationship candidates.** Both paging controls disable while the authorized page read is active, and the handler ignores repeated page requests so a duplicate activation cannot cancel and restart the same read. The focused Angular spec passed 12 tests; scoped lint and `git diff --check` passed.
- **Runtime receipt.** `auditsphere-gbs-beta` at `https://audit.steaudit.com` reports HTTPS readiness, internal health and exact image identity passing. Migration `20261202071747_EngagementCommunicationRegister` applied with no beta reset. API, worker and migration digests: `sha256:7fe8de60e30c4ec5848fc9dcf66babc7cb7df34d9aa2574f2fabd0a0996839e8`, `sha256:46632d1ddbc52e846cbf73bc6d5a6627c99c19964ce36e2b235889140453b2a8` and `sha256:09cf55705143100900206bf613a65f20bda67c36aaa2f85e523d9f11bfafe1fa`.
- **Observed release timing.** Fast CI completed in 1h39m02s. Its first .NET outputs attempt lost hosted-runner communication at 60m22s; the failed cohort rerun passed, with Release outputs taking 34m06s and the final .NET gate 3m00s. Angular took 3m14s. The beta receipt recorded 228s request-to-healthy: image pull 37.41s, migration/database switch 22.92s and core rollout/health 34.49s. Parallel image builds took 51–59s. Exact-source outputs were reused; the 1s request-to-healthy difference from the previous release is within measurement noise, so no further safe optimization was justified. Full regression and authenticated browser smoke were not run.

## Consolidation pagination focus

Beta verified `3cb15e959a30b2fd2f27c2fe1aba08c1cbe6a0a4`; the receipt reports exact image identity, HTTPS readiness and internal health passing, with no beta reset. [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47360913129) · [Beta deployment](https://github.com/nirzaf/AuditSphere/actions/runs/47368892127)

- **Ownership history.** Paging keeps the ownership relationships heading mounted and focuses it while the next authorized page loads.
- **Observed release timing.** Fast CI completed 43m07s after its run started. The .NET Release outputs job took 38m42s and Angular took 3m07s. The beta receipt recorded 250s request-to-healthy: image pull 31.36s, migration/database check 24.40s and rollout/health 41.18s. Candidate resolution, parallel image publication, manifest preparation and deployment preflight account for the remaining interval. API, worker and migration images took 48s, 43s and 61s respectively. Exact-source Release outputs were reused; no additional safe UI-slice optimization was justified. Full regression and authenticated browser smoke were not run.
- **Group membership.** Paging previously dropped focus to the document body while the authorized list refreshed. The regression was reproduced, then fixed by retaining and focusing the section heading. Its focused component spec passes (7 tests); this follow-up is prepared for the next candidate and is not yet pushed or released.

## Firm invoice list focus

Beta verified `73e09dd9`. The enrolled target reported HTTPS and internal health ready, exact image identity and migrations applied, with no beta reset. [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47350155015) · [Beta deployment](https://github.com/nirzaf/AuditSphere/actions/runs/47359233544)

- **Firm invoices.** Paging results or changing/resetting the client filter moves keyboard focus to the stable invoice-list heading while refreshed results load.
- **Observed release timing.** Fast CI completed about 51m12s after the push; .NET restore/build took 48m03s and Angular build/tests took 3m01s. The beta receipt recorded 231s request-to-healthy. Including CI, push-to-healthy was about 55m06s. The prior comparable .NET stage was about 31m30s; this run was about 16m33s longer. Image builds used exact-source Release outputs and ran in parallel (51–64s each). No safe CI topology or provenance change was justified in this UI-only slice; investigate the compiler-stage increase separately. Full regression and authenticated browser smoke were not run.

## Financial statement source contribution paging

Beta verified `fb8ec923`. HTTPS readiness, internal health, image identity and migration checks passed; the live Angular asset matched the exact CI artifact. No beta reset occurred. [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47343416236) · [Beta deployment](https://github.com/nirzaf/AuditSphere/actions/runs/47349189680)

- **Financial statements.** Paging through source contributions or related procedures moves focus to the stable section heading while the next page loads. Full regression and authenticated browser smoke were not run.

## Mapping preparation table captions

Beta verified `e9c75eff`. HTTPS readiness, internal health, image identity and migration checks passed. The live mapping bundle matched the exact CI artifact. No database reset occurred. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47342590411)

- **Mapping preparation.** The source accounts and reviewed allocation tables have captions for screen-reader table navigation.

## My Work access guidance

Beta verified `cedce7a4`. HTTPS readiness, internal health, image identity and migration checks passed. The live My Work bundle matched the exact CI artifact. No database reset occurred. Independent full regression passed for this commit. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47335639989) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47336445224)

- **My Work.** Staff without access to workflow tasks or procedure reviews now see an explanation and who to contact about an expected assignment.
- **Design guidance.** The visual foundation records the installed frontend design and verification skills.

## Portfolio search label

Beta verified `14c2aba1`. HTTPS readiness, internal health, image identity and migration checks passed. The live Portfolio bundle matched the exact CI artifact. No database reset occurred. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47329041525)

- **Portfolio.** The client filter’s submit button is labelled **Search clients** so it can be distinguished from workspace-wide search.

## Typed communication follow-up dates

Beta verified `f2187732`. HTTPS readiness, internal health, image identity and migration checks passed. The live validation bundle matched the exact CI artifact. No database reset occurred. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47308807159)

- **Communication register.** Browser validation catches a typed follow-up date earlier than the communication date before submitting the note.

## Communication register follow-up dates

Beta verified `9a120d15`. The live Angular bundle matched the exact CI artifact. HTTPS readiness, internal health, image identity and migration checks passed. No database reset occurred. Independent full regression passed. Authenticated browser smoke was recorded as `NOT_RUN`. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47294602841) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47295356541)

- **Communication register.** The follow-up date picker and its guidance show that a due date must fall on or after the communication date.

## Focused runner CI scope

Beta verified `5390db64` on fast CI attempt 3. HTTPS readiness, internal health, image identity and migration checks passed. No database reset occurred. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47289308871) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47269312790/attempts/3)

- **Fast CI.** Changes limited to the focused verification runner and its tests run the capability catalog and runner safety checks without rebuilding application binaries. The beta lane still verifies the live runtime against the retained receipt.

## Local verification roles

Beta verified `c599ac81`. Readiness, internal health, image identity and migration passed. The live Angular asset matched the exact CI bundle, and no database reset was recorded. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47268726731) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47263748836)

- **Local verification.** Focused database packets accept an existing local PostgreSQL role while keeping the test endpoint fixed.

## Portfolio destination paging

Beta verified `10b25e0b`. HTTPS readiness, internal health, image identity and migration passed. The live Portfolio asset matched the CI build, and no database reset was recorded. Independent full regression passed. Authenticated smoke was recorded as `NOT_RUN`. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47255868712) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47251339370) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47256465327)

- **Portfolio destinations.** Keyboard focus returns to the client row's Destinations button before paging or retry replaces the activated control.

## Client progress tracker disclosure

Beta verified `caf4f1a7`. Readiness, internal health, image identity and migration passed. No database reset was recorded. The live Portfolio asset matched the exact CI bundle. Independent full regression passed. Authenticated smoke was recorded as `NOT_RUN`. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47243006175) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47237430574) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47243987465)

- **Client progress tracker.** The engagement disclosure identifies the expanded details separately from the preview so assistive technology reports the correct expansion state.

## Client progress tracker focus

Beta verified `180886ff`. HTTPS readiness, internal health, image identity and migration passed. No database reset was recorded. The live Angular asset matched the exact CI artifact. The rollout reached healthy in 246 seconds. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47236101872) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47221895426)

- Expanding a client keeps one results heading and a unique focus target for client paging.
- Added a regression check that a stale task board cannot skip application checks.

[Independent full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47236118567) was pending at rollout. Authenticated smoke was recorded as `NOT_RUN`.

## Task-board CI scope

Beta verified `eefd2c3a`. HTTPS readiness, internal health, image identity and migration passed. No database reset was recorded. The live Angular asset matched the exact CI artifact. The rollout reached healthy in 217 seconds. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47221152511) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47214850828)

- Generator-only changes must reproduce the checked-in board before CI can skip application builds. Bundled task-card changes still run the application gate.

## Engineering task board

Beta verified `e6a9b3fc` on 3 December 2026. Readiness, internal health, image identity and migration passed. The live Angular bundle matched its exact CI artifact. No database reset was recorded. The rollout reached healthy in 218 seconds. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47209187263) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47203407504)

- **Engineering task board.** Blocker summaries no longer list a task as its own dependency when its ID appears in the explanation.

## Workspace search scope and verification evidence

Beta verified `b5d92eb8` on 3 December 2026. Public readiness, internal health, image identity and migration passed. The live search bundle matched its exact CI artifact. The rollout recorded no database reset and reached healthy in 250 seconds. Authenticated browser smoke remains unverified. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47199803493) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47194012352) · [Independent full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47200774812)

Exact-source full regression passed on attempt 2 after the canonical budget recovery case failed on attempt 1. Both budget recovery cases passed on retry. The cause of the initial failure remains unconfirmed.

- **Workspace search.** Losing staff scope clears search results and stops in-flight requests. A response for a different term is refused so the user can retry the current search.

- **Release evidence.** Full regressions requested by branch or tag can be recognized by the commit in their retained evidence, even if the workflow ran from a different commit.

## Communication register paging

Beta verified `89304bfe` on 3 December 2026. Public readiness, internal health, image identity and migration passed. The live register asset matched its exact CI artifact. No database reset was recorded. Full regression and authenticated smoke were recorded as `NOT_RUN`. The deployment receipt recorded 238 seconds from request to healthy. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47193040006) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47186894477)

- **Communication register.** Session and engagement changes load the first page directly, avoiding a request for the previous scope’s page. Keyboard focus stays in the register during paging.
- **Release evidence.** Beta receipts use the commit resolved by the full regression workflow. A successful run that checked an earlier commit cannot certify the current candidate.

## Practice analytics paging

Beta verified `87ee1844` on 3 December 2026. Fast CI recovered from a hosted runner disconnect. Public readiness, internal health, image identity and migration passed. The live analytics chunk matched its exact CI artifact, and no database reset was recorded. The receipt’s full-verification flag came from the earlier PBC regression and is superseded by the exact-source determination. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47185342750) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47168059974/attempts/2)

- **Practice analytics navigation.** Forecast paging keeps keyboard focus in the panel. Forecast and engagement economics return to the first page when staff scope changes. Both reject out-of-order or repeated engagement results.

## PBC pack readiness and CI checks

Beta verified `e92b85ba` on 3 December 2026. Public readiness, internal health, image identity and migration passed. The live PBC asset matched the exact Angular CI artifact, and the receipt recorded no database reset. The hosted OpenAPI verification step took 18 seconds, compared with 81 and 102 seconds in the previous two runs. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47167168057) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47159863330)

- **PBC request packs.** The preview explains which request needs a reviewer confirmation, due date, description or updated owner selections.

- **Faster OpenAPI checks.** Schema tests share one generated HTTP response. The separate two-request determinism check and all 12 test cases are retained.

- **Build runner diagnostics.** Resource samples include cumulative host OOM kills, major page faults and swap traffic to help investigate compiler stalls.

## Client tracker paging

Beta verified `5f92af1b` on 3 December 2026. Fast CI passed after a hosted runner disconnected. Public readiness, internal health, image identity and migration passed. The live tracker chunk matched the fast CI artifact byte for byte, and the deployment recorded no database reset. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47158663525) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47137415220/attempts/2)

- **Client tracker keyboard navigation.** Focus stays at the results heading while changing the client page and after the new results load.

## Annual renewal paging

Beta verified `d891387f` on 3 December 2026. Public readiness, internal health and deployed image identity passed. The release receipt recorded a successful migration and no database reset. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47136218993) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47129072067)

- **Annual renewals keyboard navigation.** Focus moves to the renewal schedule heading before paging replaces the Previous and Next controls.

## Full regression evidence

Beta verified `3f35d29b` on 3 December 2026. The final verification job uses the API results it already reconciled on disk and downloads the Domain and browser results separately. The exact-source regression for `9b2787ae` passed with the corrected workflow. The independent exact-source regression for `3f35d29b` also passed. [Exact-source full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47127559913) · [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47125345471) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47119293544)

## Deadline calendar paging

Beta verified `9b2787ae` on 3 December 2026. Fast CI recovered after a hosted runner disconnected. The deployed images and live Angular asset matched their verified artifacts. Internal and public health passed, and the beta database was retained. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47107873978) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47092314059/attempts/2)

- **Deadline calendar keyboard navigation.** Focus stays in the calendar when the paging controls are replaced during a page load.

## Portfolio engagement paging

Beta verified `2cb906f6` on 3 December 2026. The live Angular asset and all three image digests matched the fast CI and release artifacts. Public and internal health passed, and the beta database was retained. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47090767082) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47091680985)

- **Portfolio keyboard navigation.** Paging through an expanded client's engagements moves focus to the persistent expansion control while the next page loads.

## Client progress detail results

Beta verified `bec14e52` on 3 December 2026. Public and internal health passed, all three deployed image digests matched the manifest, and the live Angular asset matched the fast CI build. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47083551517) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47084555033)

- **Client progress details.** An expanded client uses its latest matching engagement count and shows a clear message when the filtered results are empty or the current page is no longer available.

## Portfolio browser coverage and build reliability

Beta verified `81ee4013` on 3 December 2026 at 08:46 UTC. The expected runtime images, public readiness and internal health passed. The beta database was retained. Exact-source full regression passed 2,150 Domain, 457 API and 357 hosted browser tests. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47068997265) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/47069030707)

- **Build reliability.** The fast .NET Release runner reserves additional compiler swap after two hosted runners lost communication during compilation. The job still reserves 10 GiB of working disk space.

- **Portfolio regression coverage.** The browser journey confirms the client filter response before testing keyboard expansion and verifying that one scoped detail request was sent.

## Scheduled regression build reuse

Beta verified `6f3b0d35` on 3 December 2026 at 01:37 UTC with the expected images and healthy internal and public endpoints. The beta database was retained. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47012563505) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/47006994253)

- **Scheduled regression.** When fast CI is already building the same master commit, the nightly run waits up to 30 minutes for a verified build artifact. A clean build remains available if the wait ends without usable evidence.

## PostgreSQL test diagnostics

Beta verified `7e06eedc` on 3 December 2026 at 00:53 UTC with the expected images and healthy internal and public endpoints. The beta database was retained. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/47006367836) · [Scheduled regression](https://github.com/nirzaf/AuditSphere/actions/runs/47002800549)

- **Regression diagnostics.** PostgreSQL tests report how long a fresh template takes to migrate, so a slow setup can be distinguished from slow test execution.

## Parallel API regression

Beta verified `cab41b29` on 2 December 2026 at 23:11 UTC with the expected images and healthy internal and public endpoints. The beta database was retained. Full regression verified 457 API, 2,150 Domain and 357 browser tests. The slower of the two parallel API jobs took 34m 51s. The prior serial API job took 82m 35s. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46991698065) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/46991711367) · [Serial baseline](https://github.com/nirzaf/AuditSphere/actions/runs/46968507175)

- **Full regression.** Two isolated runners execute the API suite. The final gate verifies complete passing results across both runners and retains their diagnostics.

## Memorandum metadata for audit lifecycle

Beta verified `f375f6af` on 2 December 2026 at 20:53 UTC with the expected images, internal health and public readiness. The rollout retained the beta database. The exact-source full regression also passed. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46947635306/attempts/2) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/46968507175)

- **Audit lifecycle.** Tracker and engagement summaries use memorandum metadata to check Partner handover eligibility. They still compare the memorandum's recorded digest with current authorized facts.

## Record section links and release recovery

Beta verified `b2d62a5f` on 2 December 2026 at 18:38 UTC. The rollout matched the expected images, passed internal health and public readiness checks, and retained the beta database. The automatic deployment reused the API, worker and migration artifacts from the successful build. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46941556907) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46935370668)

- **Beta release recovery.** When GitHub's commit search lags, deployment can find a completed master build in the workflow's recent history and reuse its verified output.
- **Record section links.** You can copy a section link or open it in a new tab with its record and page context intact. For example, the Messages link on an engagement opens its communications section after the engagement loads.

## Audit progress page reads

Beta verified `cd20fc2b` on 2 December 2026 at 16:12 UTC. The expected images passed internal health and public readiness checks. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46922790017)

- **Client progress tracker.** Opening a page of audit engagements reuses the client and engagement records already read for that page. The tracker checks initial access to each engagement in a batch and rechecks permission before showing its stage and blockers.

## Signed and archived engagements

Beta verified `d6d95972` on 2 December 2026 at 15:16 UTC. The expected images passed internal health and public readiness checks. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46911601308)

- **Signed and archived engagements.** Opening the lifecycle summary reads the signed report identity without downloading its contents from the database. Once the local freeze has committed, the summary can show the archive and provider-protection states directly from the freeze record.

## Procedure review history

Beta verified `3ecf2b23` on 2 December 2026 at 14:21 UTC. Internal health, public readiness and running image identities passed. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46900936201)

- **Procedure history in the tracker.** The lifecycle summary reads the result status and review decision it needs to show Manager review or preparer rework. Opening the tracker no longer loads the full procedure result history for this calculation.

## Early-stage audit progress

Beta verified `920ff6e7` on 2 December 2026 at 13:27 UTC. Internal and public readiness passed with the expected images. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46890932973)

- **Client progress tracker.** Early-stage audit engagements skip completion and opinion reads that cannot affect the displayed lifecycle. Manager review still shows all applicable handover blockers, including missing evidence.

## Worker image preparation

Beta verified `ee9e4d8b` on 2 December 2026 at 12:29 UTC. The Worker image job took 43 seconds. The expected images passed internal and public readiness checks, and the beta database was retained. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46881002291)

- **Worker image preparation.** The beta release can copy a verified Worker publication directly into the runtime image, eliminating the intermediate build archive and Docker SDK stage on this path.

## Task assignment and time review

Beta verified `5e93caabf401edb0d3c6d786ac9a8994e54f2923` at 10:32 UTC on 2 December 2026. Internal and public readiness passed, the expected images were running and the beta database was retained. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46861303321) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/46861543559)

- **Task assignment and time review.** Client-wide tasks can be routed to staff with a current grant covering the whole client. Reviewing time recorded against a firm-level task requires a firm-wide approval role.
- **Beta build setup.** Fast CI preallocates compiler swap where the runner supports it. The build verifies active swap and can fall back to writing the file in full.

## Practice management and fieldwork

Beta verified `22353840c65102c70f3f4b7dee3be5fa70510309` at 09:03 UTC on 2 December 2026. The receipt confirms the expected images, internal health and public readiness. The migration retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46846467205) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46839920426)

- **Fieldwork investigation suggestions.** Open the new Fieldwork panel to inspect journal indicators, current financial comparisons, outstanding task evidence and unresolved findings. Suggestions link to the retained record so the responsible staff member can verify the source and decide on follow-up.
- **Find audit evidence from global search.** Search can locate authorized workpapers, financial packages, accepted PBC filenames and recorded specialist evidence references. Results open the corresponding workspace and show only relevant metadata.
- **Communication register.** Engagement leaders can record meetings, calls and correspondence references. A commitment includes a due date and a responsible staff member. The register retains the original note and recovers the exact receipt when a response is lost. Notes remain internal to the engagement.
- **Profitability forecasts.** Firm-wide analytics users can review remaining effort, projected staff costs and contribution, budget overrun and staffing needs for active engagements. Missing inputs remain visible alongside estimates.

## Portfolio deadlines and exceptions

Beta verified `fcd2df03134c23593d1540f2c0a10fb29bae3307` at 08:16 UTC on 2 December 2026. The receipt confirms expected images and both readiness checks. The beta database was retained. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46839053211) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46833338154)

- **Deadlines and exceptions.** Portfolio now groups authorized milestone dates, overdue work, task holds, requests awaiting clients, rework and pending procedure reviews. Each entry opens its existing task, audit plan or review workspace.
- **Workflow access on beta.** Staff can open My Work and reviewed task plans under their existing roles, including PBC pack preparation and task evidence follow-up. Scheduled workflow reminders remain off.

## Reusable PBC request packs

Beta verified `b04aa2e1149f9e1277a38d75113535c6989d7556` at 07:30 UTC on 2 December 2026. The receipt confirms expected images, internal health and HTTPS readiness. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46832523727) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46828016868)

- **Reusable PBC packs.** Staff can reserve typed evidence requests when creating a task plan. They can select requests from the retained service template, review assignments and dates, and save drafts or queue the selected batch. Typed tasks require their linked evidence before completion.
- **Current PBC recipients.** Request creation, queueing and worker delivery check the client's current scope. A revoked recipient leaves the message blocked before delivery.

## Annual engagement renewals

Beta verified `3f7bfe3453aab0dc06762b05035615aeeedc0418` at 06:40 UTC on 2 December 2026. The receipt confirms expected images, internal health and HTTPS readiness. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46825941707) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46821703209)

- **Annual renewals.** Portfolio shows which client and service periods are overdue or approaching, which already have successors and which overlap. Authorized preparers can open review for a missing period. Prior agreed fees appear under existing commercial read permissions.
- **Period validation.** Malformed legacy engagement dates no longer create false successor-overlap results. Exact successors and overlaps are based only on canonical, Gregorian-valid periods; the renewal regression test passes with an invalid period string inside the candidate window.

## Consolidation concurrency and release notes

Beta verified `dc379174ec5b7dafa4303697175058a87cc60f9e` at 05:52 UTC on 2 December 2026. The receipt confirms the expected images, internal health and HTTPS readiness without a beta database reset. [Beta run and release summary](https://github.com/nirzaf/AuditSphere/actions/runs/46819700131#summary-143251277556) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46815270878)

- **Component approval.** The first approved decision retains its reviewer, timestamp and source package when two authorized reviews overlap. [Implementation](https://github.com/nirzaf/AuditSphere/commit/fdc1f7182564bf579a74ee99b0c35bc85058b2fa)
- **Component submission.** Overlapping submissions for one legal entity retain the first package and return a conflict to the later request. Submission checks current authority and perimeter before recording the pin. [Implementation](https://github.com/nirzaf/AuditSphere/commit/4edddc165a3e7f09e58f9cf82c4fed5accc9ce85)
- **Consolidation calculation retries.** Overlapping standard calculations with identical inputs return the same saved run for review. [Implementation](https://github.com/nirzaf/AuditSphere/commit/1d20c97278d83830d177dea6dd249d1b1b10032a)
- **Release notes.** Each verified beta run links its source-specific improvement notes and records the observed version, health, migration, data reset and full-regression status in the run summary.

## Consolidation authority and approval

Beta verified `d3f1db7b4509a5037dcd97c10b1c2198483309e2` at 05:09 UTC on 2 December 2026. The receipt confirms the expected images, internal health and HTTPS readiness. The rollout retained the beta database. [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46814481569) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46809799486)

- **Ownership evidence.** Ownership changes recheck the current group grant before publishing the exact relationship. [Implementation](https://github.com/nirzaf/AuditSphere/commit/b18fab9d5d090dc628cb9109c4691e924612606e)
- **Perimeter approval.** A decision requires the reviewer's current grant and the locked perimeter evidence. A revoked reviewer leaves the draft available for authorized review. [Implementation](https://github.com/nirzaf/AuditSphere/commit/8ce0a3ec79ac4a0c51e6a07f3006ed8e54d8ffc7)
- **Calculated run approval.** Overlapping reviews retain the first approval and its exact run manifest. [Implementation](https://github.com/nirzaf/AuditSphere/commit/d3f1db7b4509a5037dcd97c10b1c2198483309e2)

## Verified beta runs

Dates are UTC. Each outcome comes from the linked run's receipt. A verified no-op identifies the source that continued serving the beta. Use the run's independent verification evidence for full-regression status.

| Date | Requested source | Outcome | Improvements and scope | Evidence |
| --- | --- | --- | --- | --- |
| 2026-12-15 | `433671ac` | Deployed `433671ac` | [Regression fixture stabilization and beta rollout](#regression-fixture-stabilization-and-beta-rollout) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/49644740625) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/49637966851) · [Full verification](https://github.com/nirzaf/AuditSphere/actions/runs/49644844172) |
| 2026-12-02 | `b2d62a5f` | Deployed `b2d62a5f` | [Record section links and release recovery](#record-section-links-and-release-recovery) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46941556907) |
| 2026-12-02 | `cd20fc2b` | Deployed `cd20fc2b` | [Audit progress page reads](#audit-progress-page-reads) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46922790017) |
| 2026-12-02 | `d6d95972` | Deployed `d6d95972` | [Signed and archived engagements](#signed-and-archived-engagements) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46911601308) |
| 2026-12-02 | `3ecf2b23` | Deployed `3ecf2b23` | [Procedure review history](#procedure-review-history) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46900936201) |
| 2026-12-02 | `920ff6e7` | Deployed `920ff6e7` | [Early-stage audit progress](#early-stage-audit-progress) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46890932973) |
| 2026-12-02 | `ee9e4d8b` | Deployed `ee9e4d8b` | [Worker image preparation](#worker-image-preparation) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46881002291) |
| 2026-12-02 | `5e93caab` | Deployed `5e93caab` | [Task assignment and time review](#task-assignment-and-time-review) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46861303321) |
| 2026-12-02 | `22353840` | Deployed `22353840` | [Practice management and fieldwork](#practice-management-and-fieldwork) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46846467205) |
| 2026-12-02 | `fcd2df03` | Deployed `fcd2df03` | [Portfolio deadlines and exceptions](#portfolio-deadlines-and-exceptions) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46839053211) |
| 2026-12-02 | `b04aa2e1` | Deployed `b04aa2e1` | [Reusable PBC request packs](#reusable-pbc-request-packs) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46832523727) |
| 2026-12-02 | `3f7bfe34` | Deployed `3f7bfe34` | [Annual engagement renewals](#annual-engagement-renewals) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46825941707) |
| 2026-12-02 | `dc379174` | Deployed `dc379174` | [Consolidation concurrency and verified release notes](#consolidation-concurrency-and-release-notes) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46819700131) |
| 2026-12-02 | `d3f1db7b` | Deployed `d3f1db7b` | [Ownership, perimeter and calculated run approvals](#consolidation-authority-and-approval) | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46814481569) |
| 2026-12-02 | `ed30017c` | Deployed `ed30017c` | Membership writes recheck current group authority. After an uncertain response, the editor reconciles against the group that originally received the request. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46808991433) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46803310899) |
| 2026-12-02 | `5710e6f3` | Verified no-op at `5710e6f3` | Repair verified the active source, images and readiness through the existing transport. | [Repair run](https://github.com/nirzaf/AuditSphere/actions/runs/46803007060) |
| 2026-12-02 | `5710e6f3` | Deployed `5710e6f3` | Workspace navigation eligibility uses fewer database requests. Beta repair correctly extracts the previously verified image manifest. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46802224499) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46798312131) · [Full regression passed](https://github.com/nirzaf/AuditSphere/actions/runs/46802825921) |
| 2026-12-02 | `b59e6207` | Deployed `b59e6207` | Beta migration images can reuse the exact-source migration bundle from fast CI. | [Beta run, attempt 2](https://github.com/nirzaf/AuditSphere/actions/runs/46796363644) |
| 2026-12-02 | `ac181623` | Deployed `ac181623` | Archive review shows exact early-lock evidence and timing. Browser journeys cover responsive navigation in the portal and group workspaces. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46786034696) · [Full regression](https://github.com/nirzaf/AuditSphere/actions/runs/46786064135) |
| 2026-12-02 | `42699232` | Deployed `42699232` | Fast CI checks affected HTTP authentication boundaries in isolated PostgreSQL. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46779786627) |
| 2026-12-01 | `5a77ccb3` | Deployed `5a77ccb3` | Browser verification checks accounting preparation permissions for the engagement actually loaded. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46772617050) |
| 2026-12-01 | `839ce7ea` | Verified no-op at `33508798` | Recorded the task-first workspace design and observed browser and release verification. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46764467425) |
| 2026-12-01 | `33508798` | Deployed `33508798` | Access-grant denial checks run in the relevant fast CI lane. Agent guidance records the verified test ownership. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46763134592) |
| 2026-12-01 | `9eb34edf` | Deployed `9eb34edf` | Invoice tables show exact monetary values and support keyboard scrolling. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46755627293) |
| 2026-12-01 | `ad334026` | Deployed `ad334026` | Completion puts professional review gates and blockers ahead of supporting forms. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46748046727) |
| 2026-12-01 | `c68d62b2` | Deployed `c68d62b2` | Workspace navigation gained collapsible groups, a compact desktop rail, an accessible mobile drawer and a shortcut to Client progress. | [Beta run](https://github.com/nirzaf/AuditSphere/actions/runs/46740291696) · [Fast CI](https://github.com/nirzaf/AuditSphere/actions/runs/46734026139) |

## Maintaining the notes

Add a short entry for each improvement to its delivery slice. Describe what users or operators can now do and include the source or verification link when available. Keep entries clear of client records, credentials and internal diagnostic details.

Use the beta run summary and receipt as the release record once the rollout is healthy or a runtime-equivalent no-op is verified. Record the actual source, relevant checks, migration or data impact and independent full-regression status. Fold verified entries into the history during the next regular change so recording the receipt does not trigger another rollout.

- Client acceptance question evidence supports optional PDF, Word and image uploads with versioned history, scoped download and preview for supported formats. Source-requested attachments remain visible without blocking progression.
