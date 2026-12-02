using System.Data;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Documents;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record WorkflowPbcPackItemSelection(string StepKey, string? Objective, DateOnly? DueDate);
public sealed record WorkflowPbcPackSelection(IReadOnlyList<WorkflowPbcPackItemSelection> Items, bool QueueForDelivery);
public sealed record WorkflowPbcPackReviewItem(string StepKey, Guid TemplateStepId, string Title,
  WorkflowTemplatePbcDefinition Definition, string PeriodStart, string PeriodEnd, DateOnly DueDate,
  Guid ClientOwnerUserId, Guid FirmOwnerUserId, Guid ReviewerUserId, string? RecipientEmail);
public sealed record WorkflowPbcPackReview(Guid EngagementId, Guid TemplateRevisionId, int TemplateVersion,
  string ReviewDigest, bool QueueForDelivery, IReadOnlyList<WorkflowPbcPackReviewItem> Items);

public static partial class EngagementWorkflowPlanService
{
  public static async Task<CommandResult<WorkflowPbcPackReview>> PreviewPbcPackAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid engagementId, Guid revisionId, IReadOnlyList<WorkflowPlanPbcOwnerSelection>? owners,
    WorkflowPbcPackSelection pack, CancellationToken ct = default)
  {
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<WorkflowPbcPackReview>.Fail(ErrorCodes.GateBlocked, "PBC pack review requires an independent read snapshot.");

    CommandResult<WorkflowPbcPackReview> result;
    Engagement engagement;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var current = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(e => e.FirmId == actor.FirmId && e.Id == engagementId, ct);
      if (current is null) return CommandResult<WorkflowPbcPackReview>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
      engagement = current;
      var auth = await AuthorizeAsync(db, actor, engagement, ConfigureRoles, ct);
      if (!auth.Succeeded) return CommandResult<WorkflowPbcPackReview>.Fail(auth.ErrorCode!, auth.Message!);
      var retained = await db.WorkflowTaskPlanReceipts.AsNoTracking().AnyAsync(r => r.FirmId == actor.FirmId &&
        r.EngagementId == engagement.Id && r.ClientId == engagement.PracticeClientId && r.TemplateRevisionId == revisionId, ct);
      if (!retained) return CommandResult<WorkflowPbcPackReview>.Fail(ErrorCodes.GateBlocked, "Review and create the current task plan before selecting its PBC pack.");
      var preview = await LoadPreviewAsync(db, actor, engagement, revisionId, null, owners, null, ct,
        allowSupersededPinnedRevision: true);
      if (!preview.Succeeded) return CommandResult<WorkflowPbcPackReview>.Fail(preview.ErrorCode!, preview.Message!);
      result = await ReviewPbcPackAsync(db, actor, engagement, preview.Value!, pack, ct);
      if (!result.Succeeded) return result;
      await snapshot.CommitAsync(ct);
    }

    var final = await AuthorizeAsync(db, actor, engagement, ConfigureRoles, ct);
    if (!final.Succeeded) return CommandResult<WorkflowPbcPackReview>.Fail(final.ErrorCode!, final.Message!);
    if (result.Value!.QueueForDelivery)
    {
      var emails = await PackRecipientEmailsAsync(db, engagement, result.Value.Items, ct);
      if (result.Value.Items.Any(item => !string.Equals(item.RecipientEmail, emails.GetValueOrDefault(item.ClientOwnerUserId),
          StringComparison.Ordinal)))
        return CommandResult<WorkflowPbcPackReview>.Fail(ErrorCodes.GenerationStale, "A selected client contact changed. Review the pack again.");
    }
    return result;
  }

  private static async Task<CommandResult<WorkflowPbcPackReview>> ReviewPbcPackAsync(IAuditSphereDbContext db,
    ActorContext actor, Engagement engagement, EngagementWorkflowPlanPreview preview, WorkflowPbcPackSelection pack,
    CancellationToken ct)
  {
    if (!preview.AlreadyInstantiated || !engagement.Status.Equals("Active", StringComparison.OrdinalIgnoreCase))
      return CommandResult<WorkflowPbcPackReview>.Fail(ErrorCodes.GateBlocked, "PBC packs require an active engagement and its retained task plan.");
    if (pack?.Items is not { Count: > 0 and <= 100 } || pack.Items.Any(item => item is null ||
        string.IsNullOrWhiteSpace(item.StepKey) || item.StepKey.Length > 80))
      return InvalidPbcPack("Select one or more typed evidence requests from the retained template.");

    var steps = preview.Steps.ToDictionary(step => step.StepKey, StringComparer.Ordinal);
    var keys = new HashSet<string>(StringComparer.Ordinal);
    var items = new List<WorkflowPbcPackReviewItem>(pack.Items.Count);
    foreach (var selection in pack.Items.OrderBy(item => item.StepKey, StringComparer.Ordinal))
    {
      if (!keys.Add(selection.StepKey)) return InvalidPbcPack("Select each evidence request once.");
      if (!steps.TryGetValue(selection.StepKey, out var step) || step.Pbc is not
          { State: WorkflowPlanPbcStates.ReadyDraft, Definition: { } definition, ClientOwnerUserId: { } clientOwner,
            FirmOwnerUserId: { } firmOwner, ReviewerUserId: { } reviewer } pbc)
        return CommandResult<WorkflowPbcPackReview>.Fail(ErrorCodes.StaleRevision, "A selected request is linked or needs eligible owners. Refresh its current plan.");
      if (reviewer == actor.UserId || reviewer == firmOwner)
        return InvalidPbcPack("Assign a reviewer separate from the preparer and firm owner.");
      var objective = selection.Objective?.Trim() ?? definition.Objective;
      var due = selection.DueDate ?? pbc.DueDate;
      if (objective.Length is 0 or > 2000 || due is null || due.Value == default)
        return InvalidPbcPack("Provide a request description up to 2,000 characters and a due date for each selected item.");
      items.Add(new(step.StepKey, step.TemplateStepId, step.Title, definition with { Objective = objective }, pbc.PeriodStart,
        pbc.PeriodEnd, due.Value, clientOwner, firmOwner, reviewer, null));
    }

    if (pack.QueueForDelivery)
    {
      var emails = await PackRecipientEmailsAsync(db, engagement, items, ct);
      for (var i = 0; i < items.Count; i++)
      {
        var address = emails.GetValueOrDefault(items[i].ClientOwnerUserId);
        if (string.IsNullOrWhiteSpace(address)) return InvalidPbcPack("Every selected client owner needs a current scoped email destination.");
        items[i] = items[i] with { RecipientEmail = address };
      }
    }

    var digest = Digest(new
    {
      Version = 1, actor.FirmId, actor.UserId, actor.SessionEpoch, engagement.Id, preview.TemplateRevisionId,
      preview.PreviewDigest, pack.QueueForDelivery, Items = items
    });
    return CommandResult<WorkflowPbcPackReview>.Ok(new(engagement.Id, preview.TemplateRevisionId, preview.TemplateVersion,
      digest, pack.QueueForDelivery, items));
  }

  private static Task<Dictionary<Guid, string>> PackRecipientEmailsAsync(IAuditSphereDbContext db, Engagement engagement,
    IReadOnlyList<WorkflowPbcPackReviewItem> items, CancellationToken ct)
  {
    var ownerIds = items.Select(item => item.ClientOwnerUserId).Distinct().ToArray();
    return ClientPortalService.ScopedClientUsers(db, engagement.FirmId, engagement.PracticeClientId, engagement.Id, DateTimeOffset.UtcNow)
      .Where(user => ownerIds.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.Email, ct);
  }

  private static CommandResult<WorkflowPbcPackReview> InvalidPbcPack(string message) =>
    CommandResult<WorkflowPbcPackReview>.Fail("workflow.plan-invalid", message);
}
