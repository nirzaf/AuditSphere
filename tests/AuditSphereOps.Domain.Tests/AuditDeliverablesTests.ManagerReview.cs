using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace AuditSphereOps.Domain.Tests;

public sealed partial class AuditDeliverablesTests
{
  [Fact(DisplayName = "Procedure review inbox refuses its page when reviewer grant is revoked after hierarchy read")]
  public async Task ProcedureReviewInbox_RechecksScopeAfterReviewCandidateMaterialization()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var reviewer = w.A("manager", "Manager");
    await using (var positiveDb = new AuditSphereDbContext(pg.Options))
    {
      var positive = await ProcedureReviewInboxQuery.GetAsync(positiveDb, reviewer, new ProcedureReviewInboxRequest());
      Assert.True(positive.Succeeded, positive.Message);
      Assert.Contains(positive.Value!.Reviews, x => x.ResultId == w.ResultId);
    }

    var revocation = new RevokeReviewInboxGrantAfterHierarchyRead(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == w.FirmId && x.UserId == reviewer.UserId &&
        x.Role == "Manager" && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(revocation).Options;
    await using var readDb = new AuditSphereDbContext(options);
    revocation.Arm();
    var result = await ProcedureReviewInboxQuery.GetAsync(readDb, reviewer, new ProcedureReviewInboxRequest());

    Assert.True(revocation.HierarchyRowsLoaded,
      "The per-engagement reviewer hierarchy must be read before the scoped grant is revoked.");
    Assert.True(revocation.Fired, "The grant must be revoked during final inbox authorization.");
    Assert.True(revocation.RevokedGrantCount > 0);
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
    Assert.Null(result.Value);
  }

  private sealed class RevokeReviewInboxGrantAfterHierarchyRead(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, hierarchyRowsLoaded, fired, revokedGrantCount;
    public bool HierarchyRowsLoaded => Volatile.Read(ref hierarchyRowsLoaded) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref hierarchyRowsLoaded, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains(
          "engagement_staff_assignments", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref hierarchyRowsLoaded, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && HierarchyRowsLoaded &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  [Fact]
  public async Task ManagerReviewSummaryUsesCurrentCompletionFactsAndStableRedactedBlockers()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);

    var result = await ManagerReviewSummaryQuery.GetAsync(db, w.A("manager", "Manager"), w.EngagementId);

    Assert.True(result.Succeeded, result.Message);
    Assert.Equal(1, result.Value!.ApplicableProcedures);
    Assert.Equal(1, result.Value.ProceduresNeedingReview);
    Assert.Equal("NOT_GENERATED", result.Value.SummaryReviewMemorandumState);
    Assert.False(result.Value.PartnerHandoffReady);
    Assert.Contains(result.Value.Blockers, x => x.Code == "procedure-review-required" && x.Count == 1);
    Assert.DoesNotContain(result.Value.Blockers, x => x.Label.Contains(w.ProcedureId.ToString(), StringComparison.Ordinal));
  }

  [Fact(DisplayName = "Manager review summary refuses data if reviewer scope is revoked during its multi-query read")]
  public async Task ManagerReviewSummary_RechecksAuthorityAfterCompletionAndSrmReads()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.A("manager", "Manager");
    var revocation = new RevokeManagerSummaryGrantAfterDeliverableRead(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == w.FirmId && x.UserId == manager.UserId &&
        x.Role == "Manager" && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(revocation).Options;
    await using var readDb = new AuditSphereDbContext(options);
    revocation.Arm();

    var result = await ManagerReviewSummaryQuery.GetAsync(readDb, manager, w.EngagementId);

    Assert.True(revocation.DeliverableReadCompleted,
      "The completion facts and latest SRM projection must be read before the final authority check.");
    Assert.True(revocation.Fired, "The Manager grant must be revoked during the final authority check.");
    Assert.True(revocation.RevokedGrantCount > 0);
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
    Assert.Null(result.Value);
  }

