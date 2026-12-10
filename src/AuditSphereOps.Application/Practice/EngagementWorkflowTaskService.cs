using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;

namespace AuditSphereOps.Application.Practice;

public sealed record WorkflowTaskCreateRequest(
  string Title,
  string Phase,
  int Ordinal,
  DateOnly? DueDate = null,
  int? PlannedEffortMinutes = null,
  Guid? AssigneeUserId = null,
  Guid? MappingVersionId = null,
  string? FsliCode = null,
  string? AssignedRole = null,
  Guid IdempotencyKey = default,
  bool? RequiredTask = null);

public sealed record WorkflowTaskRow(
  Guid Id,
  string Title,
  string Phase,
  int Ordinal,
  string Status,
  Guid? AssigneeUserId,
  string? AssigneeDisplayName,
  string? AssignedRole,
  DateOnly? DueDate,
  int? PlannedEffortMinutes,
  Guid? MappingVersionId,
  string? FsliCode,
  Guid? TemplateRevisionId,
  int Generation,
  long Revision,
  DateTimeOffset CreatedAt,
  Guid? ReminderRuleId = null, Guid? ReminderRuleRevisionId = null, Guid? ReminderOperationId = null,
  WorkflowReminderTaskOrigin? ReminderSource = null, bool CanOpenReminderRule = false, bool OnHold = false,
  bool CanComplete = false, bool CanChangeDueDate = false, bool CanAssign = false, bool CanCancel = false,
  bool CanReopen = false, bool CanSuspend = false, bool CanResume = false,
  int UnmetTaskDependencies = 0, int UnmetEvidencePrerequisites = 0);

public sealed record WorkflowTaskWorkspace(
  Guid EngagementId,
  IReadOnlyList<WorkflowTaskRow> Tasks,
  bool Truncated);
public sealed record WorkflowTaskMappingOptions(
  Guid EngagementId,
  Guid? MappingVersionId,
  IReadOnlyList<string> FsliCodes,
  bool Truncated);
public sealed record WorkflowTaskAssigneeOption(Guid UserId, string DisplayName);

/// <summary>
/// Workflow task coordination over the existing WorkTask and time-entry records. Task completion is operational only and
/// is deliberately not consulted by the protected engagement lifecycle.
/// </summary>
public static class EngagementWorkflowTaskService
{
  private static readonly string[] WorkRoles = ["Senior", "Staff", "Manager", "Partner", "Administrator"];

