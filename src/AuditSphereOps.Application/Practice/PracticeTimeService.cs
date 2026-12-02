using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

namespace AuditSphereOps.Application.Practice;

public sealed record CreateTaskRequest(
  string Title,
  Guid? ClientId = null,
  Guid? EngagementId = null,
  Guid? AssigneeUserId = null,
  Guid? ReportingPeriodId = null,
  DateOnly? DueDate = null,
  string? Phase = null,
  string? RiskArea = null,
  Guid? MappingVersionId = null,
  string? FsliCode = null);

public sealed record SaveTimeDraftRequest(
  Guid TaskId,
  DateOnly WorkDate,
  int StartMinute,
  int DurationMinutes,
  string Role,
  string Activity,
  string BillableClassification = PracticeTimeStates.Billable,
  string Narrative = "",
  string NarrativeVisibility = PracticeTimeStates.NarrativeInternal,
  string Currency = "QAR");

public sealed record CorrectTimeRequest(
  Guid TimeEntryId,
  DateOnly WorkDate,
  int StartMinute,
  int DurationMinutes,
  string Activity,
  string Narrative,
  string NarrativeVisibility = PracticeTimeStates.NarrativeInternal,
  string? Reason = null);

public sealed record RateCardDraftRequest(
  string Role,
  string Activity,
  string Currency,
  decimal RatePerHour,
  long? ExpectedVersion = null);

public sealed record BudgetLineRequest(string Role, string Activity, int ForecastMinutes, string? Phase = null, string? RiskArea = null);

public sealed record ReviseBudgetRequest(
  Guid EngagementId,
  string Currency,
  IReadOnlyList<BudgetLineRequest> Lines,
  long? ExpectedVersion = null);

public sealed record BudgetActualSummary(
  Guid BudgetId,
  long BudgetVersion,
  int ForecastMinutes,
  decimal ForecastCost,
  int ActualMinutes,
  decimal? ActualCost);

/// <summary>
/// Guarded native practice time and budget commands. Approved facts are never edited:
/// a correction supersedes the old row and starts a new reviewable revision.
/// </summary>
public static partial class PracticeTimeService
{
  private static readonly string[] WorkRoles = ["Senior", "Staff", "Manager", "Partner", "Administrator"];
  private static readonly string[] ReviewReworkCreatorRoles = ["Reviewer", "Senior", "Manager", "Partner", "Administrator"];
  internal static readonly string[] ApprovalRoles = ["Manager", "Partner", "Administrator"];

  internal sealed record BudgetActualRow(int ActualMinutes, decimal? ActualCost);
  internal sealed record BudgetActualCalculation(int ActualMinutes, decimal? ActualCost,
    IReadOnlyDictionary<(string Phase, string RiskArea), BudgetActualRow> Rows);

  internal static BudgetActualCalculation CalculateBudgetActuals(string? budgetCurrency,
    IReadOnlyList<TimeEntry> entries)
  {
    var reportCurrency = budgetCurrency?.Trim();
    var totals = new Dictionary<(string Phase, string RiskArea), (int Minutes, decimal Cost, bool Complete)>();
    foreach (var entry in entries)
    {
      var key = (entry.Phase, BudgetRiskArea(entry.RiskArea));
      if (!totals.TryGetValue(key, out var total)) total = (0, 0m, true);
      total.Minutes = checked(total.Minutes + entry.DurationMinutes);
      var classification = entry.BillableClassification?.Trim();
      if (string.Equals(classification, PracticeTimeStates.Billable, StringComparison.OrdinalIgnoreCase))
      {
        var entryCurrency = entry.Currency?.Trim();
        if (entry.RateCardVersionId.HasValue && entry.RatePerHour is >= 0m && !string.IsNullOrWhiteSpace(entryCurrency) &&
            !string.IsNullOrWhiteSpace(reportCurrency) &&
            string.Equals(entryCurrency, reportCurrency, StringComparison.OrdinalIgnoreCase))
          total.Cost += entry.DurationMinutes * entry.RatePerHour.Value / 60m;
        else
          total.Complete = false;
      }
      else if (!string.Equals(classification, PracticeTimeStates.NonBillable, StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(classification, PracticeTimeStates.NoCharge, StringComparison.OrdinalIgnoreCase))
        total.Complete = false;
      totals[key] = total;
    }

    var rows = totals.ToDictionary(x => x.Key,
      x => new BudgetActualRow(x.Value.Minutes,
        x.Value.Complete ? MoneyPolicy.Normalize(x.Value.Cost) : null));
    decimal? actualCost = rows.Values.All(x => x.ActualCost.HasValue)
      ? MoneyPolicy.Normalize(rows.Values.Sum(x => x.ActualCost!.Value))
      : null;
    return new BudgetActualCalculation(rows.Values.Sum(x => x.ActualMinutes), actualCost, rows);
  }

  private static string BudgetRiskArea(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

  public static Task<CommandResult<Guid>> CreateTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, CreateTaskRequest request, CancellationToken ct = default) =>
    CreateTaskCoreAsync(db, actor, request, null, ct);

  internal static Task<CommandResult<Guid>> CreateWorkflowTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, CreateTaskRequest request,
    WorkflowTaskBinding binding, CancellationToken ct = default, string[]? authorizationRoles = null,
    bool allowUnassignedAssignee = false) =>
    CreateTaskCoreAsync(db, actor, request, binding, ct, authorizationRoles, allowUnassignedAssignee);

