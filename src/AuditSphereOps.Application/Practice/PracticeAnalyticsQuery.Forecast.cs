using System.Data;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record ForecastResource(string Role, long KnownRemainingMinutes, long UnstaffedMinutes, int TasksWithoutEstimate);
public sealed record EngagementForecast(Guid EngagementId, string Label, string? Currency, long? RemainingMinutes,
  long? ApprovedMinutesToDate, decimal? CostToComplete, decimal? ProjectedStaffCost, decimal? ProjectedContribution,
  long? BudgetOverrunMinutes, IReadOnlyList<string> Limitations, IReadOnlyList<ForecastResource> Resources);
public sealed record PracticeForecastPage(DateOnly AsOfDateUtc, int PageSize, bool HasMore,
  Guid? NextEngagementId, IReadOnlyList<EngagementForecast> Items);

public static partial class PracticeAnalyticsQuery
{
  private const int ForecastPageSize = 25;
  private const int ForecastTaskLimit = 500;
  private const int ForecastTimeSummaryLimit = 2000;

  public static async Task<CommandResult<PracticeForecastPage>> ForecastAsync(IClientAccountingDbContext db, ActorContext actor,
    Guid? afterEngagementId, CancellationToken ct = default)
  {
    if (afterEngagementId == Guid.Empty)
      return CommandResult<PracticeForecastPage>.Fail("analytics.invalid-page", "Choose a valid engagement cursor.");
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<PracticeForecastPage>.Fail(ErrorCodes.GateBlocked, "Forecasting requires an independent read snapshot.");

    var firmId = actor.FirmId;
    var now = DateTimeOffset.UtcNow;
    var today = DateOnly.FromDateTime(now.UtcDateTime);
    PracticeForecastPage page;
    await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var auth = await AuthorizeReadAsync(db, actor, ct);
      if (!auth.Succeeded) return CommandResult<PracticeForecastPage>.Fail(auth.ErrorCode!, auth.Message!);
      var visible = db.Engagements.AsNoTracking().Where(e => e.FirmId == firmId && e.Status == "Active");
      if (afterEngagementId is { } after) visible = visible.Where(e => e.Id.CompareTo(after) > 0);
      var engagements = await (from engagement in visible
        join client in db.PracticeClients.AsNoTracking().Where(c => c.FirmId == firmId)
          on engagement.PracticeClientId equals client.Id
        orderby engagement.Id
        select new { engagement.Id, engagement.PracticeClientId,
          HasRecordedPlan = db.WorkTasks.Any(task => task.FirmId == firmId && task.ClientId == engagement.PracticeClientId &&
            task.EngagementId == engagement.Id && task.Status != PracticeTimeStates.TaskCancelled),
          Label = (client.CommercialName ?? client.LegalName) + " · " + engagement.ServiceRoute + " " + engagement.PeriodEnd })
        .Take(ForecastPageSize + 1).ToListAsync(ct);
      var more = engagements.Count > ForecastPageSize;
      if (more) engagements.RemoveAt(ForecastPageSize);
      var ids = engagements.Select(e => e.Id).ToArray();
      var selected = db.Engagements.AsNoTracking().Where(e => e.FirmId == firmId && ids.Contains(e.Id));
      var tasksForForecast = from task in db.WorkTasks.AsNoTracking()
        join activity in db.WorkflowTaskBindings.AsNoTracking() on new { task.FirmId, Id = task.Id, task.ClientId, task.EngagementId }
          equals new { activity.FirmId, Id = activity.WorkTaskId, ClientId = (Guid?)activity.ClientId, EngagementId = (Guid?)activity.EngagementId } into activities
        from binding in activities.DefaultIfEmpty()
        where task.FirmId == firmId && task.EngagementId != null &&
          (task.Status == PracticeTimeStates.TaskOpen || task.Status == PracticeTimeStates.TaskInProgress)
        let assignee = task.AssigneeUserId
        let staffed = db.Users.Any(u => u.Id == assignee && u.FirmId == firmId && !u.Disabled && u.UserKind == "Staff") &&
          db.RoleGrants.Any(grant => grant.FirmId == firmId && grant.UserId == assignee && grant.RevokedAt == null &&
            (grant.ExpiresAt == null || grant.ExpiresAt > now) &&
            ((grant.ClientId == null && grant.EngagementId == null) ||
             (grant.ClientId == task.ClientId && (grant.EngagementId == null || grant.EngagementId == task.EngagementId))))
        select new { task.Id, task.ClientId, task.EngagementId, AssigneeId = staffed ? assignee : null,
          Plan = binding == null ? null : binding.PlannedEffortMinutes, Role = binding == null ? null : binding.AssignedRole };
      var taskRows = await selected.SelectMany(e => tasksForForecast.Where(t => t.EngagementId == e.Id && t.ClientId == e.PracticeClientId)
        .OrderBy(t => t.Id).Take(ForecastTaskLimit + 1)).ToListAsync(ct);
      var taskIds = taskRows.Select(t => t.Id).ToArray();
      var approved = from time in db.TimeEntries.AsNoTracking()
        join engagement in selected on new { time.ClientId, time.EngagementId }
          equals new { ClientId = (Guid?)engagement.PracticeClientId, EngagementId = (Guid?)engagement.Id }
        where time.FirmId == firmId && time.Status == PracticeTimeStates.TimeApproved && time.WorkDate <= today
        select time;
      var approvedByTask = await approved.Where(t => taskIds.Contains(t.TaskId)).GroupBy(t => t.TaskId)
        .Select(g => new { TaskId = g.Key, Minutes = g.Sum(t => (long)t.DurationMinutes) })
        .ToDictionaryAsync(t => t.TaskId, t => t.Minutes, ct);
      var timeRows = await selected.SelectMany(e => approved.Where(t => t.EngagementId == e.Id)
        .GroupBy(t => new { t.EngagementId, t.UserId, t.WorkDate, t.Currency, t.BillableClassification })
        .Select(g => new { g.Key.EngagementId, g.Key.UserId, g.Key.WorkDate, g.Key.Currency, g.Key.BillableClassification,
          Minutes = g.Sum(t => (long)t.DurationMinutes) })
        .OrderBy(t => t.WorkDate).ThenBy(t => t.UserId).ThenBy(t => t.Currency).ThenBy(t => t.BillableClassification)
        .Take(ForecastTimeSummaryLimit + 1)).ToListAsync(ct);
      var assignees = taskRows.Where(t => t.AssigneeId.HasValue).Select(t => t.AssigneeId!.Value)
        .Concat(timeRows.Select(t => t.UserId)).Distinct().ToArray();
      var costRates = (await db.StaffCostRates.AsNoTracking().Where(r => r.FirmId == firmId &&
        r.EffectiveFrom <= today && assignees.Contains(r.UserId)).ToListAsync(ct)).ToLookup(r => r.UserId);
      var budgets = await db.EngagementBudgets.AsNoTracking().Where(b => b.FirmId == firmId &&
        b.Status == PracticeTimeStates.BudgetApproved && ids.Contains(b.EngagementId) &&
        !db.EngagementBudgets.Any(later => later.FirmId == firmId && later.EngagementId == b.EngagementId &&
          later.Status == PracticeTimeStates.BudgetApproved && later.Version > b.Version))
        .Select(b => new { b.EngagementId, b.Currency, Minutes = db.BudgetLines.Where(line => line.EngagementBudgetId == b.Id)
          .Sum(line => (long)line.ForecastMinutes) }).ToDictionaryAsync(b => b.EngagementId, ct);
      var contracts = (await db.EngagementFeeAgreements.AsNoTracking().Where(agreement => agreement.FirmId == firmId &&
        agreement.EngagementId.HasValue && ids.Contains(agreement.EngagementId.Value))
        .Select(agreement => new { EngagementId = agreement.EngagementId!.Value, agreement.PracticeClientId,
          agreement.Currency, agreement.AgreedFee }).ToListAsync(ct)).ToLookup(agreement => (agreement.EngagementId, agreement.PracticeClientId));
      var tasksByEngagement = taskRows.ToLookup(row => row.EngagementId);
      var timeByEngagement = timeRows.ToLookup(row => row.EngagementId);

      var items = engagements.Select(e =>
      {
        var tasks = tasksByEngagement[e.Id].ToArray();
        var actual = timeByEngagement[e.Id].ToArray();
        var budget = budgets.GetValueOrDefault(e.Id);
        var terms = contracts[(e.Id, e.PracticeClientId)].Take(2).ToArray();
        var contract = terms.Length == 1 ? terms[0] : null;
        var limitations = new List<string>(6);
        var taskBound = tasks.Length > ForecastTaskLimit;
        var timeBound = actual.Length > ForecastTimeSummaryLimit;
        if (!e.HasRecordedPlan) limitations.Add("NO_TASKS");
        if (taskBound) limitations.Add("TASK_LIMIT");
        if (timeBound) limitations.Add("TIME_LIMIT");
        var plannedTasks = tasks.Take(ForecastTaskLimit).Select(task => new
        {
          task.AssigneeId, Role = string.IsNullOrWhiteSpace(task.Role) ? "UNSPECIFIED" : task.Role,
          Remaining = task.Plan.HasValue ? Math.Max(0, task.Plan.Value - approvedByTask.GetValueOrDefault(task.Id)) : (long?)null
        }).ToArray();
        if (plannedTasks.Any(t => !t.Remaining.HasValue)) limitations.Add("MISSING_ESTIMATES");
        if (plannedTasks.Any(t => !t.AssigneeId.HasValue && t.Remaining is null or > 0)) limitations.Add("MISSING_ASSIGNMENTS");
        var currencies = actual.Where(t => t.BillableClassification == PracticeTimeStates.Billable)
          .Select(t => NormalizeCurrencyCode(t.Currency)).ToList();
        if (budget is not null) currencies.Add(NormalizeCurrencyCode(budget.Currency));
        if (contract is not null) currencies.Add(NormalizeCurrencyCode(contract.Currency));
        var distinctCurrency = currencies.Distinct(StringComparer.Ordinal).Take(2).ToArray();
        var currency = distinctCurrency.Length == 1 && !timeBound ? distinctCurrency[0] : null;
        var actualMinutes = timeBound ? null : (long?)actual.Sum(t => t.Minutes);
        var remaining = !e.HasRecordedPlan || taskBound || plannedTasks.Any(t => !t.Remaining.HasValue) ? (long?)null
          : plannedTasks.Sum(t => t.Remaining!.Value);
        var actualCosts = actual.Take(ForecastTimeSummaryLimit)
          .Select(t => CostAtRate(costRates[t.UserId], t.WorkDate, t.Minutes, currency)).ToArray();
        var expectedCosts = plannedTasks.Where(t => t.Remaining is > 0)
          .Select(t => t.AssigneeId is { } userId ? CostAtRate(costRates[userId], today, t.Remaining!.Value, currency) : null).ToArray();
        decimal? costToComplete = currency is not null && remaining.HasValue && expectedCosts.All(x => x.HasValue)
          ? expectedCosts.Sum(x => x!.Value) : null;
        decimal? totalCost = costToComplete.HasValue && !timeBound && actualCosts.All(x => x.HasValue)
          ? costToComplete.Value + actualCosts.Sum(x => x!.Value) : null;
        if (!totalCost.HasValue) limitations.Add("COST_INCOMPLETE");
        if (contract is null) limitations.Add("NO_UNAMBIGUOUS_FEE");
        var requirements = taskBound ? [] : plannedTasks.GroupBy(t => t.Role, StringComparer.Ordinal)
          .OrderBy(group => group.Key, StringComparer.Ordinal)
          .Select(group => new ForecastResource(group.Key, group.Sum(t => t.Remaining ?? 0),
            group.Where(t => !t.AssigneeId.HasValue).Sum(t => t.Remaining ?? 0), group.Count(t => !t.Remaining.HasValue))).ToArray();
        return new EngagementForecast(e.Id, e.Label, currency, remaining, actualMinutes,
          costToComplete is { } remainingCost ? MoneyPolicy.Normalize(remainingCost) : null,
          totalCost is { } projected ? MoneyPolicy.Normalize(projected) : null,
          totalCost is { } feeCost && contract is not null ? MoneyPolicy.Normalize(contract.AgreedFee - feeCost) : null,
          budget is not null && actualMinutes.HasValue && remaining.HasValue
            ? actualMinutes.Value + remaining.Value - budget.Minutes : null,
          limitations, requirements);
      }).ToArray();
      page = new(today, ForecastPageSize, more, more ? engagements[^1].Id : null, items);
      await tx.CommitAsync(ct);
    }
    var current = await AuthorizeReadAsync(db, actor, ct);
    return current.Succeeded ? CommandResult<PracticeForecastPage>.Ok(page)
      : CommandResult<PracticeForecastPage>.Fail(current.ErrorCode!, current.Message!);
  }
}
