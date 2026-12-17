# Complete API process-isolation gate

This is process-lifetime containment, not a change to production rate limiting. It
preserves the complete suite. The API test-shard 3 GiB process-tree RSS value is a
warning-only telemetry threshold: the runner retains peak and process accounting but
does not stop a shard or database-template warmup for crossing it. Shard timeouts,
owned-process cleanup, exact assignment and complete passing-result checks remain enforced. VSTest runs one test collection at a
time within each API testhost; independent API runner groups still run on separate
isolated GitHub runners.

The release job first verifies the existing same-run, exact-source build artifact.
The helper hashes the restored outputs, SDK runner and source, compiles two small
helpers using the pinned SDK and already restored xUnit assemblies, and retains
their sources, discovery inventories and every command log. No package is added.

`Discover.cs` calls xUnit 2's public discovery API with theory pre-enumeration. It
retains actual collection memberships and exact xUnit IDs. Custom frameworks,
deferred/error/custom cases, skipped rows and unsupported runner configuration fail
closed. `VsDiscover.cs` calls the pinned SDK's VSTest TranslationLayer API and joins
its exact test GUIDs using the adapter's `XunitTestCaseUniqueID` property. Both full
sets and class/method/display metadata must agree bijectively. Display strings are
never used to invent an identity or split theory methods.

Partitioning canonicalizes actual discovered collection memberships, keeps each
collection (and thus class/collection fixtures) together, and permits at most 24
rows and one collection per shard. Each collection runs in its own fresh testhost
process. The statement review, GL completeness and
accounting analysis review collections run separately after their combined shard
exceeded the RSS limit. The dedicated GL completeness shard also exceeded the
limit when it ran the historical-schema migration with the current-schema cases.
The migration case loads both schema versions and now lives in a separate test
class and process. An oversized collection fails the run.
Every discovered ID must be assigned exactly once.
Only one shard process runs at a time per runner group, avoiding cross-process
database-template initialization races. xUnit collection parallelism is disabled in
the VSTest runsettings to avoid overlapping memory-heavy database fixtures inside a testhost. Exact-source release-verification run
48962468864 then showed that serial collections still retained host/model graphs in
the same testhost and crossed the 3 GiB ceiling. One collection per shard now releases
those graphs when the process exits. Each fresh process rediscovers and
exactly matches the frozen VSTest inventory, then passes the actual discovered
TestCase objects to RunTests.

Exact-source run 49232692311 measured process-group peaks of 3,229,675,520 bytes
for the two-case `AnalyticalPreparationApiTests` collection and 3,247,628,288
bytes for the three-case `WorkflowEvidenceApiTests` collection. Under the then-active
hard 3 GiB policy, each group was drained after the RSS guard stopped it; the largest child held 2.96 GiB and
2.98 GiB respectively. The runner was killed before it could emit complete
per-case events, so these measurements identify the two memory-sensitive
collections, not one specific test as the sole cause. All five cases are
collection-fixture-free and now receive separate processes. Source inspection
also found cross-role `WebApplicationFactory` instances kept alive together in
two workflow-evidence tests. Their staff, outsider and disabled-feature hosts
are now disposed immediately after their assertions, without reducing the
authorization or tenant-isolation checks. The original test databases and
factory hosts were already disposed at test end; this bounds their overlapping
lifetime and releases retained testhost/EF graphs between cases.

Linux `/proc` samples each owned process group's RSS and retains its high-water
measurement and process breakdown. Crossing 3 GiB emits a GitHub warning, including
during PostgreSQL migration-template warmup. The CI launcher does not override the
.NET GC hard-heap limit or require a fixed amount of available RAM before warmup.
Productive warmup, discovery and test execution have no project-defined elapsed-time
deadline. GitHub's platform limits still apply. The 15-minute VSTest blame-hang
setting remains for stuck test sessions, and the supervisor retains bounded cleanup
and cancellation checks. Nonzero exits, runtime failures and incomplete test evidence
still fail verification. All six API runner groups build their own database template.
The separate Hostinger PostgreSQL 19 role-bootstrap contract runs once in API runner
group 0, using the same image and script as before. All runner groups remain required.
Cleanup signals only each newly created process group, never unrelated dotnet or
database processes, and confirms the group has drained before proceeding. Mandatory
Linux-only owned-child deadline, cancellation and leader-exit/drain self-checks run
before discovery. A Mac smoke can verify runner/TRX behavior, but does not establish
that Linux supervisor proof. Process exit releases retained managed graphs.

Every shard needs successful runner completion, all-Passed exact-ID callbacks,
all-Passed TRX results, matching definitions/execution identities, consistent run
counters and no run errors. Missing, duplicated, unexpected, failed, skipped,
aborted or crashed tests fail the aggregate. Binary hashes are rechecked before
each shard and after execution. `coverage.json` begins FAILED and becomes PASSED
only after exact complete coverage. The existing always-upload TRX artifact retains
inventory, assignments, provenance, hashes, helper source, per-shard logs/TRX/events
and aggregate manifest, including on failure. Existing non-API gates are unchanged.

The full release collector validates those retained shard results against the SDK and
target framework from the resolved source checkout. It counts the API cohort only
after all canonical shards and their evidence reconcile. Domain and E2E still use
their existing top-level TRX artifacts.

Pure protocol tests: `python3 -m unittest discover -s scripts/release -p test_ci_api_test_shards.py`.
Full API execution remains CI-only. Discovery/protocol checks are not a full-suite
pass or deployment evidence.
