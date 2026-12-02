using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record WorkflowTaskQueueRequest(string View = "MY_TASKS", DateOnly? AfterDueDate = null,
  Guid? AfterTaskId = null, int PageSize = 50, Guid? AssigneeUserId = null, bool UnassignedOnly = false,
  bool IncludeSummary = false, Guid? ClientFilterId = null, Guid? EngagementFilterId = null,
  string? AfterContextKey = null);
public sealed record WorkflowTaskQueueCursor(DateOnly? DueDate, Guid TaskId, string ContextKey);
public sealed record WorkflowTaskQueueRow(Guid TaskId, Guid ClientId, string ClientName, Guid EngagementId,
  string EngagementServiceRoute, string EngagementPeriod, string Title, string Phase, int Ordinal,
  string TaskStatus, Guid? AssigneeUserId, string? AssigneeDisplayName, DateOnly? DueDate,
  Guid? MappingVersionId, string? FsliCode, int UnmetTaskDependencies, bool CanComplete,
  bool CanChangeDueDate, bool CanAssign, long Revision,
  Guid? PbcRequestId, string? PbcState, string? ReviewState, string? ReviewComment,
  int UnmetEvidencePrerequisites = 0, string SourceKey = "", Guid? TemplateRevisionId = null, Guid? TemplateStepId = null,
  bool? RequiredTask = null, bool CanCancel = false, bool CanReopen = false, string? TaskGroupName = null,
  string? ApplicabilityCondition = null, bool OnHold = false, string? HoldReason = null, bool CanSuspend = false,
  bool CanResume = false, bool? ManualRequiredTask = null);
public sealed record WorkflowTaskQueue(string View, IReadOnlyList<WorkflowTaskQueueRow> Tasks,
  bool HasMore, WorkflowTaskQueueCursor? NextCursor, WorkflowTaskQueueSummary? Summary = null);
public sealed record WorkflowTaskQueueCount(string View, string Count);
public sealed record WorkflowTaskQueueSummary(
  DateOnly AsOfDateUtc, IReadOnlyList<WorkflowTaskQueueCount> Counts);

/// <summary>
/// Grant-scoped queue over existing workflow bindings and WorkTask records. Queue views are filters over operational
/// state; audit review decisions remain in their authoritative review services. Optional client/engagement filters
/// only narrow the authorized population. The optional summary counts the complete filtered population of each
/// default view as of the UTC calendar date; assignment filters remain list-only. It is read-only and never persisted.
/// </summary>
public static class WorkflowTaskQueueQuery
{
  private static readonly string[] ReadRoles = ["Administrator", "Partner", "Manager", "Senior", "Staff"];
  private static readonly string[] ElevatedRoles = ["Administrator", "Partner", "Manager"];
  private static readonly string[] ActiveTaskStates = [PracticeTimeStates.TaskOpen, PracticeTimeStates.TaskInProgress];
  private const string MyTasks = "MY_TASKS";
  private const string Team = "TEAM";
  private const string DueToday = "DUE_TODAY";
  private const string Upcoming = "UPCOMING";
  private const string Overdue = "OVERDUE";
  private const string Completed = "COMPLETED";
  private const string WaitingForClient = "WAITING_FOR_CLIENT";
  private const string ChangesRequired = "CHANGES_REQUIRED";
  private const string UnderReview = "UNDER_REVIEW";
  private const string Cancelled = "CANCELLED";
  private const string OnHold = "ON_HOLD";
  private static readonly string[] ClientWaitingPbcStates =
    [PbcStates.Sent, PbcStates.Acknowledged, PbcStates.PartiallyReceived, PbcStates.ClarificationRequired];

  private sealed record QueueGrant(string Role, Guid? ClientId, Guid? EngagementId);
  private sealed record QueueScope(List<QueueGrant> Grants, bool FirmWide, Guid[] Clients, Guid[] Engagements);

