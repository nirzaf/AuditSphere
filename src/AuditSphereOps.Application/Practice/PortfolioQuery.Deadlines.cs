using System.Data;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record PortfolioDeadlineRow(Guid SourceId, Guid EngagementId, Guid ClientId, string ClientName,
  string ServiceRoute, string PeriodStart, string PeriodEnd, string Kind, string Title, DateOnly Date,
  string? StaffName);

public sealed record PortfolioDeadlinePage(DateOnly AsOfDateUtc, DateOnly ThroughDateUtc, int Days, string Timing, int Page,
  bool HasMore, IReadOnlyList<PortfolioDeadlineRow> Items);

public static partial class PortfolioQuery
{
  private const int DeadlinePageSize = 25;

  public static async Task<CommandResult<PortfolioDeadlinePage>> DeadlinesAsync(IAuditSphereDbContext db,
    ActorContext actor, int days, string timing, int page, CancellationToken ct = default)
  {
    if (days is not (7 or 30 or 90) || timing is not ("all" or "overdue" or "upcoming") || page is < 0 or > 1000)
      return CommandResult<PortfolioDeadlinePage>.Fail("request.invalid", "Choose a valid deadline window and page.");
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<PortfolioDeadlinePage>.Fail(ErrorCodes.GateBlocked, "The deadline calendar requires an independent read snapshot.");

    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var through = today.AddDays(days);
    List<AuthorizationRequest> authority;
    Guid[] observedEngagements;
    PortfolioDeadlinePage result;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var roles = EngagementDeadlineReminderQuery.WorkRoles;
      var scope = await ScopeAsync(db, actor, ct, roles);
      if (scope is null) return DeadlineScopeDenied();
      authority = scope.Requests.ToList();
      var freezes = EngagementDeadlineReminderQuery.FrozenEngagements(db, actor.FirmId);
      var visible = VisibleEngagements(db, actor, scope).Where(e => !freezes.Any(f =>
        f.ClientId == e.PracticeClientId && f.EngagementId == e.Id));
      var milestones = from plan in StatutoryMilestoneService.CurrentPlans(db, actor.FirmId)
                       join engagement in visible on new { plan.ClientId, plan.EngagementId }
                         equals new { ClientId = engagement.PracticeClientId, EngagementId = engagement.Id }
                       select plan;
      var tasks = from task in EngagementDeadlineReminderQuery.ScheduledTasks(db, actor.FirmId)
                  join engagement in visible on new { task.ClientId, task.EngagementId }
                    equals new { ClientId = (Guid?)engagement.PracticeClientId, EngagementId = (Guid?)engagement.Id }
                  select new { SourceId = task.Id, EngagementId = engagement.Id, ClientId = engagement.PracticeClientId,
                    Kind = 0, Date = task.DueDate!.Value, StaffId = task.AssigneeUserId, TaskTitle = (string?)task.Title };
      var rows = tasks.Concat(milestones.Select(p => new { SourceId = p.Id, p.EngagementId, p.ClientId,
          Kind = 1, Date = p.FieldworkStartDate, StaffId = (Guid?)p.ScheduledByUserId, TaskTitle = (string?)null }))
        .Concat(milestones.Select(p => new { SourceId = p.Id, p.EngagementId, p.ClientId,
          Kind = 2, Date = p.DraftReportDate, StaffId = (Guid?)p.ScheduledByUserId, TaskTitle = (string?)null }))
        .Concat(milestones.Select(p => new { SourceId = p.Id, p.EngagementId, p.ClientId,
          Kind = 3, Date = p.FinalReportDate, StaffId = (Guid?)p.ScheduledByUserId, TaskTitle = (string?)null }))
        .Concat(milestones.Select(p => new { SourceId = p.Id, p.EngagementId, p.ClientId,
          Kind = 4, Date = p.StatutoryFilingCutoff, StaffId = (Guid?)p.ScheduledByUserId, TaskTitle = (string?)null }));
      rows = timing switch
      {
        "overdue" => rows.Where(r => r.Date < today),
        "upcoming" => rows.Where(r => r.Date >= today && r.Date <= through),
        _ => rows.Where(r => r.Date <= through)
      };
      var pageRows = await (from row in rows
        join engagement in db.Engagements.AsNoTracking().Where(e => e.FirmId == actor.FirmId)
          on new { row.EngagementId, row.ClientId } equals new { EngagementId = engagement.Id, ClientId = engagement.PracticeClientId }
        join client in db.PracticeClients.AsNoTracking().Where(c => c.FirmId == actor.FirmId) on row.ClientId equals client.Id
        orderby row.Date, row.Kind, row.SourceId
        select new { Row = row, ClientName = client.LegalName, engagement.ServiceRoute, engagement.PeriodStart, engagement.PeriodEnd })
        .Skip(page * DeadlinePageSize).Take(DeadlinePageSize + 1).ToListAsync(ct);
      var rowScopes = pageRows.Select(x => (x.Row.ClientId, x.Row.EngagementId)).Distinct().ToArray();
      authority.AddRange(rowScopes.Select(x => new AuthorizationRequest(actor.FirmId, x.ClientId, x.EngagementId,
        roles, InternalOnly: true)));
      observedEngagements = rowScopes.Select(x => x.EngagementId).ToArray();
      var staffIds = pageRows.Take(DeadlinePageSize).Where(x => x.Row.StaffId.HasValue)
        .Select(x => x.Row.StaffId!.Value).Distinct().ToArray();
      var staff = staffIds.Length > 0
        ? await db.Users.AsNoTracking().Where(u => u.FirmId == actor.FirmId && u.UserKind == "Staff" && staffIds.Contains(u.Id))
          .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct)
        : new Dictionary<Guid, string>();
      var items = pageRows.Take(DeadlinePageSize).Select(x =>
      {
        var (kind, title) = DeadlineLabel(x.Row.Kind, x.Row.TaskTitle);
        return new PortfolioDeadlineRow(x.Row.SourceId, x.Row.EngagementId, x.Row.ClientId, x.ClientName,
          x.ServiceRoute, x.PeriodStart, x.PeriodEnd, kind, title, x.Row.Date,
          x.Row.StaffId is { } id ? staff.GetValueOrDefault(id) : null);
      }).ToArray();
      result = new(today, through, days, timing, page, pageRows.Count > DeadlinePageSize, items);
      await snapshot.CommitAsync(ct);
    }

    AuthorizationDecision.ReadSnapshot current;
    bool frozen;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      current = await AuthorizationDecision.CaptureReadSnapshotAsync(db, actor, authority, ct);
      frozen = await EngagementDeadlineReminderQuery.FrozenEngagements(db, actor.FirmId)
        .AnyAsync(f => observedEngagements.Contains(f.EngagementId), ct);
      await snapshot.CommitAsync(ct);
    }
    return !frozen && current.Evaluate(DateTimeOffset.UtcNow).All(r => r.Succeeded)
      ? CommandResult<PortfolioDeadlinePage>.Ok(result) : DeadlineScopeDenied();
  }

  private static (string Kind, string Title) DeadlineLabel(int kind, string? taskTitle) => kind switch
  {
    0 => ("TASK_DUE", taskTitle!),
    1 => ("FIELDWORK_START", "Fieldwork start"),
    2 => ("DRAFT_REPORT", "Draft report target"),
    3 => ("FINAL_REPORT", "Final report target"),
    4 => ("STATUTORY_CUTOFF", "Recorded statutory cutoff"),
    _ => throw new InvalidOperationException("Unknown deadline source.")
  };

  private static CommandResult<PortfolioDeadlinePage> DeadlineScopeDenied() =>
    CommandResult<PortfolioDeadlinePage>.Fail(ErrorCodes.ScopeDenied, "The deadline calendar is unavailable in your current engagement scope.");
}
