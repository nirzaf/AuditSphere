using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Domain.Tests;

internal static class CommercialAcceptanceTestSupport
{
  public static async Task SeedCurrentEngagementLetterAsync(AuditSphereDbContext db, Guid firmId,
    Guid clientId, Guid createdByUserId, params Guid[] proposalIds)
  {
    if (proposalIds.Length == 0 || proposalIds.Distinct().Count() != proposalIds.Length)
      throw new ArgumentException("At least one distinct proposal is required.", nameof(proposalIds));

    var proposals = await db.Proposals.AsNoTracking().Where(x => x.FirmId == firmId &&
      x.PracticeClientId == clientId && proposalIds.Contains(x.Id)).Select(x => new { x.Id, x.OpportunityId }).ToListAsync();
    if (proposals.Count != proposalIds.Length)
      throw new InvalidOperationException("The synthetic letter fixture requires proposals in the selected firm and client scope.");

    var opportunityIds = proposals.Select(p => p.OpportunityId).ToArray();
    var routes = await db.Opportunities.AsNoTracking().Where(x => x.FirmId == firmId &&
      opportunityIds.Contains(x.Id)).Select(x => x.ServiceRoute).Distinct().ToListAsync();
    if (routes.Count != 1)
      throw new InvalidOperationException("The synthetic letter fixture requires proposals for one service route.");

    var serviceRoute = routes[0];
    var safety = await db.ClientSafetyStates.AsNoTracking().SingleAsync(x => x.FirmId == firmId && x.Id == clientId);
    var decision = await db.AcceptanceDecisions.AsNoTracking().Where(x => x.FirmId == firmId &&
        x.PracticeClientId == clientId && x.ServiceRoute == serviceRoute && x.EngagementId == null &&
        x.Decision != "Pending" && x.DecidedAt != null && x.DecidedByUserId != null)
      .OrderByDescending(x => x.Generation).ThenByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id)
      .FirstOrDefaultAsync();

    if (decision is null)
    {
      decision = new AcceptanceDecision
      {
        Id = Guid.CreateVersion7(), FirmId = firmId, PracticeClientId = clientId,
        ServiceRoute = serviceRoute, Decision = "Accepted", Path = AcceptancePaths.NewClient,
        Generation = safety.InputGeneration, Rationale = "Synthetic current Partner clearance for fee invoice draft tests.",
        EvaluationTemplateVersion = "SYNTHETIC-LETTER-TEST-V1", EvaluationSnapshotDigest = new string('a', 64),
        DecidedByUserId = createdByUserId, DecidedAt = DateTimeOffset.UtcNow
      };
      db.AcceptanceDecisions.Add(decision);
    }
    else if (decision.Decision != "Accepted" || decision.Generation != safety.InputGeneration)
    {
      throw new InvalidOperationException("The synthetic letter fixture cannot override a declined or stale Partner decision.");
    }

