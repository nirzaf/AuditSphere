using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Completion;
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
      x.PracticeClientId == clientId && proposalIds.Contains(x.Id))
      .Select(x => new { x.Id, x.OpportunityId, x.ResponseAt }).ToListAsync();
    if (proposals.Count != proposalIds.Length)
      throw new InvalidOperationException("The synthetic letter fixture requires proposals in the selected firm and client scope.");

    var opportunityIds = proposals.Select(p => p.OpportunityId).ToArray();
    var routes = await db.Opportunities.AsNoTracking().Where(x => x.FirmId == firmId &&
      opportunityIds.Contains(x.Id)).Select(x => x.ServiceRoute).Distinct().ToListAsync();
    if (routes.Count != 1)
      throw new InvalidOperationException("The synthetic letter fixture requires proposals for one service route.");

    var serviceRoute = routes[0];
    var safety = await db.ClientSafetyStates.AsNoTracking().SingleAsync(x => x.FirmId == firmId && x.Id == clientId);
    var letterEvidence = await EnsureSignedLetterSpecimensAsync(db, firmId, createdByUserId);
    // Shared synthetic letter terms use a client-level clearance, never another proposal's opportunity decision.
    var decision = await db.AcceptanceDecisions.AsNoTracking().Where(x => x.FirmId == firmId &&
        x.PracticeClientId == clientId && x.ServiceRoute == serviceRoute && x.EngagementId == null &&
        x.OpportunityId == null && x.Decision != "Pending" && x.DecidedAt != null && x.DecidedByUserId != null)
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
        DecidedByUserId = letterEvidence.PartnerUserId, DecidedAt = DateTimeOffset.UtcNow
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
        SignatureSpecimenId = letterEvidence.SignatureSpecimenId,
        FirmSealSpecimenId = letterEvidence.FirmSealSpecimenId,
        CommercialAcceptedAt = proposal.ResponseAt ?? throw new InvalidOperationException(
          "The synthetic current-letter fixture requires a recorded commercial acceptance time."),
        Kind = CommercialDocumentKinds.EngagementLetter, TemplateVersion = "synthetic-letter-v1", ProfileVersion = 1,
        FileName = $"synthetic-current-engagement-letter-{proposal.Id:N}.docx",
        ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        Bytes = letterBytes, Sha256Hex = Hashing.Sha256Hex(letterBytes),
        CreatedByUserId = letterEvidence.PartnerUserId, CreatedAt = DateTimeOffset.UtcNow
      });
    }
    await db.SaveChangesAsync();
    await RecordCurrentEngagementLetterTermsAsync(db, firmId, clientId, letterEvidence.PartnerUserId, proposalIds);
  }

  internal static async Task<(Guid PartnerUserId, Guid SignatureSpecimenId, Guid FirmSealSpecimenId)>
    EnsureSignedLetterSpecimensAsync(AuditSphereDbContext db, Guid firmId, Guid preferredPartnerUserId)
  {
    var preferredIsPartner = await db.RoleGrants.AsNoTracking().AnyAsync(x => x.FirmId == firmId &&
      x.UserId == preferredPartnerUserId && x.Role == "Partner" && x.ClientId == null &&
      x.EngagementId == null && x.RevokedAt == null);
    var partnerUserId = preferredIsPartner ? preferredPartnerUserId : await db.RoleGrants.AsNoTracking()
      .Where(x => x.FirmId == firmId && x.Role == "Partner" && x.ClientId == null &&
        x.EngagementId == null && x.RevokedAt == null)
      .OrderBy(x => x.GrantedAt).ThenBy(x => x.Id).Select(x => x.UserId).FirstOrDefaultAsync();

    if (partnerUserId == Guid.Empty)
    {
      var signer = PbcSeed.User(firmId, "Staff");
      db.Users.Add(signer);
      db.RoleGrants.Add(PbcSeed.Grant(firmId, signer, "Partner"));
      await db.SaveChangesAsync();
      partnerUserId = signer.Id;
    }

    var partnerUser = await db.Users.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == firmId && x.Id == partnerUserId);
    if (partnerUser is null)
      throw new InvalidOperationException("The synthetic signed-letter fixture requires its Partner identity.");
    var partner = PbcSeed.Actor(partnerUser, "Partner");

    var signatureId = await db.SignatureSpecimens.AsNoTracking().Where(x => x.FirmId == firmId &&
        x.UserId == partnerUserId && x.RevokedAt == null)
      .OrderByDescending(x => x.RegisteredAt).ThenByDescending(x => x.Id)
      .Select(x => (Guid?)x.Id).FirstOrDefaultAsync();
    if (signatureId is null)
    {
      var signature = await AuditDeliverableService.RegisterSignatureAsync(db, partner,
        CompletionTestFixtures.Png(120, 40));
      if (!signature.Succeeded)
        throw new InvalidOperationException($"Synthetic Partner signature registration failed: {signature.ErrorCode} {signature.Message}");
      signatureId = signature.Value;
    }

    var sealId = await db.FirmSealSpecimens.AsNoTracking().Where(x => x.FirmId == firmId)
      .OrderByDescending(x => x.Version).ThenByDescending(x => x.Id)
      .Select(x => (Guid?)x.Id).FirstOrDefaultAsync();
    if (sealId is null)
    {
      var seal = await AuditDeliverableService.RegisterFirmSealAsync(db, partner,
        CompletionTestFixtures.Png(100, 100));
      if (!seal.Succeeded)
        throw new InvalidOperationException($"Synthetic firm seal registration failed: {seal.ErrorCode} {seal.Message}");
      sealId = seal.Value;
    }

    return (partnerUserId, signatureId.Value, sealId.Value);
  }

  public static async Task RecordCurrentEngagementLetterTermsAsync(AuditSphereDbContext db, Guid firmId,
    Guid clientId, Guid partnerUserId, params Guid[] proposalIds)
  {
    if (proposalIds.Length == 0 || proposalIds.Distinct().Count() != proposalIds.Length)
      throw new ArgumentException("At least one distinct proposal is required.", nameof(proposalIds));

    var partnerUser = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == firmId && x.Id == partnerUserId);
    if (partnerUser is null)
      throw new InvalidOperationException("The synthetic terms fixture requires a Partner user in the selected firm.");
    var partner = PbcSeed.Actor(partnerUser, "Partner");
    var asOf = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
    var route = await PracticeCrmService.ResolveCorrespondenceRecipientAsync(db, partner, clientId,
      CorrespondencePurposes.Commercial, asOf);
    var hasCurrentSignatory = false;
    if (route.Status == RecipientResolutionStatus.Resolved && route.RoutingId is not null &&
        route.ClientContactId is { } routedContactId)
    {
      hasCurrentSignatory = await db.ClientContacts.AsNoTracking().AnyAsync(x => x.FirmId == firmId &&
        x.PracticeClientId == clientId && x.Id == routedContactId && x.IsActive &&
        !string.IsNullOrWhiteSpace(x.SignatoryAuthority));
    }

    if (!hasCurrentSignatory)
    {
      var syntheticEmail = $"synthetic-letter-signatory-{clientId:N}@example.test";
      var contact = await db.ClientContacts.SingleOrDefaultAsync(x => x.FirmId == firmId &&
        x.PracticeClientId == clientId && x.Email == syntheticEmail);
      if (contact is null)
      {
        contact = new ClientContact
        {
          Id = Guid.CreateVersion7(), FirmId = firmId, PracticeClientId = clientId,
          FullName = "Synthetic engagement signatory", Email = syntheticEmail, Role = "Director",
          SignatoryAuthority = "DIRECTOR", IsActive = true
        };
        db.ClientContacts.Add(contact);
        await db.SaveChangesAsync();
      }
      else if (!contact.IsActive || string.IsNullOrWhiteSpace(contact.SignatoryAuthority))
      {
        throw new InvalidOperationException("The synthetic signatory contact is inactive or lacks authority evidence.");
      }

      var assigned = await PracticeCrmService.AssignContactRoutingAsync(db, partner,
        new(clientId, contact.Id, CorrespondencePurposes.Commercial));
      if (!assigned.Succeeded)
        throw new InvalidOperationException($"Synthetic commercial signatory routing failed: {assigned.ErrorCode} {assigned.Message}");
    }

    foreach (var proposalId in proposalIds)
    {
      if (!await db.Proposals.AsNoTracking().AnyAsync(x => x.FirmId == firmId &&
          x.PracticeClientId == clientId && x.Id == proposalId))
        throw new InvalidOperationException("The synthetic terms fixture requires a proposal in the selected firm and client scope.");
      var letter = await db.CommercialDocuments.AsNoTracking().Where(x => x.FirmId == firmId &&
          x.ProposalId == proposalId &&
          x.Kind == CommercialDocumentKinds.EngagementLetter)
        .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync();
      if (letter?.AcceptanceDecisionId is not { } decisionId)
        throw new InvalidOperationException("The synthetic terms fixture requires a current engagement letter with its Partner clearance.");

      if (await EngagementLetterTermsService.HasCurrentAcceptanceAsync(db, firmId, proposalId, decisionId))
        continue;

      var authorized = await EngagementLetterTermsService.RecordAuthorizationAsync(db, partner, proposalId,
        new(letter.Id, letter.Sha256Hex, Reviewed: true));
      if (!authorized.Succeeded)
        throw new InvalidOperationException($"Synthetic Partner letter authorization failed: {authorized.ErrorCode} {authorized.Message}");

      var dispatchEvidence = $"SYNTHETIC-TERMS-DISPATCH-{letter.Id:D}";
      var dispatch = await EngagementLetterTermsService.RecordDispatchAsync(db, partner, proposalId,
        letter.Id, letter.Sha256Hex, ProposalResponseChannels.Email, dispatchEvidence, reviewed: true);
      if (!dispatch.Succeeded)
        throw new InvalidOperationException($"Synthetic letter dispatch failed: {dispatch.ErrorCode} {dispatch.Message}");

      var accepted = await EngagementLetterTermsService.RecordAcceptanceAsync(db, partner, proposalId,
        letter.Id, new(dispatch.Value!, letter.Sha256Hex, ProposalResponseChannels.Email,
          $"SYNTHETIC-TERMS-ACCEPTANCE-{letter.Id:D}", DateTimeOffset.UtcNow, Reviewed: true));
      if (!accepted.Succeeded)
        throw new InvalidOperationException($"Synthetic client terms acceptance failed: {accepted.ErrorCode} {accepted.Message}");
    }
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

    await AttachRequiredQuestionEvidenceAsync(db, evaluator, clientId, checklist.Generation,
      opportunity.ServiceRoute, opportunity.Id);

    return await AcceptanceDecisionService.RecordAsync(db, partner,
      new(clientId, null, opportunity.ServiceRoute, decision, rationale,
        decision == "AcceptedWithConditions" ? "Reassessment condition for test" : null,
        checklist.Generation, opportunity.Id));
  }

  public static async Task AttachRequiredQuestionEvidenceAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid clientId, long generation, string? serviceRoute = null, Guid? opportunityId = null,
    Guid? engagementId = null, CancellationToken ct = default, IReadOnlyCollection<string>? excludedQuestionCodes = null)
  {
    var workspace = await AcceptanceChecklistService.GetAsync(db, actor, clientId, ct,
      serviceRoute, opportunityId, engagementId);
    if (!workspace.Succeeded)
      throw new InvalidOperationException($"Synthetic acceptance evidence workspace failed: {workspace.ErrorCode} {workspace.Message}");
    if (workspace.Value!.Generation != generation)
      throw new InvalidOperationException("Synthetic acceptance evidence fixture observed a changed evaluation generation.");
    var pdf = CompletionTestFixtures.SignedPdf();
    foreach (var item in workspace.Value.Items.Where(x => x.Question.AttachmentRequirement == AcceptanceAttachmentRequirements.Required &&
        !(excludedQuestionCodes?.Contains(x.Question.Code, StringComparer.Ordinal) ?? false) &&
        x.Evidence?.Action != AcceptanceQuestionEvidenceActions.Attached))
    {
      var attached = await AcceptanceQuestionEvidenceService.UploadAsync(db, actor, clientId,
        item.Question.Code, generation, item.Evidence?.Revision ?? 0, Guid.NewGuid(),
        $"{item.Question.Code}.pdf", pdf, ct, serviceRoute, opportunityId, engagementId);
      if (!attached.Succeeded)
        throw new InvalidOperationException($"Synthetic acceptance attachment failed: {item.Question.Code}: {attached.ErrorCode} {attached.Message}");
    }
  }
}