  private sealed class RevokeManagerSummaryGrantAfterDeliverableRead(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, deliverableReadCompleted, fired, revokedGrantCount;
    public bool DeliverableReadCompleted => Volatile.Read(ref deliverableReadCompleted) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref deliverableReadCompleted, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains("audit_deliverables", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref deliverableReadCompleted, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && DeliverableReadCompleted &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  [Fact]
  public async Task ChangesRequiredReviewCreatesOneLinkedOperationalReworkTaskWithoutChangingReviewAuthority()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    var reviewer = w.A("senior", "Senior");

    var reviewCount = await db.AuditProcedureReviews.CountAsync(x => x.FirmId == w.FirmId);
    var taskCount = await db.WorkTasks.CountAsync(x => x.FirmId == w.FirmId);
    var resultStatus = await db.AuditProcedureResults.AsNoTracking().Where(x => x.Id == w.ResultId)
      .Select(x => x.Status).SingleAsync();
    foreach (var blankComment in new string?[] { null, "", "   " })
    {
      var refused = await AuditProgramService.ReviewResultAsync(db, reviewer,
        new ReviewProcedureResultRequest(w.ResultId, AuditProcedureReviewDecisions.ChangesRequired, blankComment),
        createWorkflowReworkTask: true);
      Assert.False(refused.Succeeded);
      Assert.Equal(ErrorCodes.AuditPlanning.Invalid, refused.ErrorCode);
      Assert.Equal(reviewCount, await db.AuditProcedureReviews.CountAsync(x => x.FirmId == w.FirmId));
      Assert.Equal(taskCount, await db.WorkTasks.CountAsync(x => x.FirmId == w.FirmId));
      Assert.Equal(resultStatus, await db.AuditProcedureResults.AsNoTracking().Where(x => x.Id == w.ResultId)
        .Select(x => x.Status).SingleAsync());
    }

    var unlinkedInbox = await ProcedureReviewInboxQuery.GetAsync(db, reviewer, new ProcedureReviewInboxRequest());
    Assert.True(unlinkedInbox.Succeeded, unlinkedInbox.Message);
    var unlinkedReview = Assert.Single(unlinkedInbox.Value!.Reviews);
    Assert.Equal(w.ResultId, unlinkedReview.ResultId);
    Assert.Equal(w.ProcedureId, unlinkedReview.ProcedureId);

    var preparerInbox = await ProcedureReviewInboxQuery.GetAsync(db, w.A("associate", "Staff"),
      new ProcedureReviewInboxRequest());
    Assert.False(preparerInbox.Succeeded);

    const string reviewComment = "Reconcile the sample exception to source evidence.";
    var decision = await AuditProgramService.ReviewResultAsync(db, reviewer,
      new ReviewProcedureResultRequest(w.ResultId, AuditProcedureReviewDecisions.ChangesRequired, reviewComment),
      createWorkflowReworkTask: true);

    Assert.True(decision.Succeeded, decision.Message);
    var task = await db.WorkTasks.SingleAsync(x => x.FirmId == w.FirmId && x.EngagementId == w.EngagementId);
    var binding = await db.WorkflowTaskBindings.SingleAsync(x => x.FirmId == w.FirmId && x.EngagementId == w.EngagementId);
    Assert.Equal(w.U["associate"].Id, task.AssigneeUserId);
    Assert.Equal(WorkflowTaskPhases.AuditFieldwork, binding.Phase);
    Assert.Contains(w.ProcedureId.ToString("N"), binding.SourceKey, StringComparison.Ordinal);
    Assert.Equal(AuditProcedureReviewDecisions.ChangesRequired,
      await db.AuditProcedureReviews.Where(x => x.AuditProcedureResultId == w.ResultId).Select(x => x.Decision).SingleAsync());

    var linkedReviewInbox = await ProcedureReviewInboxQuery.GetAsync(db, reviewer, new ProcedureReviewInboxRequest());
    Assert.True(linkedReviewInbox.Succeeded, linkedReviewInbox.Message);
    Assert.Empty(linkedReviewInbox.Value!.Reviews);

    var changesRequired = await WorkflowTaskQueueQuery.GetAsync(db, w.A("associate", "Staff"),
      new WorkflowTaskQueueRequest("CHANGES_REQUIRED", IncludeSummary: true));
    Assert.True(changesRequired.Succeeded, changesRequired.Message);
    var changeRow = Assert.Single(changesRequired.Value!.Tasks);
    Assert.Equal(task.Id, changeRow.TaskId);
    Assert.Equal(AuditProcedureResultStatuses.ChangesRequired, changeRow.ReviewState);
    Assert.Equal(reviewComment, changeRow.ReviewComment);
    Assert.Equal("1", Assert.Single(changesRequired.Value.Summary!.Counts, x => x.View == "CHANGES_REQUIRED").Count);
    Assert.Equal("0", Assert.Single(changesRequired.Value.Summary.Counts, x => x.View == "UNDER_REVIEW").Count);

    var summary = await ManagerReviewSummaryQuery.GetAsync(db, w.A("manager", "Manager"), w.EngagementId);
    Assert.True(summary.Succeeded, summary.Message);
    Assert.False(summary.Value!.PartnerHandoffReady);
    Assert.Equal(1, summary.Value.ProceduresNeedingReview);
    Assert.Contains(summary.Value.Blockers, x => x.Code == "procedure-review-stale");

    var replay = await AuditProgramService.ReviewResultAsync(db, reviewer,
      new ReviewProcedureResultRequest(w.ResultId, AuditProcedureReviewDecisions.ChangesRequired, "Reconcile the sample exception to source evidence."),
      createWorkflowReworkTask: true);
    Assert.Equal(AuditSphereOps.Domain.Shared.ErrorCodes.ProtectedState, replay.ErrorCode);
    Assert.Equal(1, await db.WorkTasks.CountAsync(x => x.FirmId == w.FirmId && x.EngagementId == w.EngagementId));
    Assert.Equal(1, await db.AuditProcedureReviews.CountAsync(x => x.AuditProcedureResultId == w.ResultId));

    var resubmission = await AuditProgramService.SubmitResultAsync(db, w.A("associate", "Staff"),
      new SubmitProcedureResultRequest(w.ProcedureId, w.InputGeneration, "Reworked the sample against source evidence.",
        "{\"result\":\"PASS\"}", ["source:updated-sample"], "Updated evidence addresses the review comment."));
    Assert.True(resubmission.Succeeded, resubmission.Message);
    var clearedQueue = await WorkflowTaskQueueQuery.GetAsync(db, w.A("associate", "Staff"),
      new WorkflowTaskQueueRequest("CHANGES_REQUIRED"));
    Assert.True(clearedQueue.Succeeded, clearedQueue.Message);
    Assert.Empty(clearedQueue.Value!.Tasks);

    var underReview = await WorkflowTaskQueueQuery.GetAsync(db, w.A("associate", "Staff"),
      new WorkflowTaskQueueRequest("UNDER_REVIEW", IncludeSummary: true));
    Assert.True(underReview.Succeeded, underReview.Message);
    var reviewRow = Assert.Single(underReview.Value!.Tasks);
    Assert.Equal(task.Id, reviewRow.TaskId);
    Assert.Equal("UNDER_REVIEW", reviewRow.ReviewState);
    Assert.Equal(reviewComment, reviewRow.ReviewComment);
    Assert.Equal("0", Assert.Single(underReview.Value.Summary!.Counts, x => x.View == "CHANGES_REQUIRED").Count);
    Assert.Equal("1", Assert.Single(underReview.Value.Summary.Counts, x => x.View == "UNDER_REVIEW").Count);

    var resubmittedInbox = await ProcedureReviewInboxQuery.GetAsync(db, reviewer, new ProcedureReviewInboxRequest());
    Assert.True(resubmittedInbox.Succeeded, resubmittedInbox.Message);
    Assert.Empty(resubmittedInbox.Value!.Reviews);

    // A later correction can be reviewed while operational rework automation is disabled.
    // The historical task must not hide a new submission that it no longer represents.
    var secondCorrection = await AuditProgramService.ReviewResultAsync(db, reviewer,
      new ReviewProcedureResultRequest(resubmission.Value!.AuditProcedureResultId,
        AuditProcedureReviewDecisions.ChangesRequired, "Resolve the remaining source discrepancy."),
      createWorkflowReworkTask: false);
    Assert.True(secondCorrection.Succeeded, secondCorrection.Message);
    var repeatedChanges = await WorkflowTaskQueueQuery.GetAsync(db, w.A("associate", "Staff"),
      new WorkflowTaskQueueRequest("CHANGES_REQUIRED", IncludeSummary: true));
    Assert.True(repeatedChanges.Succeeded, repeatedChanges.Message);
    var repeatedChange = Assert.Single(repeatedChanges.Value!.Tasks);
    Assert.Equal(task.Id, repeatedChange.TaskId);
    Assert.Equal("Resolve the remaining source discrepancy.", repeatedChange.ReviewComment);
    Assert.Equal("1", Assert.Single(repeatedChanges.Value.Summary!.Counts, x => x.View == "CHANGES_REQUIRED").Count);
    var secondResubmission = await AuditProgramService.SubmitResultAsync(db, w.A("associate", "Staff"),
      new SubmitProcedureResultRequest(w.ProcedureId, w.InputGeneration, "Both source discrepancies reconciled.",
        "{\"result\":\"PASS\"}", ["source:second-corrected-sample"], "Second correction is ready for independent review."));
    Assert.True(secondResubmission.Succeeded, secondResubmission.Message);
    var laterInbox = await ProcedureReviewInboxQuery.GetAsync(db, reviewer, new ProcedureReviewInboxRequest());
    Assert.True(laterInbox.Succeeded, laterInbox.Message);
    var laterReview = Assert.Single(laterInbox.Value!.Reviews);
    Assert.Equal(secondResubmission.Value!.AuditProcedureResultId, laterReview.ResultId);
    Assert.Equal(3, laterReview.Revision);
    var historicalTaskQueue = await WorkflowTaskQueueQuery.GetAsync(db, reviewer,
      new WorkflowTaskQueueRequest("UNDER_REVIEW"));
    Assert.True(historicalTaskQueue.Succeeded, historicalTaskQueue.Message);
    Assert.Empty(historicalTaskQueue.Value!.Tasks);
    Assert.Equal(1, await db.WorkTasks.CountAsync(x => x.FirmId == w.FirmId && x.EngagementId == w.EngagementId));

    // Re-enabling automation gives the next rejected revision its own task. The old task
    // remains historical, but must not duplicate the current correction or its summary count.
    var thirdCorrection = await AuditProgramService.ReviewResultAsync(db, reviewer,
      new ReviewProcedureResultRequest(secondResubmission.Value!.AuditProcedureResultId,
        AuditProcedureReviewDecisions.ChangesRequired, "Confirm the final source cross-reference."),
      createWorkflowReworkTask: true);
    Assert.True(thirdCorrection.Succeeded, thirdCorrection.Message);
    var latestChanges = await WorkflowTaskQueueQuery.GetAsync(db, w.A("associate", "Staff"),
      new WorkflowTaskQueueRequest("CHANGES_REQUIRED", IncludeSummary: true));
    Assert.True(latestChanges.Succeeded, latestChanges.Message);
    var latestChange = Assert.Single(latestChanges.Value!.Tasks);
    Assert.NotEqual(task.Id, latestChange.TaskId);
    Assert.Equal("Confirm the final source cross-reference.", latestChange.ReviewComment);
    Assert.Equal("1", Assert.Single(latestChanges.Value.Summary!.Counts, x => x.View == "CHANGES_REQUIRED").Count);
    Assert.Equal(w.ResultId, (await db.WorkflowTaskBindings.SingleAsync(x => x.Id == binding.Id)).ReviewProcedureResultId);
    Assert.Equal(2, await db.WorkTasks.CountAsync(x => x.FirmId == w.FirmId && x.EngagementId == w.EngagementId));
    var finalResubmission = await AuditProgramService.SubmitResultAsync(db, w.A("associate", "Staff"),
      new SubmitProcedureResultRequest(w.ProcedureId, w.InputGeneration, "Final source cross-reference confirmed.",
        "{\"result\":\"PASS\"}", ["source:final-cross-reference"], "Final correction is ready for independent review."));
    Assert.True(finalResubmission.Succeeded, finalResubmission.Message);
    var finalQueue = await WorkflowTaskQueueQuery.GetAsync(db, reviewer,
      new WorkflowTaskQueueRequest("UNDER_REVIEW", IncludeSummary: true));
    Assert.True(finalQueue.Succeeded, finalQueue.Message);
    Assert.Equal(latestChange.TaskId, Assert.Single(finalQueue.Value!.Tasks).TaskId);
    Assert.Equal("1", Assert.Single(finalQueue.Value.Summary!.Counts, x => x.View == "UNDER_REVIEW").Count);
    Assert.Empty((await ProcedureReviewInboxQuery.GetAsync(db, reviewer, new ProcedureReviewInboxRequest())).Value!.Reviews);

    var independentReview = await AuditProgramService.ReviewResultAsync(db, reviewer,
      new ReviewProcedureResultRequest(finalResubmission.Value!.AuditProcedureResultId, AuditProcedureReviewDecisions.Reviewed, null));
    Assert.True(independentReview.Succeeded, independentReview.Message);
    var reviewComplete = await WorkflowTaskQueueQuery.GetAsync(db, w.A("associate", "Staff"),
      new WorkflowTaskQueueRequest("UNDER_REVIEW"));
    Assert.True(reviewComplete.Succeeded, reviewComplete.Message);
    Assert.Empty(reviewComplete.Value!.Tasks);
  }
}