  private static Task<CommandResult> AuthorizeReadAsync(IAuditSphereDbContext db, ActorContext actor,
    CancellationToken ct) => AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: ReadRoles, InternalOnly: true), ct);

  private static string CursorContextKey(ActorContext actor, string view, WorkflowTaskQueueRequest request,
    IReadOnlyCollection<QueueGrant> grants, DateOnly today)
  {
    var grantsKey = string.Join(";", grants.OrderBy(x => x.Role, StringComparer.Ordinal)
      .ThenBy(x => x.ClientId).ThenBy(x => x.EngagementId)
      .Select(x => $"{x.Role}:{x.ClientId?.ToString("N") ?? "-"}:{x.EngagementId?.ToString("N") ?? "-"}"));
    var material = string.Join('\n', actor.FirmId.ToString("N"), actor.UserId.ToString("N"), view,
      today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
      request.ClientFilterId?.ToString("N") ?? "-", request.EngagementFilterId?.ToString("N") ?? "-",
      request.AssigneeUserId?.ToString("N") ?? "-", request.UnassignedOnly ? "1" : "0", grantsKey);
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
  }

  private static async Task<QueueScope?> ResolveScopeAsync(IAuditSphereDbContext db, ActorContext actor,
    DateTimeOffset now, CancellationToken ct)
  {
    var grants = await db.RoleGrants.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.UserId == actor.UserId && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now) &&
        ReadRoles.Contains(x.Role))
      .Select(x => new QueueGrant(x.Role, x.ClientId, x.EngagementId)).ToListAsync(ct);
    var firmWide = grants.Any(x => x.ClientId is null && x.EngagementId is null);
    var clientIds = grants.Where(x => x.ClientId.HasValue && x.EngagementId is null)
      .Select(x => x.ClientId!.Value).Distinct().ToArray();
    var engagementGrantPairs = grants.Where(x => x.ClientId.HasValue && x.EngagementId.HasValue)
      .Select(x => new { ClientId = x.ClientId!.Value, EngagementId = x.EngagementId!.Value }).Distinct().ToArray();
    var candidateEngagementIds = engagementGrantPairs.Select(x => x.EngagementId).Distinct().ToArray();
    var engagementScopes = candidateEngagementIds.Length == 0
      ? []
      : await db.Engagements.AsNoTracking().Where(x => x.FirmId == actor.FirmId && candidateEngagementIds.Contains(x.Id))
        .Select(x => new { x.Id, x.PracticeClientId }).ToListAsync(ct);
    var engagementIds = engagementScopes.Where(e => engagementGrantPairs.Any(g =>
        g.EngagementId == e.Id && g.ClientId == e.PracticeClientId))
      .Select(x => x.Id).Distinct().ToArray();
    return !firmWide && clientIds.Length == 0 && engagementIds.Length == 0
      ? null : new QueueScope(grants, firmWide, clientIds, engagementIds);
  }

  internal static async Task<CommandResult> AuthorizeWorkspaceReadAsync(IAuditSphereDbContext db,
    ActorContext actor, CancellationToken ct)
  {
    var authorization = await AuthorizeReadAsync(db, actor, ct);
    if (!authorization.Succeeded) return authorization;
    async Task<bool> HasUsableScopeAsync()
    {
      var now = DateTimeOffset.UtcNow;
      return await db.RoleGrants.AsNoTracking().AnyAsync(g => g.FirmId == actor.FirmId &&
        g.UserId == actor.UserId && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now) &&
        ReadRoles.Contains(g.Role) &&
        ((g.ClientId == null && g.EngagementId == null) ||
         (g.ClientId != null && g.EngagementId == null) ||
         (g.ClientId != null && g.EngagementId != null && db.Engagements.Any(e =>
           e.FirmId == actor.FirmId && e.Id == g.EngagementId && e.PracticeClientId == g.ClientId))), ct);
    }
    // Existence only: the queue owns its full scoped grant enumeration and per-row checks.
    var allowed = await HasUsableScopeAsync();
    authorization = await AuthorizeReadAsync(db, actor, ct);
    if (!authorization.Succeeded) return authorization;
    var current = await HasUsableScopeAsync();
    if (allowed != current) return CommandResult.Fail("scope.changed", "Access changed; refresh the workspace.");
    return current ? CommandResult.Ok() : CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
  }

  public static async Task<CommandResult<WorkflowTaskQueue>> GetAsync(
    IAuditSphereDbContext db, ActorContext actor, WorkflowTaskQueueRequest request, CancellationToken ct = default)
  {
    var view = request.View?.Trim().ToUpperInvariant();
    if (view is not (MyTasks or Team or DueToday or Upcoming or Overdue or Completed or Cancelled or WaitingForClient or ChangesRequired or UnderReview or OnHold) || request.PageSize is < 1 or > 100 ||
        (request.AfterTaskId is null && request.AfterDueDate.HasValue) || request.AssigneeUserId == Guid.Empty ||
        request.ClientFilterId == Guid.Empty || request.EngagementFilterId == Guid.Empty ||
        (request.AfterTaskId is null && request.AfterContextKey is not null) ||
        (request.AfterTaskId is not null && request.AfterContextKey is null) ||
        (request.AfterContextKey is not null && (request.AfterContextKey.Length != 64 || !request.AfterContextKey.All(Uri.IsHexDigit))) ||
        (request.UnassignedOnly && request.AssigneeUserId.HasValue) ||
        (view == MyTasks && (request.UnassignedOnly ||
          (request.AssigneeUserId.HasValue && request.AssigneeUserId != actor.UserId))))
      return CommandResult<WorkflowTaskQueue>.Fail("workflow.queue-invalid",
        "Choose a supported queue view, page size from 1 to 100, and a valid task cursor.");

    var auth = await AuthorizeReadAsync(db, actor, ct);
    if (!auth.Succeeded)
      return CommandResult<WorkflowTaskQueue>.Fail(auth.ErrorCode!, auth.Message!);

    // One UTC calendar cutoff per call: the existing calendar-date meaning of OVERDUE is preserved, never browser time.
    var now = DateTimeOffset.UtcNow;
    var today = DateOnly.FromDateTime(now.UtcDateTime);
    var upcomingEnd = today.DayNumber > DateOnly.MaxValue.DayNumber - 7 ? DateOnly.MaxValue : today.AddDays(7);
    var scope = await ResolveScopeAsync(db, actor, now, ct);
    if (scope is null)
      return CommandResult<WorkflowTaskQueue>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var grants = scope.Grants;
    var firmWide = scope.FirmWide;
    var clientIds = scope.Clients;
    var engagementIds = scope.Engagements;
    var cursorContextKey = CursorContextKey(actor, view!, request, grants, today);
    if (request.AfterTaskId.HasValue &&
        !StringComparer.OrdinalIgnoreCase.Equals(request.AfterContextKey, cursorContextKey))
      return CommandResult<WorkflowTaskQueue>.Fail("workflow.queue-invalid",
        "The queue cursor does not match the current filters. Reset the queue filters and start again.");

    var query = from binding in db.WorkflowTaskBindings.AsNoTracking()
      join task in db.WorkTasks.AsNoTracking() on new { binding.FirmId, WorkTaskId = binding.WorkTaskId }
        equals new { task.FirmId, WorkTaskId = task.Id }
      join engagement in db.Engagements.AsNoTracking() on new { binding.FirmId, Id = binding.EngagementId }
        equals new { engagement.FirmId, engagement.Id }
      join client in db.PracticeClients.AsNoTracking() on new { binding.FirmId, Id = binding.ClientId }
        equals new { client.FirmId, client.Id }
      join templateStepCandidate in db.WorkflowTemplateSteps.AsNoTracking()
        on new { binding.FirmId, binding.TemplateRevisionId, binding.TemplateStepId }
        equals new { templateStepCandidate.FirmId,
          TemplateRevisionId = (Guid?)templateStepCandidate.TemplateRevisionId,
          TemplateStepId = (Guid?)templateStepCandidate.Id }
        into templateSteps
      from templateStep in templateSteps.DefaultIfEmpty()
      join pbcRequest in db.PbcRequests.AsNoTracking()
        on new { binding.FirmId, binding.ClientId, binding.EngagementId, Id = binding.PbcRequestId }
        equals new { pbcRequest.FirmId, pbcRequest.ClientId, pbcRequest.EngagementId, Id = (Guid?)pbcRequest.Id }
        into pbcRequests
      from pbcRequest in pbcRequests.DefaultIfEmpty()
      join reviewResult in db.AuditProcedureResults.AsNoTracking()
        on new { binding.FirmId, binding.ClientId, binding.EngagementId, binding.ReviewProcedureResultId }
        equals new { reviewResult.FirmId, reviewResult.ClientId, reviewResult.EngagementId, ReviewProcedureResultId = (Guid?)reviewResult.Id }
        into reviewResults
      from reviewResult in reviewResults.DefaultIfEmpty()
      join reviewProcedure in db.AuditProcedures.AsNoTracking()
        on new { reviewResult.FirmId, Id = reviewResult.AuditProcedureId }
        equals new { reviewProcedure.FirmId, Id = reviewProcedure.Id }
        into reviewProcedures
      from reviewProcedure in reviewProcedures.DefaultIfEmpty()
      join currentResult in db.AuditProcedureResults.AsNoTracking()
        on new { reviewProcedure.FirmId, reviewProcedure.ClientId, reviewProcedure.EngagementId,
          AuditProcedureId = reviewProcedure.Id, Revision = reviewProcedure.CurrentResultRevision }
        equals new { currentResult.FirmId, currentResult.ClientId, currentResult.EngagementId,
          currentResult.AuditProcedureId, currentResult.Revision }
        into currentResults
      from currentResult in currentResults.DefaultIfEmpty()
      // Reuse the latest retained coordination task when automation is disabled for a later rejection.
      // A newer linked rework task supersedes this projection, never the immutable source binding.
      let representsCurrentCorrection = reviewResult != null && currentResult != null &&
        reviewResult.Status == AuditProcedureResultStatuses.ChangesRequired &&
        currentResult.Status == AuditProcedureResultStatuses.ChangesRequired &&
        currentResult.Revision >= reviewResult.Revision &&
        !db.WorkflowTaskBindings.Any(newerBinding => newerBinding.FirmId == binding.FirmId &&
          newerBinding.ClientId == binding.ClientId && newerBinding.EngagementId == binding.EngagementId &&
          newerBinding.ReviewProcedureResultId != null && db.AuditProcedureResults.Any(newerResult =>
            newerResult.FirmId == binding.FirmId && newerResult.ClientId == binding.ClientId &&
            newerResult.EngagementId == binding.EngagementId && newerResult.Id == newerBinding.ReviewProcedureResultId &&
            newerResult.AuditProcedureId == reviewResult.AuditProcedureId &&
            newerResult.Status == AuditProcedureResultStatuses.ChangesRequired &&
            newerResult.Revision > reviewResult.Revision && newerResult.Revision <= currentResult.Revision))
      let representsExactResubmission = reviewResult != null && currentResult != null &&
        reviewResult.Status == AuditProcedureResultStatuses.ChangesRequired &&
        currentResult.Status == AuditProcedureResultStatuses.Submitted &&
        reviewResult.Revision == currentResult.Revision - 1
      where binding.FirmId == actor.FirmId &&
        (firmWide || clientIds.Contains(binding.ClientId) || engagementIds.Contains(binding.EngagementId))
      select new
      {
        BindingId = binding.Id, binding.Revision, binding.Phase, binding.Ordinal,
        binding.SourceKey, binding.TemplateRevisionId, binding.TemplateStepId,
        RequiredTask = templateStep == null ? (bool?)null : templateStep.RequiredTask,
        // Manual and rework tasks count as required unless created as optional.
        ManualRequiredTask = templateStep == null ? (bool?)(binding.RequiredTask ?? true) : null,
        TaskGroupName = templateStep == null ? null : templateStep.TaskGroupName,
        ApplicabilityCondition = templateStep == null ? null : templateStep.ApplicabilityCondition,
        task.Id, ClientId = binding.ClientId, ClientName = client.LegalName, EngagementId = binding.EngagementId,
        EngagementServiceRoute = engagement.ServiceRoute, EngagementStatus = engagement.Status,
        EngagementPeriod = engagement.PeriodStart + " – " + engagement.PeriodEnd,
        task.Title, task.Status, task.CompletedAt, task.AssigneeUserId, task.DueDate, task.MappingVersionId, task.FsliCode,
        Held = binding.HeldAt != null, binding.HoldReason,
        PendingPbcLink = binding.PbcRequestId == null && templateStep != null && templateStep.PbcObjective != null,
        PbcRequestId = binding.PbcRequestId, PbcState = pbcRequest == null ? null : pbcRequest.State,
        ReviewState = representsCurrentCorrection ? ChangesRequired : representsExactResubmission ? UnderReview : null,
        ReviewComment = representsCurrentCorrection ? currentResult.ReviewComment :
          representsExactResubmission ? reviewResult.ReviewComment : null
      };

    if (request.ClientFilterId.HasValue)
      query = query.Where(x => x.ClientId == request.ClientFilterId.Value);
    if (request.EngagementFilterId.HasValue)
      query = query.Where(x => x.EngagementId == request.EngagementFilterId.Value);

    var waitingEvidenceRules = WorkflowTaskEvidenceQuery.Heads(db, actor.FirmId).Where(x =>
      x.State == WorkflowEvidenceRuleStates.Required && x.Kind == WorkflowEvidenceKinds.AcceptedPbc);
    // Every view is a filter over the same grant-scoped population; null due dates never match a date view.
    // A held task stays in Team and On hold but leaves the personal, date and client-waiting views until it is resumed.
    var myTasks = query.Where(x => x.AssigneeUserId == actor.UserId && ActiveTaskStates.Contains(x.Status) && !x.Held);
    var team = query.Where(x => ActiveTaskStates.Contains(x.Status));
    var actionable = team.Where(x => !x.Held);
    var dueToday = actionable.Where(x => x.DueDate == today);
    var upcoming = actionable.Where(x => x.DueDate > today && x.DueDate <= upcomingEnd);
    var overdue = actionable.Where(x => x.DueDate < today);
    var onHold = team.Where(x => x.Held);
    var waitingForClient = query.Where(x => ActiveTaskStates.Contains(x.Status) && !x.Held &&
      ((x.PbcRequestId.HasValue && x.PbcState != null && ClientWaitingPbcStates.Contains(x.PbcState)) ||
       waitingEvidenceRules.Any(rule => rule.WorkflowTaskBindingId == x.BindingId &&
         db.PbcRequests.Any(pbc => pbc.FirmId == rule.FirmId && pbc.ClientId == rule.ClientId &&
           pbc.EngagementId == rule.EngagementId && pbc.Id == rule.PbcRequestId && ClientWaitingPbcStates.Contains(pbc.State)))));
    var changesRequired = query.Where(x => x.ReviewState == AuditProcedureResultStatuses.ChangesRequired);
    var underReview = query.Where(x => x.ReviewState == UnderReview);
    var completed = query.Where(x => x.Status == PracticeTimeStates.TaskCompleted);
    var cancelled = query.Where(x => x.Status == PracticeTimeStates.TaskCancelled);
    var rowsQuery = view switch
    {
      MyTasks => myTasks,
      Team => team,
      DueToday => dueToday,
      Upcoming => upcoming,
      Overdue => overdue,
      WaitingForClient => waitingForClient,
      ChangesRequired => changesRequired,
      UnderReview => underReview,
      Completed => completed,
      OnHold => onHold,
      _ => cancelled
    };

    // Assignee selection only narrows the already grant-scoped query. It is never an authority source.
    if (request.AssigneeUserId.HasValue)
      rowsQuery = rowsQuery.Where(x => x.AssigneeUserId == request.AssigneeUserId);
    else if (request.UnassignedOnly)
      rowsQuery = rowsQuery.Where(x => x.AssigneeUserId == null);

    if (request.AfterTaskId.HasValue)
    {
      if (request.AfterDueDate.HasValue)
        rowsQuery = rowsQuery.Where(x => x.DueDate == null || x.DueDate > request.AfterDueDate ||
          (x.DueDate == request.AfterDueDate && x.Id.CompareTo(request.AfterTaskId.Value) > 0));
      else
        rowsQuery = rowsQuery.Where(x => x.DueDate == null && x.Id.CompareTo(request.AfterTaskId.Value) > 0);
    }

    // Summary, page and page-detail reads share one snapshot; a caller-owned transaction is used as-is.
    await using var ownedRead = db.Database.CurrentTransaction is null
      ? await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
      : null;
    WorkflowTaskQueueSummary? summary = null;
    if (request.IncludeSummary)
    {
      // Summary counts ignore the selected view, cursor and assignee narrowing; they never widen the scope.
      var counts = new List<WorkflowTaskQueueCount>(7);
      foreach (var (countView, countQuery) in new[]
        {
          (MyTasks, myTasks), (DueToday, dueToday), (Overdue, overdue), (WaitingForClient, waitingForClient),
          (UnderReview, underReview), (ChangesRequired, changesRequired), (Upcoming, upcoming)
        })
        counts.Add(new WorkflowTaskQueueCount(countView,
          (await countQuery.LongCountAsync(ct)).ToString(CultureInfo.InvariantCulture)));
      summary = new WorkflowTaskQueueSummary(today, counts);
    }

    var page = await rowsQuery.OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenBy(x => x.Id)
      .Take(request.PageSize + 1).ToListAsync(ct);
    var hasMore = page.Count > request.PageSize;
    if (hasMore) page.RemoveAt(page.Count - 1);
    if (page.Count == 0)
      return await ScopeUnchangedAsync()
        ? CommandResult<WorkflowTaskQueue>.Ok(new WorkflowTaskQueue(view!, [], false, null, summary))
        : CommandResult<WorkflowTaskQueue>.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var bindingIds = page.Select(x => x.BindingId).ToArray();
    var currentnessResult = await WorkflowTaskCurrentnessQuery.ForBindingsAsync(db, actor.FirmId,
      page.ToDictionary(x => x.BindingId, x => x.EngagementId), ct);
    if (!currentnessResult.Succeeded)
      return CommandResult<WorkflowTaskQueue>.Fail(currentnessResult.ErrorCode!, currentnessResult.Message!);
    var currentness = currentnessResult.Value!;
    var unmet = currentness.Dependencies.Where(dependency => bindingIds.Contains(dependency.SuccessorBindingId) &&
        !currentness.CurrentCompletedBindingIds.Contains(dependency.PredecessorBindingId))
      .Select(dependency => dependency.SuccessorBindingId).ToArray();
    var unmetByBinding = unmet.GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
    var completedPageIds = page.Where(x => x.Status == PracticeTimeStates.TaskCompleted).Select(x => x.BindingId).ToArray();
    var completedDependents = completedPageIds.Length == 0 ? [] : (await (
      from dependency in WorkflowTaskDependencyQuery.Effective(db, actor.FirmId)
      join successor in db.WorkflowTaskBindings.AsNoTracking()
        on new { dependency.FirmId, dependency.ClientId, dependency.EngagementId, Id = dependency.SuccessorBindingId }
        equals new { successor.FirmId, successor.ClientId, successor.EngagementId, successor.Id }
      join successorTask in db.WorkTasks.AsNoTracking()
        on new { successor.FirmId, WorkTaskId = successor.WorkTaskId }
        equals new { successorTask.FirmId, WorkTaskId = successorTask.Id }
      where dependency.FirmId == actor.FirmId && completedPageIds.Contains(dependency.PredecessorBindingId) &&
        successorTask.Status == PracticeTimeStates.TaskCompleted
      select dependency.PredecessorBindingId).Distinct().ToListAsync(ct)).ToHashSet();
    var evidence = currentness.EvidenceBySeed;
    var assigneeIds = page.Where(x => x.AssigneeUserId.HasValue).Select(x => x.AssigneeUserId!.Value).Distinct().ToArray();
    var assignees = assigneeIds.Length == 0 ? new Dictionary<Guid, string>() :
      await db.Users.AsNoTracking().Where(x => x.FirmId == actor.FirmId && assigneeIds.Contains(x.Id))
        .ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);
    if (!await ScopeUnchangedAsync())
      return CommandResult<WorkflowTaskQueue>.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    bool CanElevatedManage(Guid clientId, Guid engagementId) => grants.Any(g =>
      ElevatedRoles.Contains(g.Role) && ((g.ClientId is null && g.EngagementId is null) ||
        (g.ClientId == clientId && (g.EngagementId is null || g.EngagementId == engagementId))));
    var rows = page.Select(x =>
    {
      var unmetCount = unmetByBinding.GetValueOrDefault(x.BindingId);
      var unmetEvidence = evidence.GetValueOrDefault(x.BindingId)?.Count(r =>
        r.State == WorkflowEvidenceRuleStates.Required && !r.Satisfied) ?? 0;
      if (x.PendingPbcLink) unmetEvidence++;
      var pbcComplete = !x.PbcRequestId.HasValue || x.PbcState is PbcStates.Accepted or PbcStates.Closed;
      var canComplete = ActiveTaskStates.Contains(x.Status) && !x.Held && unmetCount == 0 &&
        pbcComplete && unmetEvidence == 0 && (x.AssigneeUserId == actor.UserId || CanElevatedManage(x.ClientId, x.EngagementId));
      var canChangeDueDate = ActiveTaskStates.Contains(x.Status) && CanElevatedManage(x.ClientId, x.EngagementId);
      var canAssign = ActiveTaskStates.Contains(x.Status) && CanElevatedManage(x.ClientId, x.EngagementId);
      var canCancel = ActiveTaskStates.Contains(x.Status) && CanElevatedManage(x.ClientId, x.EngagementId);
      var canHold = ActiveTaskStates.Contains(x.Status) && x.Revision < long.MaxValue && CanElevatedManage(x.ClientId, x.EngagementId);
      return new WorkflowTaskQueueRow(x.Id, x.ClientId, x.ClientName, x.EngagementId,
        x.EngagementServiceRoute, x.EngagementPeriod, x.Title, x.Phase, x.Ordinal, x.Status,
        x.AssigneeUserId, x.AssigneeUserId is { } userId ? assignees.GetValueOrDefault(userId) : null,
        x.DueDate, x.MappingVersionId, x.FsliCode, unmetCount, canComplete, canChangeDueDate, canAssign, x.Revision,
        x.PbcRequestId, x.PbcState, x.ReviewState, x.ReviewComment, unmetEvidence,
        x.SourceKey, x.TemplateRevisionId, x.TemplateStepId, x.RequiredTask, canCancel,
        (x.Status == PracticeTimeStates.TaskCancelled && !x.CompletedAt.HasValue ||
          x.Status == PracticeTimeStates.TaskCompleted && x.CompletedAt.HasValue &&
          x.EngagementStatus is not ("Completed" or "Closed") && !completedDependents.Contains(x.BindingId)) &&
          x.Revision < long.MaxValue && CanElevatedManage(x.ClientId, x.EngagementId), x.TaskGroupName, x.ApplicabilityCondition,
        x.Held, x.HoldReason, canHold && !x.Held, canHold && x.Held, x.ManualRequiredTask);
    }).ToArray();
    var last = page[^1];
    return CommandResult<WorkflowTaskQueue>.Ok(new WorkflowTaskQueue(view!, rows, hasMore,
      hasMore ? new WorkflowTaskQueueCursor(last.DueDate, last.Id, cursorContextKey) : null, summary));

    // Releases the owned snapshot, then confirms the effective grant population and authority still hold before
    // any row or count leaves this query. A lost or changed scope releases nothing.
    async Task<bool> ScopeUnchangedAsync()
    {
      if (ownedRead is not null)
      {
        await ownedRead.CommitAsync(ct);
        await ownedRead.DisposeAsync();
      }
      var scopeCheckedAt = DateTimeOffset.UtcNow;
      var current = await db.RoleGrants.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
          x.UserId == actor.UserId && x.RevokedAt == null &&
          (x.ExpiresAt == null || x.ExpiresAt > scopeCheckedAt) && ReadRoles.Contains(x.Role))
        .Select(x => new QueueGrant(x.Role, x.ClientId, x.EngagementId)).ToListAsync(ct);
      var captured = grants.OrderBy(x => x.Role, StringComparer.Ordinal)
        .ThenBy(x => x.ClientId).ThenBy(x => x.EngagementId);
      if (!current.OrderBy(x => x.Role, StringComparer.Ordinal).ThenBy(x => x.ClientId)
            .ThenBy(x => x.EngagementId).SequenceEqual(captured))
        return false;
      return (await AuthorizeReadAsync(db, actor, ct)).Succeeded;
    }
  }
}
