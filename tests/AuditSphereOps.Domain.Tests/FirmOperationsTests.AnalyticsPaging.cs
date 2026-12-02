using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;

namespace AuditSphereOps.Domain.Tests;

public sealed partial class FirmOperationsTests
{
  [Fact]
  public async Task ForecastUsesApprovedMinutesAndEffectiveCostRatesWithoutChangingTheLedger()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var own = await SeedAsync(pg);
    var foreign = await SeedAsync(pg);
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var partner = own.A("partner", "Partner");
    var manager = own.A("manager", "Manager");
    var staff = own.A("staff", "Staff");
    await using var db = new AuditSphereDbContext(pg.Options);
    var card = await PracticeTimeService.ReviseRateCardAsync(db, manager, new("Staff", "AUDIT", "QAR", 700m));
    Assert.True(card.Succeeded, card.Message);
    Assert.True((await PracticeTimeService.ApproveRateCardAsync(db, partner, card.Value)).Succeeded);
    var budget = await PracticeTimeService.ReviseBudgetAsync(db, manager,
      new(own.EngagementId, "QAR", [new("Staff", "AUDIT", 210, BudgetPhases.Fieldwork)]));
    Assert.True(budget.Succeeded, budget.Message);
    Assert.True((await PracticeTimeService.ApproveBudgetAsync(db, partner, budget.Value)).Succeeded);
    var task = await EngagementWorkflowTaskService.CreateAsync(db, manager, own.EngagementId,
      new("Forecast fieldwork", WorkflowTaskPhases.AuditFieldwork, 1, AssigneeUserId: own.U["staff"].Id,
        PlannedEffortMinutes: 240, AssignedRole: StaffingLevels.StaffAssociate, IdempotencyKey: Guid.NewGuid()));
    Assert.True(task.Succeeded, task.Message);
    var entry = await PracticeTimeService.SaveTimeDraftAsync(db, staff,
      new(task.Value, today.AddDays(-1), 540, 60, "Staff", "AUDIT", Currency: "QAR"));
    Assert.True(entry.Succeeded, entry.Message);
    Assert.True((await PracticeTimeService.SubmitTimeAsync(db, staff, entry.Value)).Succeeded);
    Assert.True((await PracticeTimeService.ApproveTimeAsync(db, manager, entry.Value)).Succeeded);
    Assert.True((await PracticeAnalyticsQuery.RecordCostRateAsync(db, partner, own.U["staff"].Id, 100m, "QAR", today.AddDays(-1))).Succeeded);
    Assert.True((await PracticeAnalyticsQuery.RecordCostRateAsync(db, partner, own.U["staff"].Id, 150m, "QAR", today)).Succeeded);
    EngagementActivationReviewSeed.LinkFeeAgreement(db, own.FirmId, own.ClientId, own.EngagementId,
      own.U["partner"].Id, FeeMilestoneStates.Planned, "AccountingOnly");
    await db.SaveChangesAsync();

    var ownForecast = await PracticeAnalyticsQuery.ForecastAsync(db, partner, null);
    Assert.True(ownForecast.Succeeded, ownForecast.Message);
    var forecast = Assert.Single(ownForecast.Value!.Items);
    Assert.Equal(own.EngagementId, forecast.EngagementId);
    Assert.NotEqual(foreign.EngagementId, forecast.EngagementId);
    Assert.Equal(60, forecast.ApprovedMinutesToDate);
    Assert.Equal(180, forecast.RemainingMinutes);
    Assert.Equal("QAR", forecast.Currency);
    Assert.Equal(450m, forecast.CostToComplete);
    Assert.Equal(550m, forecast.ProjectedStaffCost);
    Assert.Equal(19450m, forecast.ProjectedContribution);
    Assert.Equal(30, forecast.BudgetOverrunMinutes);
    Assert.Equal(new ForecastResource(StaffingLevels.StaffAssociate, 180, 0, 0), Assert.Single(forecast.Resources));
    Assert.Equal(ErrorCodes.ScopeDenied, (await PracticeAnalyticsQuery.ForecastAsync(db, staff, null)).ErrorCode);

    var unstaffed = await EngagementWorkflowTaskService.CreateAsync(db, manager, own.EngagementId,
      new("Unstaffed forecast work", WorkflowTaskPhases.AuditFieldwork, 2, PlannedEffortMinutes: 60,
        AssignedRole: StaffingLevels.SeniorAuditor, IdempotencyKey: Guid.NewGuid()));
    Assert.True(unstaffed.Succeeded, unstaffed.Message);
    var incomplete = await PracticeAnalyticsQuery.ForecastAsync(db, partner, null);
    var withoutStaff = Assert.Single(incomplete.Value!.Items);
    Assert.Equal(240, withoutStaff.RemainingMinutes);
    Assert.Null(withoutStaff.ProjectedStaffCost);
    Assert.Null(withoutStaff.ProjectedContribution);
    Assert.Contains("MISSING_ASSIGNMENTS", withoutStaff.Limitations);
    Assert.Equal(60, Assert.Single(withoutStaff.Resources, r => r.Role == StaffingLevels.SeniorAuditor).UnstaffedMinutes);

