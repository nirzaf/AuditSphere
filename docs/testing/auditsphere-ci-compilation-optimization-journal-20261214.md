# CI compilation optimization journal — 2026-12-14

This journal records reproducible measurements and implementation decisions for the CI compilation optimization. The live source and workflow state is in [`docs/execution/status.json`](../execution/status.json) under `ciCompilationOptimization20261214`; the [current-slice checkpoint](../execution/auditsphere-execution-current-slice.md) links here. Exact-source evidence is kept separate from targets and hypotheses.

## Baseline source and build

- Baseline source: `e149ccac236f6cb99200f1569e18ed911251044d` (`origin/master` when inspected).
- SDK: .NET `11.0.101`, pinned by `global.json`. EF Core is `11.0.1`; Npgsql EF provider is `11.0.0`.
- Workflow: [fast CI run 49252785993](https://github.com/nirzaf/AuditSphere/actions/runs/49252785993), `Build · .NET Release outputs`, Ubuntu `24.04`.
- Compile step: 1,009 seconds; `Time Elapsed 00:16:48.68`. The full job took 1,051 seconds. Restore took 2 seconds. Project graph used `--graphBuild --maxcpucount:1`, `BuildInParallel=true`, `UseSharedCompilation=false`, `RunAnalyzers=false`, and `CscEnvironment=DOTNET_PROCESSOR_COUNT=1`.
- The compile job provisioned 16 GiB temporary swap. Its host samples reached 99,628 KiB minimum `MemAvailable`; OOM counters and sampled `pswpin`/`pswpout` remained zero. The sampler did not record a compiler PID, process-tree RSS or swap total, so peak compiler memory and swap consumption are **unknown**. `/usr/bin/time` reported a child/wrapper maximum of 155,836 KiB and is not compiler-process evidence.

## Source-size and project timings

The exact Git tree was measured without checkout/build products:

| Source set | C# files | Bytes (decimal) |
|---|---:|---:|
| Infrastructure total | 805 | 408,629,903 (408.63 MB) |
| Migration source | 699 | 407,648,122 (407.65 MB) |
| Migration designer files | 331 | 402,352,774 (402.35 MB) |
| Infrastructure excluding migrations | 106 | 981,781 (0.98 MB) |

MSBuild Release project summary:

| Project | Cumulative project time |
|---|---:|
| AuditSphereOps.Infrastructure | 911,273 ms |
| AuditSphereOps.Application | 36,740 ms |
| AuditSphereOps.Domain.Tests | 24,954 ms |
| AuditSphereOps.E2E.Tests | 10,196 ms |
| AuditSphereOps.Api.Tests | 9,357 ms |
| AuditSphereOps.Api | 9,067 ms |
| AuditSphereOps.Worker | 2,375 ms |
| AuditSphereOps.Domain | 2,215 ms |
| AuditSphereOps.OpenApiEmitter | 1,988 ms |
| AuditSphereOps.MailEvidenceIssuer | 947 ms |

`CoreCompile` totaled 998,698 ms across 10 calls; `Csc` totaled 998,677 ms across 10 calls. These cumulative project/task timings are not wall-clock durations and may include overlapping or repeated target work. Infrastructure is the dominant confirmed compilation cost; migration source accounts for nearly all its source bytes. The timing data alone does not prove a particular Roslyn allocation or memory cause.

## Other pipeline measurements available at baseline

- Angular build-and-test job: 242 seconds for install, lint, production build and specs together; per-step breakdown was not retained.
- Exact-source release-verification build gate: 317 seconds, including artifact reuse, test-artifact staging, PostgreSQL cohort, EF drift and OpenAPI checks.
- Exact-source Release artifact: 465,009,101 bytes; upload step 7 seconds. API, Worker and migration bundle output sizes were 50,251,507; 39,018,344; and 46,140,404 bytes. The Angular browser output was 1,520,138 bytes.
- Hostinger image run [49256935105](https://github.com/nirzaf/AuditSphere/actions/runs/49256935105): API, migration and Worker build/push steps took 28, 26 and 24 seconds respectively. This records the existing image workflow, not a controlled before/after comparison.
- `docker build` cache/network breakdown, npm install versus Bun, per-spec Angular timing, test discovery/execution, artifact extraction and individual compiler/analyzer/source-generator timings were not separately measured in this baseline.

## Failure history and active verification

In the 30-day GitHub Actions sample (914 runs), release verification had 75 failed runs of 147; fast CI had 39 of 399; acceptance-image runs had 27 failures in the queried records. These are workflow outcomes, not a root-cause rate. Repeated failed job categories included Domain, both API shards, and E2E shards; aggregate contract failures can simply propagate upstream failures. The per-run log review is summarized in the status ledger.

The exact-source full run [49262831474](https://github.com/nirzaf/AuditSphere/actions/runs/49262831474) was active at the initial inspection. API group 1 failed the existing 3 GiB process-tree RSS guard by 20,860,928 bytes in `TenantSetupMetadataApiTests.ExactReviewCsrfReceiptRecoveryRevocationAndRetainedMigrationAreEnforced`; this is a guard trip, not a kernel OOM. API group 0 had a separate SQLSTATE `55000` exception-type assertion mismatch during a retained-evidence downgrade refusal. Domain and four E2E jobs were still running at that observation. The run must be read to terminal state before it is treated as complete evidence.

## Diagnostic method and next decision

The diagnostic workflow input is verification-only and runs on the candidate branch. It records fixed-field samples every 30 seconds from the actual build process tree (RSS and process count), host available RAM, swap, OOM/VM events, CPU and disk. It also records `/usr/bin/time -v`, a temporary MSBuild binary log, detailed compiler/analyzer output and MSBuild project/target/task summaries. Raw build logs and binary logs remain on the runner and are deleted before artifacts are uploaded; only reviewed numeric summaries and resource samples are retained.

Run one diagnostic at the same SDK, dependencies, runner class, Release graph and compiler settings as the baseline. Compare queue time separately from compile time. Use measured project/target timings and process-tree RSS before changing the migration graph. The working hypothesis is that migration metadata drives Infrastructure compile cost; it is not evidence that compiler memory exhaustion caused the runner disconnect. Any migration-assembly split must preserve every migration identifier and operation, model snapshot, upgrade path, audit evidence and PostgreSQL schema. Do not remove temporary swap until an equivalent clean build without swap demonstrates sufficient memory headroom.

## Performance targets

The requested targets are incremental backend build under 60 seconds, clean backend build under 5 minutes, routine PR CI under 5 minutes, full verification under 15 minutes, zero temporary compiler swap, peak compiler memory under 5 GB, and no loss of test/security coverage. Baseline does not meet the clean-build, swap or full-verification targets; incremental build and peak compiler memory have no comparable baseline yet. No before/after improvement is claimed in this initial checkpoint.