  /// <summary>
  /// Creates one operational rework task for an already-authorized ChangesRequired review.
  /// The caller owns the review transaction; the task and review decision commit or roll back together.
  /// An inactive or no-longer-authorized preparer is left unassigned for a manager to route.
  /// </summary>
  internal static async Task<CommandResult<Guid>> CreateReviewReworkTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, Guid engagementId, Guid procedureId,
    Guid resultId, long resultRevision, string sourceProcedureId, Guid preparerUserId, CancellationToken ct)
  {
    var sourceKey = $"REVIEW-REWORK:{procedureId:N}:{resultId:N}";
    var digestBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{actor.FirmId:N}|{clientId:N}|{engagementId:N}|{procedureId:N}|{resultId:N}|{resultRevision}"));
    var digest = Convert.ToHexString(digestBytes).ToLowerInvariant();
    var existing = await db.WorkflowTaskBindings.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.SourceKey == sourceKey && x.Generation == 1, ct);
    if (existing is not null)
      return string.Equals(existing.CreationRequestDigest, digest, StringComparison.Ordinal)
        ? CommandResult<Guid>.Ok(existing.WorkTaskId)
        : CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "This review rework task key was already used for different content.");

    var binding = new WorkflowTaskBinding
    {
      Phase = WorkflowTaskPhases.AuditFieldwork,
      ReviewProcedureResultId = resultId,
      Ordinal = (await db.WorkflowTaskBindings.AsNoTracking().Where(x =>
        x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.Phase == WorkflowTaskPhases.AuditFieldwork)
        .MaxAsync(x => (int?)x.Ordinal, ct) ?? 0) + 1,
      SourceKey = sourceKey,
      CreationRequestDigest = digest,
      Generation = 1,
      DueDatePolicy = "MANUAL",
      AssigneeUserIdSnapshot = preparerUserId,
      AssignmentSource = "AUTOMATION"
    };
    if (binding.Ordinal > 100000)
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "The fieldwork task ordering limit has been reached.");

    var title = $"Address review changes for {sourceProcedureId}";
    return await CreateTaskCoreAsync(db, actor,
      new CreateTaskRequest(title, clientId, engagementId, preparerUserId),
      binding, ct, ReviewReworkCreatorRoles, allowUnassignedAssignee: true);
  }

  private static async Task<CommandResult<Guid>> CreateTaskCoreAsync(
    IAuditSphereDbContext db, ActorContext actor, CreateTaskRequest request,
    WorkflowTaskBinding? workflowBinding, CancellationToken ct, string[]? authorizationRoles = null,
    bool allowUnassignedAssignee = false)
  {
    if (string.IsNullOrWhiteSpace(request.Title))
      return CommandResult<Guid>.Fail("time.invalid", "Task title is required.");
    if (request.EngagementId.HasValue && !request.ClientId.HasValue)
      return CommandResult<Guid>.Fail("time.invalid", "An engagement task requires its client scope.");
    if (PhaseError(request.Phase, request.RiskArea) is { } phaseError)
      return CommandResult<Guid>.Fail("time.invalid", phaseError);
    var hasMappingVersion = request.MappingVersionId.HasValue;
    var hasFsliCode = !string.IsNullOrWhiteSpace(request.FsliCode);
    if (hasMappingVersion != hasFsliCode || (hasMappingVersion && (!request.ClientId.HasValue || !request.EngagementId.HasValue)))
      return CommandResult<Guid>.Fail("time.invalid", "An FSLI attribution requires an engagement, approved mapping version and destination code together.");
    if (request.ReportingPeriodId.HasValue && !request.ClientId.HasValue)
      return CommandResult<Guid>.Fail("time.invalid", "A reporting-period task requires its client scope.");
    if (workflowBinding is not null && (!request.EngagementId.HasValue || !request.ClientId.HasValue ||
        workflowBinding.Ordinal is < 1 or > 100000 || workflowBinding.Generation < 1 ||
        workflowBinding.SourceKey.Length is < 1 or > 160 || workflowBinding.CreationRequestDigest.Length != 64 ||
        !WorkflowTaskPhases.All.Contains(workflowBinding.Phase, StringComparer.Ordinal)))
      return CommandResult<Guid>.Fail("workflow.task-invalid", "Workflow tasks require a valid engagement, phase, ordinal and source key.");
    var accountingDb = request.ReportingPeriodId.HasValue ? db as IClientAccountingDbContext : null;
    if (request.ReportingPeriodId.HasValue && accountingDb is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Accounting period data is unavailable.");

    var requiredRoles = authorizationRoles ?? WorkRoles;
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, request.ClientId, request.EngagementId, requiredRoles,
        InternalOnly: true, RequireFirmWide: request.ClientId is null && request.EngagementId is null), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);

    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var engagement = request.EngagementId.HasValue
      ? await db.Engagements.AsNoTracking().SingleOrDefaultAsync(
        x => x.Id == request.EngagementId && x.FirmId == actor.FirmId, ct)
      : null;
    var period = request.ReportingPeriodId.HasValue
      ? await accountingDb!.ClientReportingPeriods.AsNoTracking().SingleOrDefaultAsync(
        x => x.Id == request.ReportingPeriodId && x.FirmId == actor.FirmId, ct)
      : null;
    if (request.EngagementId.HasValue &&
        (engagement is null || engagement.PracticeClientId != request.ClientId))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (request.ReportingPeriodId.HasValue &&
        (period is null || period.ClientId != request.ClientId))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var guard = await LockClientAsync(db, actor.FirmId, request.ClientId, ct);
    if (!guard.Succeeded) return CommandResult<Guid>.Fail(guard.ErrorCode!, guard.Message!);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, request.ClientId, request.EngagementId, requiredRoles,
        InternalOnly: true, RequireFirmWide: request.ClientId is null && request.EngagementId is null), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (workflowBinding is not null)
    {
      var previous = await db.WorkflowTaskBindings.AsNoTracking().SingleOrDefaultAsync(x =>
        x.FirmId == actor.FirmId && x.EngagementId == request.EngagementId &&
        x.SourceKey == workflowBinding.SourceKey && x.Generation == workflowBinding.Generation, ct);
      if (previous is not null)
        return string.Equals(previous.CreationRequestDigest, workflowBinding.CreationRequestDigest, StringComparison.Ordinal)
          ? CommandResult<Guid>.Ok(previous.WorkTaskId)
          : CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict,
            "This task request key was already used for different content.");
    }
    MappingVersion? approvedMapping = null;
    string? fsliCode = null;
    if (hasMappingVersion)
    {
      approvedMapping = await db.MappingVersions.AsNoTracking()
        .Where(x => x.FirmId == actor.FirmId && x.ClientId == request.ClientId && x.EngagementId == request.EngagementId &&
          x.Status == AccountingPackageStates.MappingApproved)
        .OrderByDescending(x => x.ApprovedAt).ThenByDescending(x => x.Version).FirstOrDefaultAsync(ct);
      if (approvedMapping is null || approvedMapping.Id != request.MappingVersionId)
        return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Refresh the engagement and select its current approved FSLI mapping.");
      var requestedCode = request.FsliCode!.Trim();
      fsliCode = requestedCode.Length is 0 or > 100 ? null : await db.MappingAllocations.AsNoTracking()
        .Where(x =>
            x.FirmId == actor.FirmId && x.ClientId == request.ClientId && x.EngagementId == request.EngagementId &&
            x.MappingVersionId == approvedMapping.Id && x.DestinationCode == requestedCode)
        .Select(x => x.DestinationCode).FirstOrDefaultAsync(ct);
      if (fsliCode is null)
        return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Choose a destination present in the current approved engagement mapping.");
    }
    if (request.AssigneeUserId.HasValue)
    {
      var assignee = await ValidateAssigneeAsync(db, actor.FirmId, request.AssigneeUserId,
        request.ClientId, request.EngagementId, ct);
      if (assignee is not null)
      {
        if (!allowUnassignedAssignee) return CommandResult<Guid>.Fail(assignee.ErrorCode!, assignee.Message!);
        request = request with { AssigneeUserId = null };
        if (workflowBinding is not null) workflowBinding.AssigneeUserIdSnapshot = null;
      }
    }

    var task = new WorkTask
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId,
      ClientId = request.ClientId, EngagementId = request.EngagementId,
      ReportingPeriodId = request.ReportingPeriodId,
      Title = request.Title.Trim(), AssigneeUserId = request.AssigneeUserId,
      DueDate = request.DueDate,
      Phase = NormalizePhase(request.Phase), RiskArea = TrimOrNull(request.RiskArea),
      MappingVersionId = approvedMapping?.Id, FsliCode = fsliCode,
      CreatedAt = DateTimeOffset.UtcNow,
      Status = request.AssigneeUserId.HasValue
        ? PracticeTimeStates.TaskInProgress : PracticeTimeStates.TaskOpen
    };
    db.WorkTasks.Add(task);
    if (workflowBinding is not null)
    {
      workflowBinding.Id = Guid.CreateVersion7();
      workflowBinding.FirmId = actor.FirmId;
      workflowBinding.ClientId = request.ClientId!.Value;
      workflowBinding.EngagementId = request.EngagementId!.Value;
      workflowBinding.WorkTaskId = task.Id;
      workflowBinding.AssigneeUserIdSnapshot = task.AssigneeUserId;
      workflowBinding.CreatedByUserId = actor.UserId;
      workflowBinding.CreatedAt = task.CreatedAt;
      db.WorkflowTaskBindings.Add(workflowBinding);
      AddWorkflowTaskActivity(db, actor, task, workflowBinding, WorkflowTaskActivityKinds.Created,
        null, workflowBinding.Revision, task.CreatedAt);
      if (task.AssigneeUserId.HasValue)
        AddWorkflowTaskActivity(db, actor, task, workflowBinding, WorkflowTaskActivityKinds.Assigned,
          task.AssigneeUserId, workflowBinding.Revision, task.CreatedAt.AddMilliseconds(1));
    }
    await db.SaveChangesAsync(ct);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(task.Id);
  }

  public static Task<CommandResult> AssignTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, Guid assigneeUserId,
    CancellationToken ct = default) => SetAssigneeAsync(db, actor, taskId, assigneeUserId, false, null, ct);

  internal static Task<CommandResult> AssignWorkflowTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, Guid assigneeUserId,
    long expectedRevision, CancellationToken ct = default) =>
    SetAssigneeAsync(db, actor, taskId, assigneeUserId, false, expectedRevision, ct);

  public static Task<CommandResult> ReassignTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, Guid assigneeUserId,
    CancellationToken ct = default) => SetAssigneeAsync(db, actor, taskId, assigneeUserId, true, null, ct);

  internal static Task<CommandResult> ReassignWorkflowTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, Guid assigneeUserId,
    long expectedRevision, CancellationToken ct = default) =>
    SetAssigneeAsync(db, actor, taskId, assigneeUserId, true, expectedRevision, ct);

  public static Task<CommandResult> CompleteTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, CancellationToken ct = default) =>
    CompleteTaskCoreAsync(db, actor, taskId, null, ct);

  internal static Task<CommandResult> CompleteWorkflowTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, long expectedRevision, CancellationToken ct = default) =>
    CompleteTaskCoreAsync(db, actor, taskId, expectedRevision, ct);

  internal static Task<CommandResult> ChangeWorkflowTaskDueDateAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, DateOnly? dueDate,
    long expectedRevision, CancellationToken ct = default) =>
    ChangeWorkflowTaskDueDateCoreAsync(db, actor, taskId, dueDate, expectedRevision, ct);

  internal static Task<CommandResult> CancelWorkflowTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, string reason,
    long expectedRevision, CancellationToken ct = default) =>
    CancelWorkflowTaskCoreAsync(db, actor, taskId, reason, expectedRevision, ct);

  private static async Task<CommandResult> CancelWorkflowTaskCoreAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, string reason,
    long expectedRevision, CancellationToken ct)
  {
    var normalizedReason = reason?.Trim();
    if (expectedRevision < 1 || string.IsNullOrWhiteSpace(normalizedReason) || normalizedReason.Length > 2000)
      return CommandResult.Fail("workflow.task-invalid", "Enter a cancellation reason of 1 to 2000 characters.");

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var taskSnapshot = await db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == taskId && x.FirmId == actor.FirmId, ct);
    if (taskSnapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var guard = await LockClientAsync(db, actor.FirmId, taskSnapshot.ClientId, ct);
    if (!guard.Succeeded) return guard;
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, taskId, ct);
    if (task is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, ApprovalRoles, ct);
    if (!auth.Succeeded) return auth;
    var workflowBinding = await LockWorkflowBindingAsync(db, actor.FirmId, task.Id, ct);
    if (workflowBinding is null)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only a bound workflow task can be cancelled.");

    // Recover an unknown committed response only for the exact immutable intent; different intent at that old revision conflicts.
    if (expectedRevision < long.MaxValue &&
        workflowBinding.Revision >= expectedRevision + 1)
    {
      var priorCancellations = await db.WorkflowTaskActivities.AsNoTracking().Where(x =>
          x.FirmId == actor.FirmId && x.ClientId == task.ClientId && x.EngagementId == task.EngagementId &&
          x.WorkTaskId == task.Id && x.WorkflowTaskBindingId == workflowBinding.Id &&
          x.Kind == WorkflowTaskActivityKinds.Cancelled && x.TaskRevision == expectedRevision + 1)
        .Select(x => new { x.ActorUserId, x.Reason }).Take(2).ToListAsync(ct);
      if (priorCancellations.Count > 1)
        return CommandResult.Fail(ErrorCodes.ProtectedState, "The workflow task has conflicting cancellation history.");
      if (priorCancellations.Count == 1)
        return priorCancellations[0].ActorUserId == actor.UserId && priorCancellations[0].Reason == normalizedReason
          ? CommandResult.Ok()
          : CommandResult.Fail(ErrorCodes.IdempotencyConflict,
            "This cancellation revision was already used for different content.");
    }

    if (workflowBinding.Revision != expectedRevision)
      return CommandResult.Fail(ErrorCodes.StaleRevision, "The workflow task changed. Refresh it and try again.");
    if (task.Status is not (PracticeTimeStates.TaskOpen or PracticeTimeStates.TaskInProgress))
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only an open or in-progress task can be cancelled.");
    if (workflowBinding.Revision == long.MaxValue)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "The workflow task revision cannot advance further.");

    auth = await AuthorizeTaskAsync(db, actor, task, ApprovalRoles, ct);
    if (!auth.Succeeded) return auth;
    task.Status = PracticeTimeStates.TaskCancelled;
    // A cancelled task is no longer held; the earlier hold stays in its activity.
    workflowBinding.HeldAt = null;
    workflowBinding.HoldReason = null;
    workflowBinding.Revision++;
    AddWorkflowTaskActivity(db, actor, task, workflowBinding, WorkflowTaskActivityKinds.Cancelled,
      null, workflowBinding.Revision, DateTimeOffset.UtcNow, reason: normalizedReason);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  private static async Task<CommandResult> ChangeWorkflowTaskDueDateCoreAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, DateOnly? dueDate,
    long expectedRevision, CancellationToken ct)
  {
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var taskSnapshot = await db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == taskId && x.FirmId == actor.FirmId, ct);
    if (taskSnapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var guard = await LockClientAsync(db, actor.FirmId, taskSnapshot.ClientId, ct);
    if (!guard.Succeeded) return guard;
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, taskId, ct);
    if (task is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, ApprovalRoles, ct);
    if (!auth.Succeeded) return auth;
    var workflowBinding = await LockWorkflowBindingAsync(db, actor.FirmId, task.Id, ct);
    if (workflowBinding is null)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only a bound workflow task has a revisioned due date.");
    if (workflowBinding.Revision != expectedRevision)
      return CommandResult.Fail(ErrorCodes.StaleRevision, "The workflow task changed. Refresh it and try again.");
    if (task.Status is PracticeTimeStates.TaskCompleted or PracticeTimeStates.TaskCancelled)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "A closed task's due date cannot be changed.");
    if (task.DueDate == dueDate) return CommandResult.Ok();
    if (workflowBinding.Revision == long.MaxValue)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "The workflow task revision cannot advance further.");

    var previousDueDate = task.DueDate;
    task.DueDate = dueDate;
    workflowBinding.Revision++;
    AddWorkflowTaskActivity(db, actor, task, workflowBinding, WorkflowTaskActivityKinds.DueDateChanged,
      null, workflowBinding.Revision, DateTimeOffset.UtcNow, previousDueDate, dueDate);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  private static async Task<CommandResult> CompleteTaskCoreAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, long? expectedRevision, CancellationToken ct)
  {
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var firm = await LockFirmAsync(db, actor.FirmId, ct);
    if (firm is null) return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var taskSnapshot = await db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == taskId && x.FirmId == actor.FirmId, ct);
    if (taskSnapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (taskSnapshot.EngagementId is { } evidenceEngagement)
      await db.Engagements.FromSqlInterpolated($"SELECT * FROM engagements WHERE id = {evidenceEngagement} AND firm_id = {actor.FirmId} FOR UPDATE")
        .AsNoTracking().SingleOrDefaultAsync(ct);
    var guard = await LockClientAsync(db, actor.FirmId, taskSnapshot.ClientId, ct);
    if (!guard.Succeeded) return guard;
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, taskId, ct);
    if (task is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, WorkRoles, ct);
    if (!auth.Succeeded) return auth;
    var workflowBinding = await LockWorkflowBindingAsync(db, actor.FirmId, task.Id, ct);
    if (expectedRevision.HasValue && (workflowBinding is null || workflowBinding.Revision != expectedRevision.Value))
      return CommandResult.Fail(ErrorCodes.StaleRevision, "The workflow task changed. Refresh it and try again.");
    if (task.Status == PracticeTimeStates.TaskCompleted) return CommandResult.Ok();
    if (task.Status == PracticeTimeStates.TaskCancelled)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "A cancelled task cannot be completed.");
    if (workflowBinding?.HeldAt is not null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Resume the task before completing it.");
    if (await WorkflowTaskCurrentnessQuery.HasPendingPbcLinkAsync(db, workflowBinding, ct))
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Link an accepted or closed PBC request before completing this task.");
    if (workflowBinding?.PbcRequestId is { } pbcRequestId)
    {
      var pbc = await db.PbcRequests.FromSqlInterpolated($"""
        SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND client_id = {task.ClientId}
          AND engagement_id = {task.EngagementId} AND id = {pbcRequestId} FOR UPDATE
        """).SingleOrDefaultAsync(ct);
      if (pbc is null)
        return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
      if (pbc.State is not (PbcStates.Accepted or PbcStates.Closed))
        return CommandResult.Fail(ErrorCodes.GateBlocked,
          "The linked PBC request must be accepted or closed before completing its follow-up task.");
    }
    if (workflowBinding is not null)
    {
      var currentnessResult = await WorkflowTaskCurrentnessQuery.ForBindingsAsync(db, actor.FirmId,
        new Dictionary<Guid, Guid> { [workflowBinding.Id] = workflowBinding.EngagementId }, ct);
      if (!currentnessResult.Succeeded)
        return CommandResult.Fail(currentnessResult.ErrorCode!, currentnessResult.Message!);
      var currentness = currentnessResult.Value!;
      var evidence = currentness.EvidenceBySeed;
      var evidenceBlocker = evidence.GetValueOrDefault(workflowBinding.Id)?.FirstOrDefault(x =>
        x.State == WorkflowEvidenceRuleStates.Required && !x.Satisfied);
      if (evidenceBlocker is not null)
        return CommandResult.Fail(ErrorCodes.GateBlocked, evidenceBlocker.Message);
      var hasIncompletePredecessor = currentness.Dependencies.Any(dependency =>
        dependency.SuccessorBindingId == workflowBinding.Id &&
        !currentness.CurrentCompletedBindingIds.Contains(dependency.PredecessorBindingId));
      if (hasIncompletePredecessor)
        return CommandResult.Fail(ErrorCodes.GateBlocked,
          "A required prerequisite is not currently complete. Resolve its current evidence before completing this task.");
    }
    auth = await AuthorizeTaskAsync(db, actor, task, WorkRoles, ct);
    if (!auth.Succeeded) return auth;
    if (task.AssigneeUserId != actor.UserId &&
        !await IsElevatedAsync(db, actor, task.ClientId, task.EngagementId, ct))
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Only the assignee or an authorized manager can complete this task.");
    task.Status = PracticeTimeStates.TaskCompleted;
    task.CompletedAt = DateTimeOffset.UtcNow;
    if (workflowBinding is not null)
    {
      if (workflowBinding.Revision == long.MaxValue)
        return CommandResult.Fail(ErrorCodes.ProtectedState, "The workflow task revision cannot advance further.");
      workflowBinding.Revision++;
      AddWorkflowTaskActivity(db, actor, task, workflowBinding, WorkflowTaskActivityKinds.Completed,
        null, workflowBinding.Revision, task.CompletedAt.Value);
    }
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult<Guid>> SaveTimeDraftAsync(
    IAuditSphereDbContext db, ActorContext actor, SaveTimeDraftRequest request, CancellationToken ct = default)
  {
    var validation = ValidateTime(request);
    if (validation is not null) return CommandResult<Guid>.Fail("time.invalid", validation);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var firm = await LockFirmAsync(db, actor.FirmId, ct);
    if (firm is null) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var taskSnapshot = await db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == request.TaskId && x.FirmId == actor.FirmId, ct);
    if (taskSnapshot is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var guard = await LockClientAsync(db, actor.FirmId, taskSnapshot.ClientId, ct);
    if (!guard.Succeeded) return CommandResult<Guid>.Fail(guard.ErrorCode!, guard.Message!);
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, request.TaskId, ct);
    if (task is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, WorkRoles, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (task.Status is PracticeTimeStates.TaskCompleted or PracticeTimeStates.TaskCancelled)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Time cannot be added to a closed task.");
    if (await db.WorkflowTaskBindings.AsNoTracking().AnyAsync(x =>
          x.FirmId == actor.FirmId && x.WorkTaskId == task.Id && x.HeldAt != null, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Time cannot be added while the task is on hold.");
    if (task.AssigneeUserId != actor.UserId &&
        !await IsElevatedAsync(db, actor, task.ClientId, task.EngagementId, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Only the assignee or an authorized manager can record time.");
    if (await HasOverlapAsync(db, actor.FirmId, actor.UserId, request, null, ct))
      return CommandResult<Guid>.Fail("time.overlap", "The time entry overlaps another active entry.");

    var rate = await ResolveRateAsync(db, actor.FirmId, request.Role, request.Activity,
      request.Currency, request.BillableClassification, ct);
    if (!rate.Succeeded) return CommandResult<Guid>.Fail(rate.ErrorCode!, rate.Message!);
    var entry = new TimeEntry
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId,
      ClientId = task.ClientId, EngagementId = task.EngagementId, TaskId = task.Id,
      UserId = actor.UserId, WorkDate = request.WorkDate, StartMinute = request.StartMinute,
      DurationMinutes = request.DurationMinutes, Role = request.Role.Trim(), Activity = request.Activity.Trim(),
      Phase = task.Phase, RiskArea = task.RiskArea,
      MappingVersionId = task.MappingVersionId, FsliCode = task.FsliCode,
      BillableClassification = request.BillableClassification.Trim().ToUpperInvariant(),
      Narrative = request.Narrative.Trim(), NarrativeVisibility = request.NarrativeVisibility.Trim().ToUpperInvariant(),
      RateCardVersionId = rate.Value?.Id, RatePerHour = rate.Value?.RatePerHour,
      Currency = string.Equals(request.BillableClassification.Trim(), PracticeTimeStates.Billable,
        StringComparison.OrdinalIgnoreCase) ? request.Currency.Trim().ToUpperInvariant() : null,
      CreatedAt = DateTimeOffset.UtcNow
    };
    db.TimeEntries.Add(entry);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(entry.Id);
  }

  public static async Task<CommandResult> SubmitTimeAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid timeEntryId, CancellationToken ct = default)
  {
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var snapshot = await db.TimeEntries.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == timeEntryId && x.FirmId == actor.FirmId, ct);
    if (snapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var firm = await LockFirmAsync(db, actor.FirmId, ct);
    if (firm is null) return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var guard = await LockClientAsync(db, actor.FirmId, snapshot.ClientId, ct);
    if (!guard.Succeeded) return guard;
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, snapshot.TaskId, ct);
    if (task is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, WorkRoles, ct);
    if (!auth.Succeeded) return auth;
    var entry = await LoadTimeForUpdateAsync(db, actor.FirmId, timeEntryId, ct);
    if (entry is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (entry.Status == PracticeTimeStates.TimeSubmitted) return CommandResult.Ok();
    if (entry.Status is not (PracticeTimeStates.TimeDraft or PracticeTimeStates.TimeReturned))
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only a draft or returned time entry can be submitted.");
    if (entry.UserId != actor.UserId &&
        !await IsElevatedAsync(db, actor, task.ClientId, task.EngagementId, ct))
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Only the entry owner or an authorized manager can submit time.");
    if (entry.SubmissionRound == int.MaxValue)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "The time entry has reached its submission history limit.");
    var now = DateTimeOffset.UtcNow;
    entry.SubmissionRound++;
    entry.Status = PracticeTimeStates.TimeSubmitted;
    entry.SubmittedAt = now;
    db.TimeEntryReviewEvents.Add(new TimeEntryReviewEvent
    {
      Id = Guid.CreateVersion7(), FirmId = entry.FirmId, TimeEntryId = entry.Id,
      SubmissionRound = entry.SubmissionRound, ActorUserId = actor.UserId,
      Action = PracticeTimeStates.ReviewSubmitted, CreatedAt = now
    });
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult> ApproveTimeAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid timeEntryId, CancellationToken ct = default)
  {
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var snapshot = await db.TimeEntries.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == timeEntryId && x.FirmId == actor.FirmId, ct);
    if (snapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var firm = await LockFirmAsync(db, actor.FirmId, ct);
    if (firm is null) return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var guard = await LockClientAsync(db, actor.FirmId, snapshot.ClientId, ct);
    if (!guard.Succeeded) return guard;
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, snapshot.TaskId, ct);
    if (task is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, ApprovalRoles, ct);
    if (!auth.Succeeded) return auth;
    var entry = await LoadTimeForUpdateAsync(db, actor.FirmId, timeEntryId, ct);
    if (entry is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (entry.Status == PracticeTimeStates.TimeApproved) return CommandResult.Ok();
    if (entry.Status != PracticeTimeStates.TimeSubmitted)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only submitted time can be approved.");
    if (entry.UserId == actor.UserId)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Time preparers cannot approve their own entry.");
    entry.Status = PracticeTimeStates.TimeApproved;
    entry.ApprovedByUserId = actor.UserId;
    var now = DateTimeOffset.UtcNow;
    entry.ApprovedAt = now;
    db.TimeEntryReviewEvents.Add(new TimeEntryReviewEvent
    {
      Id = Guid.CreateVersion7(), FirmId = entry.FirmId, TimeEntryId = entry.Id,
      SubmissionRound = entry.SubmissionRound, ActorUserId = actor.UserId,
      Action = PracticeTimeStates.ReviewApproved, CreatedAt = now
    });
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult> ReturnTimeAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid timeEntryId, string reason, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 2000)
      return CommandResult.Fail("time.invalid", "Enter a return reason of 1 to 2000 characters.");
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var snapshot = await db.TimeEntries.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == timeEntryId && x.FirmId == actor.FirmId, ct);
    if (snapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var firm = await LockFirmAsync(db, actor.FirmId, ct);
    if (firm is null) return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var guard = await LockClientAsync(db, actor.FirmId, snapshot.ClientId, ct);
    if (!guard.Succeeded) return guard;
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, snapshot.TaskId, ct);
    if (task is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, ApprovalRoles, ct);
    if (!auth.Succeeded) return auth;
    var entry = await LoadTimeForUpdateAsync(db, actor.FirmId, timeEntryId, ct);
    if (entry is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (entry.UserId == actor.UserId)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Time preparers cannot return their own entry.");
    if (entry.Status != PracticeTimeStates.TimeSubmitted)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only submitted time can be returned.");
    if (entry.SubmissionRound < 1)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "The submitted time entry has no valid review round.");

    var now = DateTimeOffset.UtcNow;
    var trimmedReason = reason.Trim();
    entry.Status = PracticeTimeStates.TimeReturned;
    entry.LastReturnReason = trimmedReason;
    db.TimeEntryReviewEvents.Add(new TimeEntryReviewEvent
    {
      Id = Guid.CreateVersion7(), FirmId = entry.FirmId, TimeEntryId = entry.Id,
      SubmissionRound = entry.SubmissionRound, ActorUserId = actor.UserId,
      Action = PracticeTimeStates.ReviewReturned, Reason = trimmedReason, CreatedAt = now
    });
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult<Guid>> CorrectTimeAsync(
    IAuditSphereDbContext db, ActorContext actor, CorrectTimeRequest request, CancellationToken ct = default)
  {
    var validation = ValidateCorrection(request);
    if (validation is not null) return CommandResult<Guid>.Fail("time.invalid", validation);
    return await ReviseLegacyApprovedTimeAsync(db, actor, request, ct);
  }

  public static async Task<CommandResult<Guid>> ReviseRateCardAsync(
    IAuditSphereDbContext db, ActorContext actor, RateCardDraftRequest request, CancellationToken ct = default)
  {
    var validation = ValidateRateCard(request);
    if (validation is not null) return CommandResult<Guid>.Fail("time.invalid", validation);
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: ApprovalRoles, InternalOnly: true, RequireFirmWide: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: ApprovalRoles, InternalOnly: true, RequireFirmWide: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var role = request.Role.Trim();
    var activity = request.Activity.Trim();
    var currency = request.Currency.Trim().ToUpperInvariant();
    var previous = await db.RateCardVersions.Where(x => x.FirmId == actor.FirmId &&
      x.Role == role && x.Activity == activity && x.Currency == currency)
      .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
    if (request.ExpectedVersion.HasValue && request.ExpectedVersion != (previous?.Version ?? 0))
      return CommandResult<Guid>.Fail(ErrorCodes.StaleRevision, "The rate card changed; reload the current version.");
    var card = new RateCardVersion
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, Version = (previous?.Version ?? 0) + 1,
      Role = role, Activity = activity, Currency = currency, RatePerHour = request.RatePerHour,
      CreatedByUserId = actor.UserId, CreatedAt = DateTimeOffset.UtcNow
    };
    db.RateCardVersions.Add(card);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(card.Id);
  }

  public static async Task<CommandResult> ApproveRateCardAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid rateCardId, CancellationToken ct = default)
  {
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var snapshot = await db.RateCardVersions.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == rateCardId && x.FirmId == actor.FirmId, ct);
    if (snapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: ApprovalRoles, InternalOnly: true, RequireFirmWide: true), ct);
    if (!auth.Succeeded) return auth;
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var card = await db.RateCardVersions.FromSqlInterpolated(
      $"SELECT * FROM rate_card_versions WHERE id = {rateCardId} AND firm_id = {actor.FirmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);
    if (card is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: ApprovalRoles, InternalOnly: true, RequireFirmWide: true), ct);
    if (!auth.Succeeded) return auth;
    if (card.Status == PracticeTimeStates.RateApproved) return CommandResult.Ok();
    if (card.Status != PracticeTimeStates.RateDraft)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only a draft rate card can be approved.");
    if (card.CreatedByUserId == actor.UserId)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Rate card preparers cannot approve their own version.");
    var previous = await db.RateCardVersions.Where(x => x.FirmId == actor.FirmId &&
      x.Role == card.Role && x.Activity == card.Activity && x.Currency == card.Currency &&
      x.Status == PracticeTimeStates.RateApproved && x.Id != card.Id).ToListAsync(ct);
    foreach (var old in previous) old.Status = PracticeTimeStates.RateSuperseded;
    card.Status = PracticeTimeStates.RateApproved;
    card.ApprovedByUserId = actor.UserId;
    card.ApprovedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult<Guid>> ReviseBudgetAsync(
    IAuditSphereDbContext db, ActorContext actor, ReviseBudgetRequest request, CancellationToken ct = default)
  {
    var validation = ValidateBudget(request);
    if (validation is not null) return CommandResult<Guid>.Fail("time.invalid", validation);
    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == request.EngagementId && x.FirmId == actor.FirmId, ct);
    if (engagement is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagement.Id, ApprovalRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var guard = await LockClientAsync(db, actor.FirmId, engagement.PracticeClientId, ct);
    if (!guard.Succeeded) return CommandResult<Guid>.Fail(guard.ErrorCode!, guard.Message!);
    var previous = await db.EngagementBudgets.Where(x => x.FirmId == actor.FirmId &&
      x.EngagementId == engagement.Id).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
    if (request.ExpectedVersion.HasValue && request.ExpectedVersion != (previous?.Version ?? 0))
      return CommandResult<Guid>.Fail(ErrorCodes.StaleRevision, "The budget changed; reload the current version.");
    var resolved = new List<(BudgetLineRequest Request, RateCardVersion Card)>();
    foreach (var line in request.Lines)
    {
      var card = await ApprovedCardOrAliasAsync(db, actor.FirmId, line.Role, line.Activity, request.Currency.Trim().ToUpperInvariant(), ct);
      if (card is null)
        return CommandResult<Guid>.Fail("time.rate-missing", "An approved rate card is required for every budget line.");
      resolved.Add((line, card));
    }
    if (previous?.Status == PracticeTimeStates.BudgetDraft)
      previous.Status = PracticeTimeStates.BudgetSuperseded;
    var budget = new EngagementBudget
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, EngagementId = engagement.Id,
      Version = (previous?.Version ?? 0) + 1, Currency = request.Currency.Trim().ToUpperInvariant(),
      CreatedByUserId = actor.UserId, CreatedAt = DateTimeOffset.UtcNow
    };
    db.EngagementBudgets.Add(budget);
    foreach (var (line, card) in resolved)
      db.BudgetLines.Add(new BudgetLine
      {
        Id = Guid.CreateVersion7(), FirmId = actor.FirmId, EngagementBudgetId = budget.Id,
        RateCardVersionId = card.Id, Role = line.Role.Trim(), Activity = line.Activity.Trim(),
        Phase = NormalizePhase(line.Phase), RiskArea = TrimOrNull(line.RiskArea),
        ForecastMinutes = line.ForecastMinutes, RatePerHour = card.RatePerHour,
        ForecastCost = MoneyPolicy.Normalize(line.ForecastMinutes * card.RatePerHour / 60m)
      });
    await db.SaveChangesAsync(ct);
    if (!(await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagement.Id, ApprovalRoles, InternalOnly: true), ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Budget preparation authority changed.");
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(budget.Id);
  }

  public static async Task<CommandResult> ApproveBudgetAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid budgetId, CancellationToken ct = default)
  {
    var ownsTransaction = db.Database.CurrentTransaction is null;
    await using var tx = ownsTransaction ? await db.Database.BeginTransactionAsync(ct) : null;
    var snapshot = await db.EngagementBudgets.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == budgetId && x.FirmId == actor.FirmId, ct);
    if (snapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == snapshot.EngagementId && x.FirmId == actor.FirmId, ct);
    if (engagement is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagement.Id, ApprovalRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return auth;
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var guard = await LockClientAsync(db, actor.FirmId, engagement.PracticeClientId, ct);
    if (!guard.Succeeded) return guard;
    var budget = await db.EngagementBudgets.FromSqlInterpolated(
      $"SELECT * FROM engagement_budgets WHERE id = {budgetId} AND firm_id = {actor.FirmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);
    if (budget is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (budget.Status == PracticeTimeStates.BudgetApproved) return CommandResult.Ok();
    if (budget.Status != PracticeTimeStates.BudgetDraft)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Only a draft budget can be approved.");
    if (budget.CreatedByUserId == actor.UserId)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "Budget preparers cannot approve their own version.");
    var previousApproved = await db.EngagementBudgets.Where(x => x.FirmId == actor.FirmId &&
      x.EngagementId == budget.EngagementId && x.Status == PracticeTimeStates.BudgetApproved && x.Id != budget.Id)
      .ToListAsync(ct);
    foreach (var previous in previousApproved) previous.Status = PracticeTimeStates.BudgetSuperseded;
    budget.Status = PracticeTimeStates.BudgetApproved;
    budget.ApprovedByUserId = actor.UserId;
    budget.ApprovedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(ct);
    var final = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagement.Id, ApprovalRoles, InternalOnly: true), ct);
    if (!final.Succeeded) return final;
    if (ownsTransaction) await tx!.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult<BudgetActualSummary>> GetBudgetActualAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, Guid? budgetId = null,
    CancellationToken ct = default)
  {
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == engagementId && x.FirmId == actor.FirmId, ct);
    if (engagement is null) return CommandResult<BudgetActualSummary>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagement.Id, WorkRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<BudgetActualSummary>.Fail(auth.ErrorCode!, auth.Message!);
    var budget = budgetId.HasValue
      ? await db.EngagementBudgets.AsNoTracking().SingleOrDefaultAsync(
        x => x.Id == budgetId && x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct)
      : await db.EngagementBudgets.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.EngagementId == engagementId && x.Status == PracticeTimeStates.BudgetApproved)
        .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
    if (budget is null) return CommandResult<BudgetActualSummary>.Fail(ErrorCodes.GateBlocked, "No budget is available.");
    var lines = await db.BudgetLines.AsNoTracking().Where(x =>
      x.FirmId == actor.FirmId && x.EngagementBudgetId == budget.Id).ToListAsync(ct);
    var entries = await db.TimeEntries.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.EngagementId == engagementId && x.Status == PracticeTimeStates.TimeApproved).ToListAsync(ct);
    var actuals = CalculateBudgetActuals(budget.Currency, entries);
    return CommandResult<BudgetActualSummary>.Ok(new BudgetActualSummary(
      budget.Id, budget.Version, lines.Sum(x => x.ForecastMinutes),
      MoneyPolicy.Normalize(lines.Sum(x => x.ForecastCost)), actuals.ActualMinutes, actuals.ActualCost));
  }

  private static async Task<CommandResult> SetAssigneeAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, Guid assigneeUserId,
    bool reassign, long? expectedRevision, CancellationToken ct)
  {
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var taskSnapshot = await db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(
      x => x.Id == taskId && x.FirmId == actor.FirmId, ct);
    if (taskSnapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var guard = await LockClientAsync(db, actor.FirmId, taskSnapshot.ClientId, ct);
    if (!guard.Succeeded) return guard;
    var task = await LoadTaskForUpdateAsync(db, actor.FirmId, taskId, ct);
    if (task is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeTaskAsync(db, actor, task, ApprovalRoles, ct);
    if (!auth.Succeeded) return auth;
    var workflowBinding = await LockWorkflowBindingAsync(db, actor.FirmId, task.Id, ct);
    if (expectedRevision.HasValue && (workflowBinding is null || workflowBinding.Revision != expectedRevision.Value))
      return CommandResult.Fail(ErrorCodes.StaleRevision, "The workflow task changed. Refresh it and try again.");
    if (task.Status is PracticeTimeStates.TaskCompleted or PracticeTimeStates.TaskCancelled)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "A closed task cannot be assigned.");
    if (!reassign && task.AssigneeUserId.HasValue)
      return CommandResult.Fail(ErrorCodes.ProtectedState, "The task is already assigned; use reassign.");
    var assignee = await ValidateAssigneeAsync(db, actor.FirmId, assigneeUserId,
      task.ClientId, task.EngagementId, ct);
    if (assignee is not null) return assignee;
    if (reassign && task.AssigneeUserId == assigneeUserId) return CommandResult.Ok();
    task.AssigneeUserId = assigneeUserId;
    if (task.Status == PracticeTimeStates.TaskOpen)
      task.Status = PracticeTimeStates.TaskInProgress;
    if (workflowBinding is not null)
    {
      if (workflowBinding.Revision == long.MaxValue)
        return CommandResult.Fail(ErrorCodes.ProtectedState, "The workflow task revision cannot advance further.");
      workflowBinding.AssigneeUserIdSnapshot = assigneeUserId;
      workflowBinding.AssignmentSource = reassign ? "MANUAL_REASSIGNMENT" : "MANUAL";
      workflowBinding.Revision++;
      AddWorkflowTaskActivity(db, actor, task, workflowBinding,
        reassign ? WorkflowTaskActivityKinds.Reassigned : WorkflowTaskActivityKinds.Assigned,
        assigneeUserId, workflowBinding.Revision, DateTimeOffset.UtcNow);
    }
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  private static Task<CommandResult> AuthorizeTaskAsync(
    IAuditSphereDbContext db, ActorContext actor, WorkTask task, string[] roles, CancellationToken ct) =>
    AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, task.ClientId, task.EngagementId, roles, InternalOnly: true,
        RequireFirmWide: task.ClientId is null && task.EngagementId is null), ct);

  internal static void AddWorkflowTaskActivity(
    IAuditSphereDbContext db, ActorContext actor, WorkTask task, WorkflowTaskBinding binding,
    string kind, Guid? assigneeUserId, long revision, DateTimeOffset occurredAt,
    DateOnly? previousDueDate = null, DateOnly? newDueDate = null, string? reason = null)
  {
    db.WorkflowTaskActivities.Add(new WorkflowTaskActivity
    {
      Id = Guid.CreateVersion7(),
      FirmId = actor.FirmId,
      ClientId = binding.ClientId,
      EngagementId = binding.EngagementId,
      WorkTaskId = task.Id,
      WorkflowTaskBindingId = binding.Id,
      Kind = kind,
      ActorUserId = actor.UserId,
      AssigneeUserId = assigneeUserId,
      TaskRevision = revision,
      PreviousDueDate = previousDueDate,
      NewDueDate = newDueDate,
      OccurredAt = occurredAt,
      Reason = reason
    });
  }

  /// <summary>Read-only rate lookup used for capture: the exact approved card, else an explicit STE alias, else fail closed.</summary>
  public static async Task<CommandResult<RateCardVersion?>> ResolveRateAsync(
    IAuditSphereDbContext db, Guid firmId, string role, string activity, string currency,
    string billableClassification, CancellationToken ct)
  {
    if (!string.Equals(billableClassification.Trim(), PracticeTimeStates.Billable, StringComparison.OrdinalIgnoreCase))
      return CommandResult<RateCardVersion?>.Ok(null);
    var normalizedCurrency = currency.Trim().ToUpperInvariant();
    var card = await ApprovedCardOrAliasAsync(db, firmId, role, activity, normalizedCurrency, ct);
    return card is null
      ? CommandResult<RateCardVersion?>.Fail("time.rate-missing", "An approved rate card is required for billable time.")
      : CommandResult<RateCardVersion?>.Ok(card);
  }

  /// <summary>
  /// The one rate lookup that time capture, budgets and quotations share, so the same role name prices the same way everywhere.
  /// An exact approved card always wins. Only an explicit STE alias (for example Senior for Audit Supervisor) may borrow a card;
  /// any other unknown role has no rate and the caller fails closed.
  /// </summary>
  internal static async Task<RateCardVersion?> ApprovedCardOrAliasAsync(IAuditSphereDbContext db, Guid firmId, string role, string activity,
    string normalizedCurrency, CancellationToken ct, bool stored = false)
  {
    var card = await ApprovedCardAsync(db, firmId, role.Trim(), activity.Trim(), normalizedCurrency, ct, stored);
    if (card is null && SteChargeOutRateBaseline.CanonicalRole(role.Trim()) is { } canonical && canonical != role.Trim())
      card = await ApprovedCardAsync(db, firmId, canonical, activity.Trim(), normalizedCurrency, ct, stored);
    return card;
  }

  private static Task<RateCardVersion?> ApprovedCardAsync(IAuditSphereDbContext db, Guid firmId, string role, string activity, string currency,
    CancellationToken ct, bool stored = false) =>
    // A preview hashes the rate, so it reads the stored row and never a tracked copy that may carry a different decimal scale.
    (stored ? db.RateCardVersions.AsNoTracking() : db.RateCardVersions).Where(x => x.FirmId == firmId && x.Role == role && x.Activity == activity &&
      x.Currency == currency && x.Status == PracticeTimeStates.RateApproved)
      .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);

  private static async Task<bool> HasOverlapAsync(
    IAuditSphereDbContext db, Guid firmId, Guid userId, SaveTimeDraftRequest request,
    Guid? excludedId, CancellationToken ct)
  {
    var end = request.StartMinute + request.DurationMinutes;
    return await db.TimeEntries.AsNoTracking().AnyAsync(x => x.FirmId == firmId && x.UserId == userId &&
      x.WorkDate == request.WorkDate && x.Status != PracticeTimeStates.TimeSuperseded &&
      (!excludedId.HasValue || x.Id != excludedId.Value) &&
      x.StartMinute < end && x.StartMinute + x.DurationMinutes > request.StartMinute, ct);
  }

  internal static IQueryable<RoleGrant> CoveringAssigneeGrants(
    IAuditSphereDbContext db, Guid firmId, Guid? clientId, Guid? engagementId)
  {
    var now = DateTimeOffset.UtcNow;
    return db.RoleGrants.AsNoTracking().Where(g => g.FirmId == firmId && g.RevokedAt == null &&
      (g.ExpiresAt == null || g.ExpiresAt > now) &&
      ((g.ClientId == null && g.EngagementId == null) ||
       (clientId.HasValue && g.ClientId == clientId && (g.EngagementId == null || g.EngagementId == engagementId))));
  }

  private static async Task<CommandResult?> ValidateAssigneeAsync(
    IAuditSphereDbContext db, Guid firmId, Guid? userId, Guid? clientId, Guid? engagementId,
    CancellationToken ct)
  {
    if (!userId.HasValue) return null;
    var grants = CoveringAssigneeGrants(db, firmId, clientId, engagementId);
    var covered = await db.Users.AsNoTracking().Where(u => u.Id == userId && u.FirmId == firmId &&
        !u.Disabled && u.UserKind == "Staff")
      .Select(u => (bool?)grants.Any(g => g.UserId == u.Id)).SingleOrDefaultAsync(ct);
    return covered switch
    {
      true => null,
      false => CommandResult.Fail(ErrorCodes.ScopeDenied, "The assignee has no active grant for this scope."),
      null => CommandResult.Fail(ErrorCodes.ScopeDenied, "The assignee is not an active staff user in this firm.")
    };
  }

  private static async Task<bool> IsElevatedAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid? clientId, Guid? engagementId, CancellationToken ct) =>
    (await AuthorizationDecision.AuthorizeAsync(db, actor,
      new(actor.FirmId, clientId, engagementId, ApprovalRoles, InternalOnly: true,
        RequireFirmWide: clientId is null && engagementId is null), ct)).Succeeded;

  private static Task<FirmSafetyState?> LockFirmAsync(
    IAuditSphereDbContext db, Guid firmId, CancellationToken ct) =>
    db.FirmSafetyStates.FromSqlInterpolated(
      $"SELECT * FROM firm_safety_states WHERE id = {firmId} FOR UPDATE").SingleOrDefaultAsync(ct);

  private static Task<WorkTask?> LoadTaskForUpdateAsync(
    IAuditSphereDbContext db, Guid firmId, Guid taskId, CancellationToken ct) =>
    db.WorkTasks.FromSqlInterpolated(
      $"SELECT * FROM work_tasks WHERE id = {taskId} AND firm_id = {firmId} FOR UPDATE").SingleOrDefaultAsync(ct);

  private static Task<WorkflowTaskBinding?> LockWorkflowBindingAsync(
    IAuditSphereDbContext db, Guid firmId, Guid taskId, CancellationToken ct) =>
    db.WorkflowTaskBindings.FromSqlInterpolated(
      $"SELECT * FROM workflow_task_bindings WHERE work_task_id = {taskId} AND firm_id = {firmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);

  private static Task<TimeEntry?> LoadTimeForUpdateAsync(
    IAuditSphereDbContext db, Guid firmId, Guid entryId, CancellationToken ct) =>
    db.TimeEntries.FromSqlInterpolated(
      $"SELECT * FROM time_entries WHERE id = {entryId} AND firm_id = {firmId} FOR UPDATE").SingleOrDefaultAsync(ct);

  private static async Task<CommandResult> LockClientAsync(
    IAuditSphereDbContext db, Guid firmId, Guid? clientId, CancellationToken ct)
  {
    if (!clientId.HasValue) return CommandResult.Ok();
    var guard = await db.ClientSafetyStates.FromSqlInterpolated(
      $"SELECT * FROM client_safety_states WHERE id = {clientId} AND firm_id = {firmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);
    return guard is null
      ? CommandResult.Fail(ErrorCodes.GateBlocked, "Client safety state is unavailable.")
      : CommandResult.Ok();
  }

  private static string? ValidateTime(SaveTimeDraftRequest request)
  {
    var error = Required(request.Role, "Time role") ?? Required(request.Activity, "Time activity");
    if (error is not null) return error;
    if (request.StartMinute is < 0 or > 1439 || request.DurationMinutes is < 1 or > 1440 ||
        request.StartMinute + request.DurationMinutes > 1440)
      return "Time must fit within one bounded 24-hour work date.";
    if (!Classifications.Contains(request.BillableClassification.Trim().ToUpperInvariant()))
      return "Billable classification is invalid.";
    if (!NarrativeVisibilities.Contains(request.NarrativeVisibility.Trim().ToUpperInvariant()))
      return "Narrative visibility is invalid.";
    return string.Equals(request.BillableClassification.Trim(), PracticeTimeStates.Billable,
      StringComparison.OrdinalIgnoreCase) ? CurrencyError(request.Currency) : null;
  }

  private static string? ValidateCorrection(CorrectTimeRequest request)
  {
    if (request.StartMinute is < 0 or > 1439 || request.DurationMinutes is < 1 or > 1440 ||
        request.StartMinute + request.DurationMinutes > 1440)
      return "Time must fit within one bounded 24-hour work date.";
    if (string.IsNullOrWhiteSpace(request.Activity)) return "Time activity is required.";
    // The legacy reason remains optional; supplied text must fit the immutable time-change receipt column.
    if (request.Reason is { } reason && reason.Trim().Length > 2000)
      return "A correction reason is limited to 2,000 characters for retained time-change evidence.";
    return NarrativeVisibilities.Contains(request.NarrativeVisibility.Trim().ToUpperInvariant())
      ? null : "Narrative visibility is invalid.";
  }

  private static string? ValidateRateCard(RateCardDraftRequest request) =>
    Required(request.Role, "Rate role") ?? Required(request.Activity, "Rate activity") ??
    CurrencyError(request.Currency) ?? ExactMoneyError(request.RatePerHour, "Hourly rate");

  private static string NormalizePhase(string? phase) =>
    string.IsNullOrWhiteSpace(phase) ? BudgetPhases.Unassigned : phase.Trim().ToUpperInvariant();

  private static string? PhaseError(string? phase, string? riskArea) =>
    !string.IsNullOrWhiteSpace(phase) && !BudgetPhases.Assignable.Contains(phase.Trim().ToUpperInvariant())
      ? "The phase must be Planning, Fieldwork, Completion or Reporting."
      : riskArea?.Trim().Length > 120 ? "The risk area is limited to 120 characters." : null;

  /// <summary>
  /// Budget versus approved actual by phase and risk area. Every forecast line and every approved hour lands in
  /// exactly one bucket (legacy rows in UNASSIGNED), so the bucket totals reconcile to the engagement totals.
  /// </summary>
  public static async Task<CommandResult<BudgetBreakdownView>> GetBudgetBreakdownAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var summary = await GetBudgetActualAsync(db, actor, engagementId, null, ct);
    if (!summary.Succeeded) return CommandResult<BudgetBreakdownView>.Fail(summary.ErrorCode!, summary.Message!);
    var lines = await db.BudgetLines.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementBudgetId == summary.Value!.BudgetId).ToListAsync(ct);
    var entries = await db.TimeEntries.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
      x.Status == PracticeTimeStates.TimeApproved).ToListAsync(ct);
    var budgetCurrency = await db.EngagementBudgets.AsNoTracking().Where(x =>
      x.FirmId == actor.FirmId && x.Id == summary.Value!.BudgetId).Select(x => x.Currency).SingleAsync(ct);
    var actuals = CalculateBudgetActuals(budgetCurrency, entries);
    var keys = lines.Select(x => (x.Phase, BudgetRiskArea(x.RiskArea))).Concat(entries.Select(x => (x.Phase, BudgetRiskArea(x.RiskArea))))
      .Distinct().OrderBy(x => Array.IndexOf(BudgetPhases.Assignable, x.Item1) is var i && i < 0 ? 99 : i).ThenBy(x => x.Item2, StringComparer.Ordinal);
    var rows = keys.Select(k =>
    {
      actuals.Rows.TryGetValue(k, out var actual);
      return new BudgetBreakdownRow(k.Item1, k.Item2,
        lines.Where(x => x.Phase == k.Item1 && BudgetRiskArea(x.RiskArea) == k.Item2).Sum(x => x.ForecastMinutes),
        MoneyPolicy.Normalize(lines.Where(x => x.Phase == k.Item1 && BudgetRiskArea(x.RiskArea) == k.Item2).Sum(x => x.ForecastCost)),
        actual is null ? 0 : actual.ActualMinutes, actual is null ? 0m : actual.ActualCost);
    }).ToList();
    var s = summary.Value!;
    return CommandResult<BudgetBreakdownView>.Ok(new(s.BudgetId, s.BudgetVersion, rows, s.ForecastMinutes, s.ForecastCost,
      actuals.ActualMinutes, actuals.ActualCost));
  }

  private static string? ValidateBudget(ReviseBudgetRequest request)
  {
    if (!request.Lines.Any() || request.Lines.Count > 200) return "A budget needs 1 to 200 lines.";
    var currencyError = CurrencyError(request.Currency);
    if (currencyError is not null) return currencyError;
    var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var line in request.Lines)
    {
      if (string.IsNullOrWhiteSpace(line.Role) || string.IsNullOrWhiteSpace(line.Activity))
        return "Budget role and activity are required.";
      if (line.ForecastMinutes is < 1 or > 10_000_000)
        return "Forecast minutes are outside the supported bound.";
      if (PhaseError(line.Phase, line.RiskArea) is { } phaseError) return phaseError;
      if (!keys.Add($"{line.Role.Trim()}\n{line.Activity.Trim()}\n{NormalizePhase(line.Phase)}\n{TrimOrNull(line.RiskArea)?.ToUpperInvariant()}"))
        return "A budget cannot repeat the same role, activity, phase and risk-area line.";
    }
    return null;
  }

  private static readonly string[] Classifications =
    [PracticeTimeStates.Billable, PracticeTimeStates.NonBillable, PracticeTimeStates.NoCharge];
  private static readonly string[] NarrativeVisibilities =
    [PracticeTimeStates.NarrativeInternal, PracticeTimeStates.NarrativeClientVisible];

  private static string? Required(string value, string name) =>
    string.IsNullOrWhiteSpace(value) ? $"{name} is required." : null;

  private static string? CurrencyError(string currency) =>
    currency.Trim().Length == 3 && currency.All(char.IsLetter)
      ? null : "Currency must be a three-letter code.";

  private static string? ExactMoneyError(decimal amount, string name) =>
    amount >= 0 && MoneyPolicy.Normalize(amount) == amount
      ? null : $"{name} must be non-negative and have at most 6 decimals.";

  private static string? TrimOrNull(string? value) =>
    string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