    var unplanned = await PracticeTimeService.CreateTaskAsync(db, manager,
      new("Unestimated work", own.ClientId, own.EngagementId, own.U["staff"].Id));
    Assert.True(unplanned.Succeeded, unplanned.Message);
    var noEstimate = Assert.Single((await PracticeAnalyticsQuery.ForecastAsync(db, partner, null)).Value!.Items);
    Assert.Null(noEstimate.RemainingMinutes);
    Assert.Null(noEstimate.BudgetOverrunMinutes);
    Assert.Contains("MISSING_ESTIMATES", noEstimate.Limitations);
    Assert.Empty(db.InvoiceLines);
    Assert.Empty(db.ReceiptAllocations);
  }

  [Fact]
  public async Task Analytics_PagesFirmEconomicsWithoutChangingPeriodSummaryOrLeakingAnotherFirm()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var world = await SeedAsync(pg);
    var foreign = await SeedAsync(pg);
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var second = Guid.NewGuid();
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.Engagements.Add(new Engagement
      {
        Id = second, FirmId = world.FirmId, PracticeClientId = world.ClientId,
        ServiceRoute = "FinancialStatementAudit", ServiceProfileId = "synthetic-paging",
        PeriodStart = $"{today.Year}-01-01", PeriodEnd = $"{today.Year}-12-31",
        Status = "Active", ProfessionalWorkBlocked = false, CreatedAt = DateTimeOffset.UtcNow
      });
      await db.SaveChangesAsync();
    }
    var startMinute = 540;
    async Task AddTime(World owner, Guid engagementId)
    {
      await using var db = new AuditSphereDbContext(pg.Options);
      var task = await PracticeTimeService.CreateTaskAsync(db, owner.A("manager", "Manager"),
        new CreateTaskRequest("Synthetic analytics task", owner.ClientId, engagementId, owner.U["staff"].Id, DueDate: today));
      Assert.True(task.Succeeded, task.Message);
      var draft = await PracticeTimeService.SaveTimeDraftAsync(db, owner.A("staff", "Staff"),
        new SaveTimeDraftRequest(task.Value, today, startMinute, 60, "Staff", "AUDIT", PracticeTimeStates.NonBillable, "Synthetic preparation"));
      Assert.True(draft.Succeeded, draft.Message);
      startMinute += 60;
      Assert.True((await PracticeTimeService.SubmitTimeAsync(db, owner.A("staff", "Staff"), draft.Value)).Succeeded);
      Assert.True((await PracticeTimeService.ApproveTimeAsync(db, owner.A("manager", "Manager"), draft.Value)).Succeeded);
    }
    await AddTime(world, world.EngagementId);
    await AddTime(world, second);
    await AddTime(foreign, foreign.EngagementId);
    await using var query = new AuditSphereDbContext(pg.Options);
    var first = await PracticeAnalyticsQuery.GetAsync(query, world.A("partner", "Partner"), today, today,
      page: new PracticeAnalyticsPageRequest(PageSize: 1));
    Assert.True(first.Succeeded, first.Message);
    Assert.True(first.Value!.HasMoreEngagements);
    Assert.Equal(1, first.Value.EngagementPageSize);
    var firstRow = Assert.Single(first.Value.Engagements);
    Assert.Equal(firstRow.EngagementId, first.Value.NextEngagementId);
    var next = await PracticeAnalyticsQuery.GetAsync(query, world.A("partner", "Partner"), today, today,
      page: new PracticeAnalyticsPageRequest(first.Value.NextEngagementId, 1));
    Assert.True(next.Succeeded, next.Message);
    Assert.False(next.Value!.HasMoreEngagements);
    Assert.Null(next.Value.NextEngagementId);
    var secondRow = Assert.Single(next.Value.Engagements);
    Assert.NotEqual(firstRow.EngagementId, secondRow.EngagementId);
    Assert.Equal(new[] { world.EngagementId, second }.Order(), new[] { firstRow.EngagementId, secondRow.EngagementId }.Order());
    Assert.Equal(2, first.Value.Milestones.Due);
    Assert.Equal(first.Value.Milestones, next.Value.Milestones);
    Assert.Equal(first.Value.Workload, next.Value.Workload);
    Assert.Equal(first.Value.Departments, next.Value.Departments);
    var invalid = await PracticeAnalyticsQuery.GetAsync(query, world.A("partner", "Partner"), today, today,
      page: new PracticeAnalyticsPageRequest(PageSize: 101));
    Assert.False(invalid.Succeeded);
    Assert.Equal("analytics.invalid-page", invalid.ErrorCode);
  }
}
