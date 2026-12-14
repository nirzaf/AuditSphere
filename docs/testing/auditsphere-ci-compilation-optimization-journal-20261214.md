# CI compilation optimization journal — 2026-12-14

This journal records reproducible measurements and implementation decisions for the CI compilation optimization. The live source and workflow state is in [`docs/execution/status.json`](../execution/status.json) under `ciCompilationOptimization20261214`; the [current-slice checkpoint](../execution/auditsphere-execution-current-slice.md) links here. Exact-source evidence is kept separate from targets and hypotheses.

## Baseline source and build

- Baseline source: `e149ccac236f6cb99200f1569e18ed911251044d` (`origin/master` when inspected).
- SDK: .NET `11.0.101`, pinned by `global.json`. EF Core is `11.0.1`; Npgsql EF provider is `11.0.0`.
- Workflow: [fast CI run 49252785993](https://github.com/nirzaf/AuditSphere/actions/runs/49252785993), `Build · .NET Release outputs`, Ubuntu `24.04`.
- Compile step: 1,009 seconds; `Time Elapsed 00:16:48.68`. The full job took 1,051 seconds. Restore took 2 seconds. Project graph used `--graphBuild --maxcpucount:1`, `BuildInParallel=true`, `UseSharedCompilation=false`, `RunAnalyzers=false`, and `CscEnvironment=DOTNET_PROCESSOR_COUNT=1`.
- The compile job provisioned 16 GiB temporary swap. Its host samples reached 99,628 KiB minimum `MemAvailable`; OOM counters and sampled `pswpin`/`pswpout` remained zero. The sampler did not record a compiler PID, process-tree RSS or swap total, so peak compiler memory and swap consumption are **unknown**. `/usr/bin/time` reported a child/wrapper maximum of 155,836 KiB and is not compiler-process evidence.

## Controlled profile run

- Candidate diagnostic run: [49273614167](https://github.com/nirzaf/AuditSphere/actions/runs/49273614167), source `d1fdea259820ac2a5bb8de8f2bbc22318c4392eb`, completed successfully on Ubuntu `24.04` with SDK `11.0.101`. Product C# source matched baseline `e149`; the candidate only added profiling, documentation and workflow changes. Queue time from job start to compile start was 28 seconds. `dotnet restore` completed in 4 seconds. The instrumented Release build took 1,306.82 seconds (21:46.82); the whole .NET job took about 23 minutes. This was 298 seconds (29.5%) slower than the 1,009-second baseline compile. The profile added detailed logging, `ReportAnalyzer=true` and a binary log; this is not a controlled like-for-like duration comparison and no speedup is claimed.
- MSBuild project timings (cumulative project time; not all wall-clock slices are additive):

  | Project | Time |
  |---|---:|
  | Infrastructure | 1,121,970 ms |
  | Application | 70,686 ms |
  | Domain.Tests | 48,876 ms |
  | E2E.Tests | 19,243 ms |
  | API | 17,873 ms |
  | API.Tests | 15,867 ms |
  | Domain | 4,997 ms |
  | Worker | 2,203 ms |
  | OpenApiEmitter | 2,138 ms |
  | MailEvidenceIssuer | 2,133 ms |

  `CoreCompile` took 1,299,702 ms and `Csc` 1,299,668 ms across 10 calls. The temporary binary log had 42,128 event records and was removed on the runner; no raw binary log was uploaded. The task summary confirms the Infrastructure compilation is the bottleneck, but the data does not identify an individual source generator as a cause.
- Host telemetry confirms severe memory pressure during the compile: `MemAvailable` fell to 96,528 KiB (94.3 MiB), swap use peaked at 2,006 MiB of the 16 GiB temporary allocation, and `/proc/vmstat` recorded 573,750 pages out and 333,878 pages in by the last sample. Sampled OOM-kill counters remained zero. However, this profile exposed a defect in the process sampler: the reported process-tree peak was only 162,796 KiB while total host process RSS reached 16,098,136 KiB. MSBuild compiler workers were not descendants of the timed wrapper. Therefore **compiler process-tree peak RSS remains unknown**, and the `/usr/bin/time` maximum of 165,980 KiB is wrapper-only evidence. The sampler now includes workload process-group peers and reports the aggregate RSS of `dotnet` processes without reading command lines; it needs a fresh controlled run before peak compiler memory can be accepted.
- The compile completed in 21:46.82 with exit status 0. No compiler error or kernel OOM occurred. Near-zero available RAM and actual swap traffic establish memory pressure, not a kernel OOM. The large migration metadata remains the strongest size-correlated source hypothesis (402.35 MB of 408.63 MB Infrastructure C#), not a proven per-file allocation cause. Keep the swap gate until an equivalent clean build demonstrates adequate headroom.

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
| AuditSphereOps.Infrastructure | 911,142 ms |
| AuditSphereOps.Application | 36,620 ms |
| AuditSphereOps.Domain.Tests | 24,902 ms |
| AuditSphereOps.E2E.Tests | 10,153 ms |
| AuditSphereOps.Api.Tests | 9,316 ms |
| AuditSphereOps.Api | 8,930 ms |
| AuditSphereOps.Worker | 2,338 ms |
| AuditSphereOps.Domain | 2,135 ms |
| AuditSphereOps.OpenApiEmitter | 1,967 ms |
| AuditSphereOps.MailEvidenceIssuer | 911 ms |

`CoreCompile` totaled 998,698 ms across 10 calls; `Csc` totaled 998,677 ms across 10 calls. These cumulative project/task timings are not wall-clock durations and may include overlapping or repeated target work. Infrastructure is the dominant confirmed compilation cost; migration source accounts for nearly all its source bytes. The timing data alone does not prove a particular Roslyn allocation or memory cause.

## Other pipeline measurements available at baseline

- Angular build-and-test job: 242 seconds for install, lint, production build and specs together; per-step breakdown was not retained.
- Exact-source release-verification build gate: 317 seconds, including artifact reuse, test-artifact staging, PostgreSQL cohort, EF drift and OpenAPI checks.
- Exact-source Release artifact: 465,009,101 bytes; upload step 7 seconds. API, Worker and migration bundle output sizes were 50,251,507; 39,018,344; and 46,140,404 bytes. The Angular browser output was 1,520,138 bytes.
- Hostinger image run [49256935105](https://github.com/nirzaf/AuditSphere/actions/runs/49256935105): API, migration and Worker build/push steps took 28, 26 and 24 seconds respectively. This records the existing image workflow, not a controlled before/after comparison.
- `docker build` cache/network breakdown, npm install versus Bun, per-spec Angular timing, test discovery/execution, artifact extraction and individual compiler/analyzer/source-generator timings were not separately measured in this baseline.

## Failure history and active verification

In the 30-day GitHub Actions sample (914 runs), release verification had 75 failed runs of 147; fast CI had 39 of 399; acceptance-image runs had 27 failures in the queried records. Release job failures included Domain 35 times, API groups 1/2 and 2/2 24 times each, E2E shard 2 23 times, shards 1 and 3 22 times each, shard 4 17 times, and Angular 10 times. Fast-CI job failures included Angular 16, Release outputs 15, and Docs health 7 times. Acceptance-image failures included beta rollout/verification 10 times, image summary 6 times, worker image build 3 times, and migration image build 2 times. These job counts overlap within runs and are not root-cause counts; the 75 release-contract failures mostly propagate failed prerequisites. The 30-day metadata query did not retain every underlying test or compiler log, so the other categories remain unclassified until their source logs are reviewed.

The exact-source full run [49262831474](https://github.com/nirzaf/AuditSphere/actions/runs/49262831474) completed in 3,947 seconds (65m47s). The source-bound Release artifact was reused; the artifact job took 111 seconds. The Angular/full-spec job took 181 seconds and the contracts/publication job 156 seconds. Domain passed in 3,161 seconds. All E2E shards passed in 3,732 / 2,706 / 3,076 / 3,123 seconds; their durations show an 18% longest-to-mean imbalance and a 62m12s critical shard. The two API jobs failed after 604 and 469 seconds. API group 1 crossed the existing 3 GiB process-tree RSS guard by 20,860,928 bytes in the single-case shard for `ClientOffboardingCloseoutRecoveryApiTests.RecoveryRouteReturnsOnlyServerProvenTerminalNonCommitAfterArchiveRevisionAdvances`. The shard ran 129 seconds, drained its process group, and reported four processes: the largest was 2,975,780,864 bytes, with 266,305,536 bytes across the other three. This is a per-shard guard trip, not a kernel OOM or cross-test accumulation. The following `TenantSetupMetadataApiTests` case was not run because the API planner stopped after the guard failure. API group 0 had a separate SQLSTATE `55000` exception-type assertion mismatch during a retained-evidence downgrade refusal. The overall release contract failed because of these API jobs. This full verification is not green, and the 15-minute target is not met.

## Diagnostic method and next decision

The diagnostic workflow input is verification-only and runs on the candidate branch. It records fixed-field samples every 30 seconds from the build workload process scope, host available RAM, swap, OOM/VM events, CPU and disk. It also records `/usr/bin/time -v`, a temporary MSBuild binary log, compiler/analyzer output and MSBuild project/target/task summaries. Raw build logs and binary logs remain on the runner and are deleted before artifacts are uploaded; only reviewed numeric summaries and resource samples are retained. The first run revealed that a child-only process tree omitted detached MSBuild workers; the sampler now covers same-process-group peers and reports `dotnet` RSS separately so the next run can distinguish build-worker RSS from unrelated host usage.

The first controlled profile used the same SDK, dependency locks, runner class, Release graph and serial compiler settings as baseline, with diagnostic verbosity and binary logging added. Queue and compile intervals are recorded separately above. It confirms the Infrastructure project and `Csc` dominate compile time and shows memory pressure, but the sampler defect leaves process-level peak compiler RSS uncertain. Use the corrected process-scope sampler before testing the migration graph. Any migration-assembly split must preserve every migration identifier and operation, model snapshot, upgrade path, audit evidence and PostgreSQL schema. Do not remove temporary swap until an equivalent clean build without swap demonstrates sufficient memory headroom.

## Performance targets

The requested targets are incremental backend build under 60 seconds, clean backend build under 5 minutes, routine PR CI under 5 minutes, full verification under 15 minutes, zero temporary compiler swap, peak compiler memory under 5 GB, and no loss of test/security coverage. Baseline does not meet the clean-build, swap or full-verification targets; incremental build and peak compiler memory have no comparable baseline yet. No before/after improvement is claimed in this initial checkpoint.
