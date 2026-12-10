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

An ignored local snapshot contains a prior audit record for source commit `13407156`, dated 2026-10-08, with 96 rows and 15 current-disposition entries. It predates the inspected master and Revision 2.3 adoption; it was not copied into the current task board or treated as current implementation evidence. Its presence does not resolve the missing current per-item audit.

Accordingly, this record does not enumerate verified module implementation gaps. Their current state is **not audited** until the missing code-audit source is produced from current code, contracts, models, UI behavior, and focused verification. Existing conflicting application behavior, if found in that audit, must be recorded as an implementation gap rather than allowed to override Revision 2.3.

## Verification and release boundary

Follow-up verification was run in the working tree based on master commit `4d68cb127d3ae9724dc899172133cc0cd790c543`; unrelated WU-015 application changes were not staged or included in this documentation scope.

| Check | Observed result |
|---|---|
| `python3 scripts/docs/build-task-board.py` | Regenerated 75 rows; `PARTIAL_SOURCE` retained because the per-item audit input is absent. |
| `python3 scripts/docs/validate-markdown-documentation.py` | PASS: 217 Markdown files, 22 canonical documents, 3,168 relative links, 612 backticked paths, zero deleted-path references. |
| `python3 scripts/docs/validate-markdown-filenames.py` | PASS: 217 files; 214 standardized, three documented exceptions; globally unique basenames. |
| `python3 scripts/docs/validate-narrative-metrics.py` | PASS: six protected narrative documents. |
| `python3 scripts/docs/build-task-board.py --check` | PASS: board matches available sources (`PARTIAL_SOURCE`). |
| `python3 docs/task_breakdown/tools/test_task_status.py` | PASS: 21 tests. |
| `python3 scripts/docs/verify-audit-program-source.py` | PASS: Word source hash, 20 ordered sections and 165 exact procedure paragraphs. |
| `python3 scripts/release/test_ci_change_scope.py` | PASS: 30 tests; documentation-only scope behavior remains fail-closed for runtime task-card changes. |
| `git diff --check` | PASS. |
| `dotnet test tests/AuditSphereOps.Api.Tests/AuditSphereOps.Api.Tests.csproj --no-restore -c Release --maxcpucount:1 --filter 'FullyQualifiedName~ProjectProgressReaderTests'` | BLOCKED before tests: `NU1903` treats `Microsoft.Bcl.Cryptography` 10.0.2 (GHSA-jhxf-6qff-p2jg) as a high-severity vulnerability. No warning suppression or stale `--no-build` test was used. |

The task reconciliation is **PARTIAL_SOURCE**, not complete: the current generated board still has 75 `NOT_AUDITED` code verdicts because the expected per-item code-audit JSON is absent. The 2026-11-28 forensic report is now explicitly historical and pinned to its audited commit; its findings have not been reused as current verdicts. A source-backed reconciliation against Revision 2.3 remains required before this assignment can be marked complete.

## CI/CD timing and optimization review

Exact GitHub run/job observations:

- Fast CI run [48450804837](https://github.com/nirzaf/AuditSphere/actions/runs/48450804837), SHA `e47462ee7240eafc0dc02c635c6b65f82c2176b7`, took 2h34m28s end to end. The .NET Release output job ran 32m08s and the clean Release fallback 1m49s; Angular took 3m23s and Docs Health 2m05s. The .NET job was created about two hours after the workflow began; the available evidence does not establish whether that delay was runner queueing or orchestration.
- Fast CI run [48476260805](https://github.com/nirzaf/AuditSphere/actions/runs/48476260805), exact `origin/master` SHA `2a2c8544fd07e4f2724324f8e3e0779566e59b60`, took 59m20s. The .NET Release output job ran 59m02s and ended with GitHub's generic hosted-runner communication-loss annotation. Runner logs were unavailable (HTTP 404), so the cause is unknown. The fallback was skipped and the image run [48483830629](https://github.com/nirzaf/AuditSphere/actions/runs/48483830629) was skipped.
- The README-only classifier change in this local master candidate is covered by the 30/30 scope-helper tests. README-only changes retain documentation checks while skipping unrelated application builds. This baseline-adoption candidate also edits `docs/task_breakdown/tasks/`, which is bundled runtime content, so full application checks are correctly retained. No end-to-end saving is claimed; the next master run should provide an exact-candidate timing for this full-gate scope.

No further cache, parallelism, runner-resource, timeout or retry change is justified by these observations. The measured bottleneck is the long .NET output job; the disconnected run does not establish a resource cause, and the earlier job-start delay has no confirmed cause. The next useful measurement is an exact-source run of this documentation-only candidate and a separately recorded job queue/start timeline. No test gate was weakened.

This slice does not authorize retained-data production deployment, database reset, live tenant action, or professional decisions. No application code or API contract changed; the task-card content is bundled runtime input. The focused API reader test is blocked by the existing package vulnerability above; exact-source CI must resolve whether the hosted environment can verify the candidate. Deployment is not claimed.

## Follow-up reconciliation (2026-12-10)

The API test blockage above is the result recorded at the original verification time, not the latest local result. A later, separate WU-015 working-tree continuation pinned `Microsoft.Bcl.Cryptography` to the patched 10.0.16 release, completed locked restore and the API vulnerability scan, and passed 48/48 WU-015 API tests against isolated PostgreSQL 19.0. Its source was uncommitted and included WU-015 changes, so it is not exact-commit CI or a release receipt; the detailed evidence remains in [the WU-015 continuation record](auditsphere-execution-wu015-authorization-continuation-20261210.md).

This documentation follow-up also corrected the README completion checklist to name Revision 2.3, removed the v2.2 source from the canonical package reading tables while retaining its explicit historical entry in the requirements index, and replaced the obsolete merge-codeword references in active completion and proposed UX guidance with the owner's natural-language authorization wording. The five canonical baseline files now refer to the requirements index for the single authority order. The v2.2 source, source-pinned traceability manifest, approved ADRs and historical task corpus were preserved because their provenance or consumers remain live.

Follow-up checks passed: documentation health (217 Markdown files, 22 canonical docs, 3,173 relative links, 612 backticked paths, zero deleted-path references); filename validation (217 files); narrative-metric validation (six documents); task-status helper tests (21/21); task-board generation and freshness. The generated board remains `PARTIAL_SOURCE` with 75 `NOT_AUDITED` code verdicts because its current per-item audit input is absent. That source-backed task reconciliation and the line-by-line classification of every tracked documentation artifact remain incomplete; no module completion verdicts are inferred.