    var letterBytes = System.Text.Encoding.UTF8.GetBytes("Synthetic current engagement letter; test evidence only.");
    foreach (var proposal in proposals)
    {
      var quotation = await db.QuotationVersions.AsNoTracking().Where(x => x.FirmId == firmId && x.ProposalId == proposal.Id)
        .OrderByDescending(x => x.Revision).ThenByDescending(x => x.Id).FirstAsync();
      if (await db.CommercialDocuments.AnyAsync(x => x.FirmId == firmId && x.ProposalId == proposal.Id &&
          x.QuotationVersionId == quotation.Id && x.AcceptanceDecisionId == decision.Id &&
          x.Kind == CommercialDocumentKinds.EngagementLetter))
        continue;
      db.CommercialDocuments.Add(new CommercialDocument
      {
        Id = Guid.CreateVersion7(), FirmId = firmId, ProposalId = proposal.Id,
        QuotationVersionId = quotation.Id, AcceptanceDecisionId = decision.Id,
        Kind = CommercialDocumentKinds.EngagementLetter, TemplateVersion = "synthetic-letter-v1", ProfileVersion = 1,
        FileName = $"synthetic-current-engagement-letter-{proposal.Id:N}.docx",
        ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        Bytes = letterBytes, Sha256Hex = Hashing.Sha256Hex(letterBytes),
        CreatedByUserId = createdByUserId, CreatedAt = DateTimeOffset.UtcNow
      });
    }
    await db.SaveChangesAsync();
  }

  public static CreateOpportunityRequest DiscoveryRequest(Guid leadId, string serviceRoute, string legalName,
    string periodStart, string periodEnd, string? entityScope = null, decimal? probability = null,
    Guid? ownerUserId = null, Guid? requestId = null, string? nextAction = null) =>
    new(leadId, serviceRoute, entityScope ?? EngagementLetterTemplates.DefaultEntityScope(serviceRoute, legalName),
      periodStart, periodEnd, null, null, probability, ownerUserId, nextAction, requestId,
      legalName, EntityScopeConfirmed: true);

  public static async Task<CommandResult<Guid>> AcceptOpportunityAsync(AuditSphereDbContext db,
    ActorContext evaluator, ActorContext partner, Guid firmId, Guid opportunityId, string rationale = "Reviewed client acceptance evidence.",
    string decision = "Accepted")
  {
    foreach (var (actor, role) in new[] { (evaluator, "Manager"), (partner, "Partner") })
    {
      if (!await db.RoleGrants.AnyAsync(x => x.FirmId == firmId && x.UserId == actor.UserId &&
          x.Role == role && x.RevokedAt == null))
        db.RoleGrants.Add(PbcSeed.Grant(firmId,
          await db.Users.SingleAsync(x => x.FirmId == firmId && x.Id == actor.UserId), role));
    }
    await db.SaveChangesAsync();

    var opportunity = await db.Opportunities.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == firmId && x.Id == opportunityId && x.AcceptanceClientId != null &&
      x.EntityScopeConfirmedByUserId != null && x.EntityScopeConfirmedAt != null);
    if (opportunity?.AcceptanceClientId is not { } clientId)
      return CommandResult<Guid>.Fail("test.acceptance.unavailable", "A confirmed canonical opportunity prospect is required.");

    if (!await db.QuestionnaireTemplates.AnyAsync(x => x.Id == QuestionnaireSeed.CeTemplateId))
      await QuestionnaireSeed.SeedTemplatesAndDefinitionsAsync(db);

    var checklistResult = await AcceptanceChecklistService.GetAsync(db, evaluator, clientId,
      serviceRoute: opportunity.ServiceRoute, opportunityId: opportunity.Id);
    if (!checklistResult.Succeeded)
      return CommandResult<Guid>.Fail(checklistResult.ErrorCode!, checklistResult.Message!);
    var checklist = checklistResult.Value!;
    if (decision == "Accepted" && checklist.CurrentDecision is { Decision: "Accepted", Conditions: null } current &&
        await OpportunityAcceptanceGate.IsCurrentUnconditionalAsync(db, firmId, opportunity.Id))
      return CommandResult<Guid>.Ok(current.Id);
    if (checklist.CurrentDecision is not null)
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "The opportunity already has a recorded decision for this evaluation.");
    if (checklist.Path == AcceptancePaths.Continuance)
    {
      var started = await AcceptanceChecklistService.StartContinuanceAsync(db, evaluator, clientId,
        expectedGeneration: checklist.Generation, opportunityId: opportunity.Id, serviceRoute: opportunity.ServiceRoute);
      if (!started.Succeeded)
        return CommandResult<Guid>.Fail(started.ErrorCode!, started.Message!);
      checklistResult = await AcceptanceChecklistService.GetAsync(db, evaluator, clientId,
        serviceRoute: opportunity.ServiceRoute, opportunityId: opportunity.Id);
      if (!checklistResult.Succeeded)
        return CommandResult<Guid>.Fail(checklistResult.ErrorCode!, checklistResult.Message!);
      checklist = checklistResult.Value!;
    }
    foreach (var item in checklist.Items)
    {
      var answer = item.Question.AdverseAnswer switch
      {
        "NO" => "Yes",
        "YES" => "No",
        _ => "Yes"
      };
      var evidence = item.Question.RequiresEvidence ? $"TEST-EVIDENCE-{item.Question.Code}" : null;
      var saved = await AcceptanceChecklistService.RecordAnswerAsync(db, evaluator, clientId,
        item.Question.Code, answer, evidence, expectedGeneration: checklist.Generation,
        expectedRevision: item.Answer?.Revision ?? 0, serviceRoute: opportunity.ServiceRoute,
        opportunityId: opportunity.Id);
      if (!saved.Succeeded)
        return CommandResult<Guid>.Fail(saved.ErrorCode!, $"{item.Question.Code}: {saved.Message}");
    }

    return await AcceptanceDecisionService.RecordAsync(db, partner,
      new(clientId, null, opportunity.ServiceRoute, decision, rationale,
        decision == "AcceptedWithConditions" ? "Reassessment condition for test" : null,
        checklist.Generation, opportunity.Id));
  }
}
