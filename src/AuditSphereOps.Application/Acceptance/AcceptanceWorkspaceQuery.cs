using System.Globalization;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Acceptance;

public sealed record AcceptanceQuestionView(string Code, string Section, string Prompt, string Category, string AnswerType, string TemplateVersion,
  bool RequiresEvidence, bool EscalatesOnChange, bool Adverse, string? Answer, string? Evidence, string Revision, string? PriorAnswer,
  string? PriorEvidence, string? AnsweredBy, string AnswerState, string? ApplicabilityReason,
  string QuestionRequirement, string AttachmentRequirement, string AnswerRiskTreatment, string EvidenceRevision,
  AcceptanceQuestionEvidenceView? Attachment);
public sealed record AcceptanceQuestionEvidenceView(Guid Id, string Revision, string Action, string? FileName,
  string? ContentSha256, long? ByteCount, string? SkipReason, DateTimeOffset CreatedAt);
public sealed record AcceptanceClearanceView(Guid Id, string Area, string Specialist, string Status, string? Evidence,
  string? Conditions, DateTimeOffset CreatedAt, DateTimeOffset? ClearedAt);
public sealed record AcceptanceWorkspace(Guid ClientId, string Generation, string Path, string? CurrentDecision, string? PriorDecision,
  bool Ready, bool CanEdit, bool CanReview, bool CanDecide, bool CanStartContinuance, IReadOnlyList<AcceptanceQuestionView> Questions,
  IReadOnlyList<AcceptanceClearanceView> Clearances, IReadOnlyList<AcceptanceBlocker> Blockers,
  AcceptanceEvaluationSummary Evaluation, bool CanManageScoring = false, bool CanApproveScoring = false);

public static class AcceptanceWorkspaceQuery
{
  public static async Task<CommandResult<AcceptanceWorkspace>> GetAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid clientId, CancellationToken ct = default, string? serviceRoute = null, Guid? opportunityId = null,
    Guid? engagementId = null)
  {
    var result = await AcceptanceChecklistService.GetAsync(db, actor, clientId, ct, serviceRoute, opportunityId, engagementId);
    if (!result.Succeeded) return CommandResult<AcceptanceWorkspace>.Fail(result.ErrorCode!, "Acceptance unavailable.");
    var c = result.Value!;
    var currentContinuance = c.Path != AcceptancePaths.Continuance ||
      await AcceptanceChecklistService.HasCurrentContinuanceAsync(db, actor.FirmId, clientId, c.Generation,
        serviceRoute, opportunityId, engagementId, ct);
    var canEdit = c.CurrentDecision is null && currentContinuance && (await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: clientId, EngagementId: engagementId,
        RequiredRoles: ["Partner", "Manager", "Senior", "Staff", "EngagementLeader", "Auditor"], InternalOnly: true), ct)).Succeeded;
    var final = await AcceptanceChecklistService.GetAsync(db, actor, clientId, ct, serviceRoute, opportunityId, engagementId);
    if (!final.Succeeded)
      return CommandResult<AcceptanceWorkspace>.Fail(ErrorCodes.ScopeDenied, "Acceptance unavailable.");
    if (final.Value!.Generation != c.Generation)
      return CommandResult<AcceptanceWorkspace>.Fail(ErrorCodes.GenerationStale, "Acceptance changed. Reload the current evaluation.");
    var reviewer = (await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: clientId, EngagementId: engagementId,
        RequiredRoles: ["Partner", "Manager"], InternalOnly: true), ct)).Succeeded;
    var partner = (await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: clientId, EngagementId: engagementId,
        RequiredRoles: ["Partner"], InternalOnly: true), ct)).Succeeded;
    var canManageScoring = (await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: ["Manager", "Partner"], InternalOnly: true, RequireFirmWide: true), ct)).Succeeded;
    var canApproveScoring = (await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: ["Partner"], InternalOnly: true, RequireFirmWide: true), ct)).Succeeded;
    var canStartContinuance = reviewer &&
      !await AcceptanceChecklistService.HasOpenContinuanceAsync(db, actor.FirmId, clientId, c.Generation, ct) &&
      (c.CurrentDecision is { Decision: "Accepted" or "AcceptedWithConditions" } current &&
        (serviceRoute is null || current.ServiceRoute == serviceRoute) &&
        (!opportunityId.HasValue || current.OpportunityId != opportunityId) &&
        (!engagementId.HasValue || current.EngagementId != engagementId) ||
       c.CurrentDecision is null && c.PriorDecision is { Decision: "Accepted" or "AcceptedWithConditions" } prior &&
        (serviceRoute is null || prior.ServiceRoute == serviceRoute));
    return CommandResult<AcceptanceWorkspace>.Ok(new(clientId, c.Generation.ToString(CultureInfo.InvariantCulture), c.Path,
      c.CurrentDecision?.Decision, c.PriorDecision?.Decision, c.Ready, canEdit,
      reviewer && c.CurrentDecision is null && currentContinuance,
      partner && c.CurrentDecision is null && currentContinuance, canStartContinuance,
      c.Items.Select(i => new AcceptanceQuestionView(i.Question.Code, i.Question.Section, i.Question.Prompt,
        i.Question.Category, i.Question.AnswerType, i.Question.TemplateVersion, i.Question.RequiresEvidence, i.Question.EscalatesOnChange, i.Adverse, i.Answer?.Answer,
        i.Answer?.EvidenceReference, (i.Answer?.Revision ?? 0).ToString(CultureInfo.InvariantCulture),
        i.PriorAnswer?.Answer, i.PriorAnswer?.EvidenceReference, i.AnsweredBy,
        i.Answer?.State ?? EvaluationAnswerStates.Unanswered, i.Answer?.ApplicabilityReason,
        i.Question.QuestionRequirement, i.Question.AttachmentRequirement, i.Question.AnswerRiskTreatment,
        (i.Evidence?.Revision ?? 0).ToString(CultureInfo.InvariantCulture), i.Evidence is null ? null :
          new AcceptanceQuestionEvidenceView(i.Evidence.Id, i.Evidence.Revision.ToString(CultureInfo.InvariantCulture),
            i.Evidence.Action, i.Evidence.FileName, i.Evidence.ContentSha256, i.Evidence.ByteCount,
            i.Evidence.SkipReason, i.Evidence.CreatedAt))).ToArray(),
      c.Clearances.Select(x => new AcceptanceClearanceView(x.Id, x.Area, x.SpecialistName, x.Status,
        x.EvidenceReference, x.Conditions, x.CreatedAt, x.ClearedAt)).ToArray(), c.Blockers, c.Evaluation,
      canManageScoring, canApproveScoring));
  }

  public static async Task<CommandResult> RecordReviewAsync(IAuditSphereDbContext db, ActorContext actor, Guid clientId,
    Guid reviewId, string status, string? evidence, string? conditions, long generation, string expectedStatus, CancellationToken ct = default)
  {
    if (!await db.SpecialistClearances.AsNoTracking().AnyAsync(c => c.FirmId == actor.FirmId && c.PracticeClientId == clientId && c.Id == reviewId, ct))
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Review unavailable.");
    return await AcceptanceChecklistService.RecordClearanceAsync(db, actor, reviewId, status, evidence, conditions, ct, generation, expectedStatus);
  }
}