  public static Task<CommandResult<WorkflowTaskWorkspace>> GetAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default) =>
    GetAsync(db, actor, engagementId, selectedTaskId: null, ct: ct);

  public static async Task<CommandResult<WorkflowTaskWorkspace>> GetAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, Guid? selectedTaskId,
    CancellationToken ct = default)
  {
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, EngagementId: engagementId, RequiredRoles: WorkRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<WorkflowTaskWorkspace>.Fail(auth.ErrorCode!, auth.Message!);

    var rows = await (from binding in db.WorkflowTaskBindings.AsNoTracking()
                      join task in db.WorkTasks.AsNoTracking()
                        on new { binding.FirmId, WorkTaskId = binding.WorkTaskId }
                        equals new { task.FirmId, WorkTaskId = task.Id }
                      where binding.FirmId == actor.FirmId && binding.EngagementId == engagementId &&
                        (!selectedTaskId.HasValue || task.Id == selectedTaskId.Value)
                      orderby binding.Phase, binding.Ordinal, binding.Id
                      select new WorkflowTaskRow(task.Id, task.Title, binding.Phase, binding.Ordinal, task.Status,
                        binding.AssigneeUserIdSnapshot, null, binding.AssignedRole, task.DueDate, binding.PlannedEffortMinutes, task.MappingVersionId,
                        task.FsliCode, binding.TemplateRevisionId, binding.Generation, binding.Revision, binding.CreatedAt,
                        null, binding.ReminderRuleRevisionId, binding.ReminderOperationId, null, false, binding.HeldAt != null))
      .Take(501).ToListAsync(ct);
    var truncated = rows.Count > 500;
    if (truncated) rows.RemoveAt(rows.Count - 1);
    var assigneeIds = rows.Where(x => x.AssigneeUserId.HasValue).Select(x => x.AssigneeUserId!.Value).Distinct().ToArray();
    var assignees = assigneeIds.Length == 0 ? new Dictionary<Guid, string>() :
      await db.Users.AsNoTracking().Where(x => x.FirmId == actor.FirmId && assigneeIds.Contains(x.Id))
        .ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);
    rows = rows.Select(x => x with
      { AssigneeDisplayName = x.AssigneeUserId is { } id ? assignees.GetValueOrDefault(id) : null }).ToList();
    if (rows.Any(x => x.ReminderRuleRevisionId is not null))
    {
      var revisionIds = rows.Where(x => x.ReminderRuleRevisionId is not null)
        .Select(x => x.ReminderRuleRevisionId!.Value).Distinct().ToArray();
      var ruleIds = await db.WorkflowReminderRuleRevisions.AsNoTracking().Where(x =>
        x.FirmId == actor.FirmId && revisionIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.RuleId, ct);
      var operationIds = rows.Where(x => x.ReminderOperationId is not null)
        .Select(x => x.ReminderOperationId!.Value).Distinct().ToArray();
      var operations = await db.DurableOperations.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.EngagementId == engagementId && operationIds.Contains(x.Id) &&
        x.OperationKind == WorkflowReminderTaskHandler.Kind).ToDictionaryAsync(x => x.Id, ct);
      var canOpenRule = (await WorkflowReminderRuleService.AuthorizeReadAsync(db, actor, ct)).Succeeded;
      var enriched = new List<WorkflowTaskRow>();
      foreach (var row in rows)
      {
        WorkflowReminderTaskOrigin? origin = null;
        if (row.ReminderOperationId is { } operationId && operations.TryGetValue(operationId, out var operation) &&
            operation.TargetId == row.ReminderRuleRevisionId && operation.Status == AuditSphereOps.Domain.Completion.OperationState.COMPLETED &&
            operation.ResultIdentity == row.Id.ToString("D") && WorkflowReminderRuntime.HasVerifiedEnvelope(operation))
        {
          var intent = WorkflowReminderTaskHandler.Parse(operation.PayloadJson);
          bool? sourceCurrent = null;
          if (selectedTaskId.HasValue && operation.ClientId is { } clientId)
          {
            var source = await WorkflowReminderRuntime.SourceAsync(db, actor.FirmId, clientId, engagementId,
              intent.SourceKind, intent.SourceId, false, ct);
            sourceCurrent = source is not null && source.Revision == intent.SourceRevision && source.Digest == intent.SourceDigest;
          }
          origin = new(intent.SourceKind, intent.SourceId, intent.SourceRevision, intent.DueRevision,
            intent.SourceDueDate, intent.SourceKind == "TASK_DUE"
              ? $"/app/work?engagementId={engagementId:D}&taskId={intent.SourceId:D}"
              : $"/app/engagements/{engagementId:D}/pbc", intent.RecipientUserId, sourceCurrent);
        }
        enriched.Add(row with
        {
          ReminderRuleId = row.ReminderRuleRevisionId is { } revisionId ? ruleIds.GetValueOrDefault(revisionId) : null,
          ReminderSource = origin, CanOpenReminderRule = canOpenRule
        });
      }
      rows = enriched;
    }

    var elevatedAuth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, EngagementId: engagementId, RequiredRoles: ["Administrator", "Partner", "Manager"], InternalOnly: true), ct);
    var canElevatedManage = elevatedAuth.Succeeded;

    int unmetDependencies = 0;
    int unmetEvidence = 0;
    bool hasUnresolvedPbc = false;
    if (selectedTaskId.HasValue && rows.Count > 0)
    {
      var targetRow = rows[0];
      var targetBinding = await db.WorkflowTaskBindings.AsNoTracking().FirstOrDefaultAsync(
        b => b.FirmId == actor.FirmId && b.EngagementId == engagementId && b.WorkTaskId == targetRow.Id, ct);
      if (targetBinding is not null)
      {
        var currentnessResult = await WorkflowTaskCurrentnessQuery.ForBindingsAsync(db, actor.FirmId,
          new Dictionary<Guid, Guid> { [targetBinding.Id] = targetBinding.EngagementId }, ct);
        if (!currentnessResult.Succeeded)
          return CommandResult<WorkflowTaskWorkspace>.Fail(currentnessResult.ErrorCode!, currentnessResult.Message!);
        var currentness = currentnessResult.Value!;
        unmetDependencies = currentness.Dependencies.Count(dependency =>
          dependency.SuccessorBindingId == targetBinding.Id &&
          !currentness.CurrentCompletedBindingIds.Contains(dependency.PredecessorBindingId));

        var evidence = currentness.EvidenceBySeed;
        unmetEvidence = evidence.GetValueOrDefault(targetBinding.Id)?.Count(r =>
          r.State == WorkflowEvidenceRuleStates.Required && !r.Satisfied) ?? 0;
        if (await WorkflowTaskCurrentnessQuery.HasPendingPbcLinkAsync(db, targetBinding, ct)) unmetEvidence++;

        hasUnresolvedPbc = targetBinding.PbcRequestId is { } pbcId && await db.PbcRequests.AsNoTracking().AnyAsync(
          p => p.FirmId == actor.FirmId && p.Id == pbcId && p.State != PbcStates.Accepted && p.State != PbcStates.Closed, ct);
      }
    }

    rows = rows.Select(x =>
    {
      var isActive = x.Status == PracticeTimeStates.TaskOpen || x.Status == PracticeTimeStates.TaskInProgress;
      var canChangeDueDate = isActive && canElevatedManage;
      var canAssign = isActive && canElevatedManage;
      var canCancel = isActive && canElevatedManage;
      var canHold = isActive && x.Revision < long.MaxValue && canElevatedManage;
      var canSuspend = canHold && !x.OnHold;
      var canResume = canHold && x.OnHold;
      var canReopen = canElevatedManage && (x.Status == PracticeTimeStates.TaskCancelled || x.Status == PracticeTimeStates.TaskCompleted);
      var canComplete = isActive && !x.OnHold && unmetDependencies == 0 && unmetEvidence == 0 && !hasUnresolvedPbc &&
        (x.AssigneeUserId == actor.UserId || canElevatedManage);
      return x with
      {
        CanComplete = canComplete,
        CanChangeDueDate = canChangeDueDate,
        CanAssign = canAssign,
        CanCancel = canCancel,
        CanReopen = canReopen,
        CanSuspend = canSuspend,
        CanResume = canResume,
        UnmetTaskDependencies = unmetDependencies,
        UnmetEvidencePrerequisites = unmetEvidence
      };
    }).ToList();

    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, EngagementId: engagementId, RequiredRoles: WorkRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<WorkflowTaskWorkspace>.Fail(auth.ErrorCode!, auth.Message!);
    return CommandResult<WorkflowTaskWorkspace>.Ok(new WorkflowTaskWorkspace(engagementId, rows, truncated));
  }

  /// <summary>Returns only bounded destination codes from the current approved mapping for this exact authorized engagement.</summary>
  public static async Task<CommandResult<WorkflowTaskMappingOptions>> GetMappingOptionsAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, EngagementId: engagementId, RequiredRoles: WorkRoles, InternalOnly: true), ct);
    if (!auth.Succeeded)
      return CommandResult<WorkflowTaskMappingOptions>.Fail(auth.ErrorCode!, auth.Message!);

    var clientId = await db.Engagements.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.Id == engagementId)
      .Select(x => (Guid?)x.PracticeClientId).SingleOrDefaultAsync(ct);
    if (clientId is null)
      return CommandResult<WorkflowTaskMappingOptions>.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var approvedMappings = db.MappingVersions.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.ClientId == clientId && x.EngagementId == engagementId && x.Status == AccountingPackageStates.MappingApproved);
    var mappingVersionId = await approvedMappings.OrderByDescending(x => x.ApprovedAt).ThenByDescending(x => x.Version)
      .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

    IReadOnlyList<string> fsliCodes = [];
    var truncated = false;
    if (mappingVersionId is { } currentMappingId)
    {
      var codes = await db.MappingAllocations.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
          x.ClientId == clientId && x.EngagementId == engagementId && x.MappingVersionId == currentMappingId)
        .Select(x => x.DestinationCode).Distinct().OrderBy(x => x).Take(MappingApprovalWorkspace.MaximumAllocations + 1)
        .ToListAsync(ct);
      truncated = codes.Count > MappingApprovalWorkspace.MaximumAllocations;
      if (!truncated) fsliCodes = codes;

    }

    // Do not present a superseded version, or a newly approved mapping as absent, if the set changed during the read.
    var finalMappingVersionId = await approvedMappings.OrderByDescending(x => x.ApprovedAt).ThenByDescending(x => x.Version)
      .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
    if (finalMappingVersionId != mappingVersionId)
      return CommandResult<WorkflowTaskMappingOptions>.Fail(ErrorCodes.StaleRevision,
        "The approved mapping changed while its destinations were loading. Refresh and try again.");

    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, clientId, engagementId, WorkRoles, InternalOnly: true), ct);
    return auth.Succeeded
      ? CommandResult<WorkflowTaskMappingOptions>.Ok(new(engagementId, mappingVersionId, fsliCodes, truncated))
      : CommandResult<WorkflowTaskMappingOptions>.Fail(auth.ErrorCode!, auth.Message!);
  }

  public static async Task<CommandResult> EnsureTaskScopeAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, Guid taskId, CancellationToken ct = default)
  {
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, EngagementId: engagementId, RequiredRoles: WorkRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return auth;
    var linked = await db.WorkflowTaskBindings.AsNoTracking().AnyAsync(x =>
      x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.WorkTaskId == taskId, ct);
    return linked ? CommandResult.Ok() : CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
  }

  /// <summary>Active staff who meet the same firm/client/engagement grant boundary enforced by task assignment.</summary>
  public static async Task<CommandResult<IReadOnlyList<WorkflowTaskAssigneeOption>>> GetAssigneeOptionsAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.Id == engagementId, ct);
    if (engagement is null)
      return CommandResult<IReadOnlyList<WorkflowTaskAssigneeOption>>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagement.Id,
        PracticeTimeService.ApprovalRoles, InternalOnly: true), ct);
    if (!auth.Succeeded)
      return CommandResult<IReadOnlyList<WorkflowTaskAssigneeOption>>.Fail(auth.ErrorCode!, auth.Message!);

    var grants = PracticeTimeService.CoveringAssigneeGrants(db, actor.FirmId, engagement.PracticeClientId, engagement.Id);
    var options = await db.Users.AsNoTracking().Where(user => user.FirmId == actor.FirmId &&
        user.UserKind == "Staff" && !user.Disabled && grants.Any(g => g.UserId == user.Id))
      .OrderBy(user => user.DisplayName).ThenBy(user => user.Id).Take(200)
      .Select(user => new WorkflowTaskAssigneeOption(user.Id, user.DisplayName)).ToListAsync(ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagement.Id,
        PracticeTimeService.ApprovalRoles, InternalOnly: true), ct);
    return auth.Succeeded
      ? CommandResult<IReadOnlyList<WorkflowTaskAssigneeOption>>.Ok(options)
      : CommandResult<IReadOnlyList<WorkflowTaskAssigneeOption>>.Fail(auth.ErrorCode!, auth.Message!);
  }

  public static async Task<CommandResult<Guid>> CreateAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, WorkflowTaskCreateRequest request,
    CancellationToken ct = default)
  {
    var title = request.Title?.Trim();
    if (string.IsNullOrWhiteSpace(title) || title.Length > 300)
      return CommandResult<Guid>.Fail("workflow.task-invalid", "Enter a task title of 1 to 300 characters.");
    if (!WorkflowTaskPhases.All.Contains(request.Phase, StringComparer.Ordinal) || request.Ordinal is < 1 or > 100000)
      return CommandResult<Guid>.Fail("workflow.task-invalid", "Choose a valid workflow phase and positive ordering number.");
    if (request.PlannedEffortMinutes is < 1 or > 1000000)
      return CommandResult<Guid>.Fail("workflow.task-invalid", "Planned effort must be between 1 and 1,000,000 minutes.");
    if (request.IdempotencyKey == Guid.Empty)
      return CommandResult<Guid>.Fail("workflow.task-invalid", "A stable task request key is required.");
    var assignedRole = string.IsNullOrWhiteSpace(request.AssignedRole) ? null : request.AssignedRole.Trim();
    if (assignedRole is not null && !StaffingLevels.All.Contains(assignedRole, StringComparer.Ordinal))
      return CommandResult<Guid>.Fail("workflow.task-invalid", "Choose a supported staffing level for the optional role requirement.");

    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, EngagementId: engagementId, RequiredRoles: WorkRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == actor.FirmId && x.Id == engagementId, ct);
    if (engagement is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var binding = new WorkflowTaskBinding
    {
      Phase = request.Phase,
      Ordinal = request.Ordinal,
      SourceKey = $"MANUAL:{request.IdempotencyKey:N}",
      CreationRequestDigest = CreateRequestDigest(engagementId, title, request, assignedRole),
      Generation = 1,
      PlannedEffortMinutes = request.PlannedEffortMinutes,
      DueDatePolicy = "MANUAL",
      AssignedRole = assignedRole,
      RequiredTask = request.RequiredTask,
      AssignmentSource = "MANUAL"
    };
    return await PracticeTimeService.CreateWorkflowTaskAsync(db, actor,
      new CreateTaskRequest(title, engagement.PracticeClientId, engagementId, request.AssigneeUserId,
        DueDate: request.DueDate, MappingVersionId: request.MappingVersionId, FsliCode: request.FsliCode), binding, ct);
  }

  private static string CreateRequestDigest(Guid engagementId, string title,
    WorkflowTaskCreateRequest request, string? assignedRole)
  {
    var core = new
    {
      engagementId,
      title,
      phase = request.Phase,
      ordinal = request.Ordinal,
      dueDate = request.DueDate?.ToString("yyyy-MM-dd"),
      plannedEffortMinutes = request.PlannedEffortMinutes,
      assigneeUserId = request.AssigneeUserId,
      mappingVersionId = request.MappingVersionId,
      fsliCode = string.IsNullOrWhiteSpace(request.FsliCode) ? null : request.FsliCode.Trim(),
      assignedRole
    };
    // Requests without a designation keep their earlier digest, so in-flight retries still match.
    var canonical = request.RequiredTask is { } requiredTask
      ? JsonSerializer.SerializeToUtf8Bytes(new { core, requiredTask })
      : JsonSerializer.SerializeToUtf8Bytes(core);
    return Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
  }

  public static Task<CommandResult> AssignAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, Guid assigneeUserId,
    long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.AssignWorkflowTaskAsync(db, actor, taskId, assigneeUserId, expectedRevision, ct);

  public static Task<CommandResult> ReassignAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, Guid assigneeUserId,
    long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.ReassignWorkflowTaskAsync(db, actor, taskId, assigneeUserId, expectedRevision, ct);

  public static Task<CommandResult> CompleteAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.CompleteWorkflowTaskAsync(db, actor, taskId, expectedRevision, ct);

  public static Task<CommandResult> ChangeDueDateAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, DateOnly? dueDate,
    long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.ChangeWorkflowTaskDueDateAsync(db, actor, taskId, dueDate, expectedRevision, ct);

  public static Task<CommandResult> CancelAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, string reason,
    long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.CancelWorkflowTaskAsync(db, actor, taskId, reason, expectedRevision, ct);
  public static Task<CommandResult> ReopenAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, string reason,
    long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.ReopenWorkflowTaskAsync(db, actor, taskId, reason, expectedRevision, ct);
  public static Task<CommandResult> SuspendAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, string reason,
    long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.HoldWorkflowTaskAsync(db, actor, taskId, true, reason, expectedRevision, ct);
  public static Task<CommandResult> ResumeAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid taskId, string reason,
    long expectedRevision, CancellationToken ct = default) =>
    PracticeTimeService.HoldWorkflowTaskAsync(db, actor, taskId, false, reason, expectedRevision, ct);

}
