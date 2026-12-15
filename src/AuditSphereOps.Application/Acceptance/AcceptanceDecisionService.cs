using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Microsoft365;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Acceptance;

public sealed record RecordAcceptanceDecisionRequest(
  Guid PracticeClientId,
  Guid? EngagementId,
  string ServiceRoute,
  string Decision,
  string Rationale,
  string? Conditions,
  long ExpectedGeneration,
  Guid? OpportunityId = null);

/// <summary>Persists professional acceptance evidence and the client workspace intent together.</summary>
public static class AcceptanceDecisionService
{
  private static readonly string[] PartnerRoles = ["Partner"];

  public static async Task<CommandResult<Guid>> RecordAsync(
    IAuditSphereDbContext db, ActorContext actor, RecordAcceptanceDecisionRequest request,
    CancellationToken ct = default)
  {
    var decision = NormalizeDecision(request.Decision);
    if (request.PracticeClientId == Guid.Empty || string.IsNullOrWhiteSpace(request.ServiceRoute) ||
        string.IsNullOrWhiteSpace(request.Rationale) || request.ExpectedGeneration < 1 || decision is null)
      return CommandResult<Guid>.Fail("acceptance.invalid", "Client, service, decision, rationale and current generation are required.");
    if (decision == "AcceptedWithConditions" && string.IsNullOrWhiteSpace(request.Conditions))
      return CommandResult<Guid>.Fail("acceptance.invalid", "Conditional acceptance requires conditions.");
    if (decision == "Accepted" && !string.IsNullOrWhiteSpace(request.Conditions))
      return CommandResult<Guid>.Fail("acceptance.invalid", "Unconditional acceptance cannot carry blocking conditions.");

    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, request.PracticeClientId, request.EngagementId,
        RequiredRoles: PartnerRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);

    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (!await AcceptanceCommandAuthority.LockFirmAsync(db, actor, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var client = await db.PracticeClients.SingleOrDefaultAsync(x =>
      x.Id == request.PracticeClientId && x.FirmId == actor.FirmId, ct);
    if (client is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var clientGuard = await db.ClientSafetyStates.FromSql(
      $"SELECT * FROM client_safety_states WHERE id = {client.Id} AND firm_id = {actor.FirmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);
    if (clientGuard is null) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Client safety state is unavailable.");
    auth = await AcceptanceCommandAuthority.CheckAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, request.PracticeClientId, request.EngagementId, RequiredRoles: PartnerRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (clientGuard.InputGeneration != request.ExpectedGeneration)
      return CommandResult<Guid>.Fail(ErrorCodes.StaleRevision, "The client evaluation changed; reload before recording the decision.");

    if (request.EngagementId.HasValue)
    {
      var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x =>
        x.Id == request.EngagementId.Value && x.FirmId == actor.FirmId && x.PracticeClientId == client.Id, ct);
      if (engagement is null || engagement.ServiceRoute != request.ServiceRoute.Trim())
        return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    }

    Opportunity? opportunity = null;
    if (request.OpportunityId is { } opportunityId)
    {
      if (request.EngagementId.HasValue || opportunityId == Guid.Empty)
        return CommandResult<Guid>.Fail("acceptance.invalid", "An opportunity assessment cannot also name an engagement.");
      opportunity = await db.Opportunities.AsNoTracking().SingleOrDefaultAsync(x =>
        x.FirmId == actor.FirmId && x.Id == opportunityId && x.AcceptanceClientId == client.Id &&
        x.ServiceRoute == request.ServiceRoute.Trim() && x.EntityScopeConfirmedByUserId != null &&
        x.EntityScopeConfirmedAt != null, ct);
      if (opportunity is null)
        return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Assessment unavailable.");
    }

    var serviceRoute = request.ServiceRoute.Trim();
    var existing = await db.AcceptanceDecisions.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.PracticeClientId == client.Id &&
                  x.EngagementId == request.EngagementId && x.ServiceRoute == serviceRoute &&
                  x.OpportunityId == request.OpportunityId &&
                  x.Generation == request.ExpectedGeneration && x.Decision != "Pending")
      .OrderByDescending(x => x.DecidedAt).FirstOrDefaultAsync(ct);
    if (existing is not null)
    {
      return existing.Decision == decision && string.Equals(existing.Rationale, request.Rationale.Trim(), StringComparison.Ordinal) &&
             string.Equals(existing.Conditions, TrimOrNull(request.Conditions), StringComparison.Ordinal)
        ? CommandResult<Guid>.Ok(existing.Id)
        : CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "A decision already exists for this client generation and service scope.");
    }

    // The path (new client vs continuance), the questions, evidence rules and adverse-answer clearances all come from
    // stored records at the locked generation; the request carries no path and cannot choose an easier checklist.
    var checklist = await AcceptanceChecklistService.LoadAsync(db, actor.FirmId, client.Id, request.EngagementId,
      clientGuard.InputGeneration, ct, serviceRoute, request.OpportunityId);
    if (checklist.Path == AcceptancePaths.Continuance &&
        !await AcceptanceChecklistService.HasCurrentContinuanceAsync(db, actor.FirmId, client.Id,
          clientGuard.InputGeneration, serviceRoute, request.OpportunityId, request.EngagementId, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        "Start the current continuance review before recording its professional decision.");
    if (checklist.CurrentDecision is not null)
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState,
        "A decision already exists for this client evaluation generation; start a new review before deciding another opportunity.");
    if (decision is "Accepted" or "AcceptedWithConditions" && checklist.Evaluation.Status == "RED")
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        "Red evaluation status stops progression. Record a non-acceptance decision or complete a new reviewed evaluation.");
    if (decision is "Accepted" or "AcceptedWithConditions" && !checklist.Ready &&
        !AcceptanceRules.HasOnlyPendingQuestionPolicyBlockers(checklist.Blockers))
    {
      var shown = string.Join(" ", checklist.Blockers.Take(3).Select(x => x.Message));
      var more = checklist.Blockers.Count > 3 ? $" (+{checklist.Blockers.Count - 3} more)" : string.Empty;
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        $"Acceptance is blocked by {checklist.Blockers.Count} outstanding item(s) on the {(checklist.Path == AcceptancePaths.Continuance ? "continuance" : "new-client")} checklist. {shown}{more}");
    }

    var templateVersion = checklist.Items.Count == 0 ? "NONE" : string.Join("|", checklist.Items
      .Select(x => $"{x.Question.Bank}:{x.Question.TemplateVersion}").Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)
      .Append(checklist.Path));
    var snapshot = JsonSerializer.Serialize(new
    {
      checklist.Path,
      checklist.Evaluation,
      Answers = checklist.Items.Where(x => x.Answer is not null)
        .OrderBy(x => x.Question.Bank, StringComparer.Ordinal).ThenBy(x => x.Question.Code, StringComparer.Ordinal)
        .Select(x => new { x.Question.Bank, x.Question.Code, x.Answer!.Revision, x.Answer.State, x.Answer.Answer,
          x.Answer.EvidenceReference, x.Answer.ApplicabilityReason }),
      Attachments = checklist.Items.Where(x => x.Evidence is not null)
        .OrderBy(x => x.Question.Bank, StringComparer.Ordinal).ThenBy(x => x.Question.Code, StringComparer.Ordinal)
        .Select(x => new { x.Question.Bank, x.Question.Code, x.Evidence!.Id, x.Evidence.Revision,
          x.Evidence.Action, x.Evidence.FileName, x.Evidence.ContentSha256, x.Evidence.ByteCount, x.Evidence.SkipReason })
    });
    var acceptance = new AcceptanceDecision
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, PracticeClientId = client.Id,
      EngagementId = request.EngagementId, Decision = decision, ServiceRoute = serviceRoute,
      OpportunityId = opportunity?.Id,
      OpportunityBasisSha256 = opportunity is null ? null : OpportunityAcceptanceGate.BasisSha256(opportunity, client),
      Generation = clientGuard.InputGeneration, Rationale = request.Rationale.Trim(),
      Conditions = TrimOrNull(request.Conditions), Path = checklist.Path, PriorDecisionId = checklist.PriorDecision?.Id,
      EvaluationTemplateVersion = templateVersion,
      EvaluationSnapshotDigest = Digest(snapshot), ScoringRuleSetRevisionId = checklist.Evaluation.RuleSetRevisionId,
      DecidedByUserId = actor.UserId, DecidedAt = DateTimeOffset.UtcNow
    };
    db.AcceptanceDecisions.Add(acceptance);

    if (decision == "Accepted")
    {
      // Acceptance records professional eligibility; it must not demote an already converted or active client.
      if (client.Status == CrmStates.ClientProspect) client.Status = CrmStates.ClientAccepted;
      var workspace = await db.ClientWorkspaces.SingleOrDefaultAsync(x =>
        x.FirmId == actor.FirmId && x.PracticeClientId == client.Id && x.Purpose == "PRIMARY", ct);
      if (workspace is null)
      {
        db.ClientWorkspaces.Add(new ClientWorkspace
        {
          Id = Guid.CreateVersion7(), FirmId = actor.FirmId, PracticeClientId = client.Id,
          AcceptanceDecisionId = acceptance.Id, Purpose = "PRIMARY",
          LogicalKey = $"client-workspace/{actor.FirmId:D}/{client.Id:D}",
          State = ClientWorkspaceStates.WaitingForIntegration, CreatedAt = DateTimeOffset.UtcNow
        });
      }
    }

    await db.SaveChangesAsync(ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, request.PracticeClientId, request.EngagementId, RequiredRoles: PartnerRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(acceptance.Id);
  }

  private static string? NormalizeDecision(string value) => value.Trim().ToUpperInvariant() switch
  {
    "ACCEPTED" => "Accepted",
    "ACCEPTED_WITH_CONDITIONS" or "ACCEPTEDWITHCONDITIONS" => "AcceptedWithConditions",
    "DECLINED" => "Declined",
    "DEFERRED" => "Deferred",
    _ => null
  };

  private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
  private static string? TrimOrNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
