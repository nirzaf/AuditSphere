using System.Globalization;
using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record EngagementLetterAuthorizationRequest(Guid DocumentId, string LetterSha256, bool Reviewed);

public sealed record EngagementLetterTermsAcceptanceRequest(Guid DispatchRecordId, string LetterSha256, string Channel,
  string EvidenceReference, DateTimeOffset AcceptedAt, bool Reviewed);

public sealed record EngagementLetterSignedPdfCandidate(Guid Id, string FileName, string Sha256,
  DateTimeOffset UploadedAt, Guid UploadedByUserId, Guid? VerifiedByUserId, DateTimeOffset? VerifiedAt,
  string? VerificationReason);

public sealed record EngagementLetterTermsWorkspace(string Status, Guid? DocumentId, string? DocumentSha256,
  Guid? AuthorizationEvidenceId, DateTimeOffset? AuthorizedAt, Guid? DispatchRecordId, string? RecipientName,
  string? RecipientEmail, string? RecipientAuthorityBasis, DateTimeOffset? DispatchedAt,
  Guid? AcceptanceEvidenceId, DateTimeOffset? AcceptedAt, string? Channel, string? EvidenceReference,
  string? Blocker, bool CanRecordAuthorization, bool CanRecordDispatch, bool CanRecordAcceptance,
  string? DispatchChannel = null, string? DispatchEvidenceReference = null,
  IReadOnlyList<EngagementLetterSignedPdfCandidate>? SignedPdfEvidence = null,
  bool CanUploadSignedPdf = false, bool CanVerifySignedPdf = false);

/// <summary>
/// Records the firm's Partner authorization, manual dispatch and the client's response to one immutable letter.
/// It never sends correspondence, signs for the client, invokes a signature provider or decides legal sufficiency.
/// </summary>
public static partial class EngagementLetterTermsService
{
  private const string DocumentType = "ENGAGEMENT_LETTER";
  private const string StateNotGenerated = "NOT_GENERATED";
  private const string StateStale = "STALE";
  private const string StateGenerated = "GENERATED";
  private const string StateAuthorized = "PARTNER_AUTHORIZED";
  private const string StateDispatched = "DISPATCHED";
  private const string StateAccepted = "ACCEPTED";
  private const string StateSignedPdfPending = "SIGNED_PDF_PENDING";

  private sealed record CurrentLetter(Proposal Proposal, Opportunity Opportunity, PracticeClient Client,
    QuotationVersion Quotation, AcceptanceDecision RiskDecision, CommercialDocument Document);

  private static EngagementLetterTermsWorkspace UnavailableWorkspace() =>
    new(StateStale, null, null, null, null, null, null, null, null, null, null, null, null, null,
      "Terms workflow is unavailable for this proposal.", false, false, false);

  private static Task<CommandResult> AuthorizePartnerAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid? clientId, CancellationToken ct) => AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: clientId, RequiredRoles: ["Partner"],
        InternalOnly: true, RequireFirmWide: true), ct);

  private static Task<FirmSafetyState?> LockFirmAsync(IAuditSphereDbContext db, Guid firmId, CancellationToken ct) =>
    db.FirmSafetyStates.FromSql($"SELECT * FROM firm_safety_states WHERE id = {firmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);

  private static async Task<CommandResult<CurrentLetter>> ResolveCurrentLetterAsync(IAuditSphereDbContext db,
    Guid firmId, Guid proposalId, Guid documentId, string? expectedSha256, CancellationToken ct)
  {
    var proposal = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == firmId && x.Id == proposalId, ct);
    if (proposal is null)
      return CommandResult<CurrentLetter>.Fail(ErrorCodes.ScopeDenied, "Document unavailable.");
    var opportunity = await db.Opportunities.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == firmId && x.Id == proposal.OpportunityId, ct);
    if (opportunity is null || proposal.PracticeClientId is not { } clientId ||
        proposal.Status != CrmStates.ProposalAccepted)
      return CommandResult<CurrentLetter>.Fail(ErrorCodes.GateBlocked,
        "A converted client and the current accepted commercial offer are required.");
    var client = await db.PracticeClients.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == firmId && x.Id == clientId, ct);
    var safety = await db.ClientSafetyStates.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == firmId && x.Id == clientId, ct);
    var decision = await EngagementRiskEvidence.ForPeriodAsync(db, firmId, clientId,
      opportunity.ServiceRoute, proposal.PeriodStart, proposal.PeriodEnd, ct);
    if (client is null || safety is null || decision is not
        { Decision: "Accepted", DecidedByUserId: not null, DecidedAt: not null } ||
        decision.Generation != safety.InputGeneration)
      return CommandResult<CurrentLetter>.Fail(ErrorCodes.GenerationStale,
        "The current unconditional Partner clearance is missing or stale.");
    var quotation = await db.QuotationVersions.AsNoTracking()
      .Where(x => x.FirmId == firmId && x.ProposalId == proposalId)
      .OrderByDescending(x => x.Revision).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    if (quotation is null || quotation.Status != QuotationStates.Approved || quotation.Fee != proposal.Fee ||
        !await DualKeyEvidence.CommercialAcceptanceStandsAsync(db, firmId, proposal, ct))
      return CommandResult<CurrentLetter>.Fail(ErrorCodes.GenerationStale,
        "The accepted offer or approved quotation is no longer current.");
    var document = await db.CommercialDocuments.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == firmId && x.Id == documentId && x.ProposalId == proposalId &&
        x.Kind == CommercialDocumentKinds.EngagementLetter, ct);
    if (document is null || document.QuotationVersionId != quotation.Id ||
        document.AcceptanceDecisionId != decision.Id || document.Bytes.Length == 0 ||
        !string.Equals(document.Sha256Hex, Hashing.Sha256Hex(document.Bytes), StringComparison.Ordinal) ||
        (expectedSha256 is not null &&
          !string.Equals(document.Sha256Hex, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase)))
      return CommandResult<CurrentLetter>.Fail(ErrorCodes.GenerationStale,
        "Refresh the current engagement letter; its quotation, Partner clearance or immutable digest changed.");
    return CommandResult<CurrentLetter>.Ok(new(proposal, opportunity, client, quotation, decision, document));
  }

  private static IQueryable<CorrespondenceDispatchRecord> DispatchesFor(
    IAuditSphereDbContext db, Guid firmId, CurrentLetter letter) =>
    db.CorrespondenceDispatchRecords.AsNoTracking().Where(x =>
      x.FirmId == firmId && x.PracticeClientId == letter.Client.Id &&
      x.Purpose == CorrespondencePurposes.Commercial && x.DocumentType == DocumentType &&
      x.DocumentReference == letter.Document.Id.ToString("D") &&
      x.DocumentRevision == letter.Quotation.Revision && x.DocumentSha256 == letter.Document.Sha256Hex);

  private static async Task<EngagementLetterAuthorizationEvidence?> CurrentAuthorizationAsync(
    IAuditSphereDbContext db, Guid firmId, CurrentLetter letter, CancellationToken ct)
  {
    var evidence = await db.EngagementLetterAuthorizationEvidence.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == firmId && x.CommercialDocumentId == letter.Document.Id, ct);
    if (evidence is null || evidence.LetterSha256 != letter.Document.Sha256Hex ||
        evidence.AuthorizedAt < letter.Document.CreatedAt || evidence.AuthorizedAt > DateTimeOffset.UtcNow ||
        !string.Equals(evidence.RequestHash, AuthorizationRequestHash(evidence.AuthorizedByUserId,
          letter.Document.Id, evidence.LetterSha256), StringComparison.Ordinal))
      return null;
    return evidence;
  }

  private static async Task<EngagementLetterAcceptanceEvidence?> AcceptanceEvidenceAsync(
    IAuditSphereDbContext db, Guid firmId, CurrentLetter letter, CorrespondenceDispatchRecord? dispatch,
    CancellationToken ct)
  {
    if (dispatch is null || dispatch.WasOverridden || dispatch.RecipientRoutingId is null ||
        string.IsNullOrWhiteSpace(dispatch.RecipientAuthorityBasis) ||
        dispatch.DispatchChannel is null || !ProposalResponseChannels.All.Contains(dispatch.DispatchChannel) ||
        string.IsNullOrWhiteSpace(dispatch.DispatchEvidenceReference) || dispatch.DispatchEvidenceReference.Length > 1000 ||
        await CurrentAuthorizationAsync(db, firmId, letter, ct) is null)
      return null;
    var evidence = await db.EngagementLetterAcceptanceEvidence.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == firmId && x.CommercialDocumentId == letter.Document.Id, ct);
    if (evidence is null || evidence.CorrespondenceDispatchRecordId != dispatch.Id ||
        evidence.PracticeClientId != letter.Client.Id || evidence.RespondentContactId != dispatch.RecipientContactId ||
        evidence.LetterSha256 != letter.Document.Sha256Hex ||
        evidence.RespondentName != dispatch.RecipientName ||
        !string.Equals(evidence.RespondentEmail, dispatch.RecipientEmail, StringComparison.OrdinalIgnoreCase) ||
        evidence.RespondentAuthorityBasis != dispatch.RecipientAuthorityBasis ||
        evidence.AcceptedAt < dispatch.DispatchedAt || evidence.AcceptedAt > DateTimeOffset.UtcNow ||
        evidence.RecordedAt < evidence.AcceptedAt || !ProposalResponseChannels.All.Contains(evidence.Channel) ||
        string.IsNullOrWhiteSpace(evidence.EvidenceReference) ||
        !string.Equals(evidence.RequestHash, AcceptanceRequestHash(evidence.RecordedByUserId, dispatch.Id,
          evidence.LetterSha256, evidence.Channel, evidence.EvidenceReference, evidence.AcceptedAt), StringComparison.Ordinal))
      return null;
    return evidence;
  }

  private static string AuthorizationRequestHash(Guid actorId, Guid documentId, string sha256) =>
    Hashing.Sha256Hex(JsonSerializer.Serialize(new { actorId, documentId, sha256 }));

  private static string AcceptanceRequestHash(Guid actorId, Guid dispatchId, string sha256, string channel,
    string evidenceReference, DateTimeOffset acceptedAt) => Hashing.Sha256Hex(JsonSerializer.Serialize(new
    {
      actorId, dispatchId, sha256, channel, evidenceReference,
      acceptedAt = acceptedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
    }));

  private static DateTimeOffset NormalizePostgresTimestamp(DateTimeOffset value)
  {
    var utcTicks = value.ToUniversalTime().UtcTicks;
    return new DateTimeOffset(utcTicks - utcTicks % 10, TimeSpan.Zero);
  }

  public static async Task<CommandResult<Guid>> RecordAuthorizationAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid proposalId, EngagementLetterAuthorizationRequest request, CancellationToken ct = default)
  {
    if (!request.Reviewed || request.DocumentId == Guid.Empty || string.IsNullOrWhiteSpace(request.LetterSha256) ||
        request.LetterSha256.Length != 64 ||
        !request.LetterSha256.All(Uri.IsHexDigit))
      return CommandResult<Guid>.Fail("request.invalid", "Review the exact current engagement letter and its digest before authorizing issue.");
    if (!(await AuthorizePartnerAsync(db, actor, null, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current firm-wide Partner grant is required.");
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var current = await ResolveCurrentLetterAsync(db, actor.FirmId, proposalId, request.DocumentId,
      request.LetterSha256, ct);
    if (!current.Succeeded) return CommandResult<Guid>.Fail(current.ErrorCode!, current.Message!);
    if (!(await AuthorizePartnerAsync(db, actor, current.Value!.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current Partner grant is required for this client.");
    var prior = await db.EngagementLetterAuthorizationEvidence.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == actor.FirmId && x.CommercialDocumentId == current.Value.Document.Id, ct);
    if (prior is not null)
    {
      if (await CurrentAuthorizationAsync(db, actor.FirmId, current.Value, ct) is null)
        return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "Retained Partner authorization evidence is invalid; reconcile the letter before dispatch.");
      await tx.CommitAsync(ct);
      return CommandResult<Guid>.Ok(prior.Id);
    }
    var evidence = new EngagementLetterAuthorizationEvidence
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, CommercialDocumentId = current.Value.Document.Id,
      LetterSha256 = current.Value.Document.Sha256Hex, AuthorizedByUserId = actor.UserId,
      AuthorizedAt = DateTimeOffset.UtcNow,
      RequestHash = AuthorizationRequestHash(actor.UserId, current.Value.Document.Id, current.Value.Document.Sha256Hex)
    };
    db.EngagementLetterAuthorizationEvidence.Add(evidence);
    await db.SaveChangesAsync(ct);
    if (!(await AuthorizePartnerAsync(db, actor, current.Value.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Partner authorization changed before the command completed.");
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(evidence.Id);
  }

  public static async Task<CommandResult<Guid>> RecordDispatchAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid proposalId, Guid documentId, string expectedSha256, string dispatchChannel, string dispatchEvidenceReference,
    bool reviewed, CancellationToken ct = default)
  {
    var channel = dispatchChannel?.Trim().ToUpperInvariant() ?? string.Empty;
    var evidenceReference = dispatchEvidenceReference?.Trim() ?? string.Empty;
    if (!reviewed || string.IsNullOrWhiteSpace(expectedSha256) || expectedSha256.Length != 64 || !expectedSha256.All(Uri.IsHexDigit) ||
        !ProposalResponseChannels.All.Contains(channel) || evidenceReference.Length is < 1 or > 1000)
      return CommandResult<Guid>.Fail("request.invalid", "Review the exact authorized engagement letter, approved dispatch channel and source evidence reference before recording dispatch.");
    if (!(await AuthorizePartnerAsync(db, actor, null, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current firm-wide Partner grant is required.");
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var current = await ResolveCurrentLetterAsync(db, actor.FirmId, proposalId, documentId, expectedSha256, ct);
    if (!current.Succeeded) return CommandResult<Guid>.Fail(current.ErrorCode!, current.Message!);
    var letter = current.Value!;
    if (!(await AuthorizePartnerAsync(db, actor, letter.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current Partner grant is required for this client.");
    if (await CurrentAuthorizationAsync(db, actor.FirmId, letter, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "A Partner must authorize this exact letter before dispatch.");
    var existing = await DispatchesFor(db, actor.FirmId, letter).Take(2).ToListAsync(ct);
    if (existing.Count > 1)
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState,
        "Multiple dispatch records exist for this exact letter; reconcile them before recording terms acceptance.");
    if (existing.Count == 1)
    {
      var prior = existing[0];
      if (prior.RecipientRoutingId is not null && !string.IsNullOrWhiteSpace(prior.RecipientAuthorityBasis) && !prior.WasOverridden)
      {
        if (prior.DispatchChannel != channel || prior.DispatchEvidenceReference != evidenceReference)
          return CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict,
            "This exact letter already has different retained dispatch evidence; reconcile it before proceeding.");
        await tx.CommitAsync(ct);
        return CommandResult<Guid>.Ok(prior.Id);
      }
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
        "The letter already has a dispatch record for a different recipient. Generate a new approved letter revision.");
    }

    var asOf = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
    var route = await PracticeCrmService.ResolveCorrespondenceRecipientAsync(db, actor, letter.Client.Id,
      CorrespondencePurposes.Commercial, asOf, ct: ct);
    if (route.Status != RecipientResolutionStatus.Resolved || route.ClientContactId is not { } contactId ||
        route.RoutingId is not { } routingId)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        route.Message ?? "One current designated commercial signatory route is required before dispatch.");
    var contact = await db.ClientContacts.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == actor.FirmId && x.PracticeClientId == letter.Client.Id && x.Id == contactId, ct);
    if (contact is null || string.IsNullOrWhiteSpace(contact.SignatoryAuthority))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        "The designated recipient must have recorded signatory authority before an engagement letter can be dispatched.");

    var agreements = await db.EngagementFeeAgreements.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.ProposalId == proposalId)
      .Select(x => x.EngagementId).Take(2).ToListAsync(ct);
    if (agreements.Count > 1)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Resolve the ambiguous engagement link before recording letter dispatch.");
    var dispatch = await PracticeCrmService.RecordCorrespondenceDispatchAsync(db, actor,
      new(letter.Client.Id, agreements.SingleOrDefault(), CorrespondencePurposes.Commercial, contactId,
        DocumentType, letter.Document.Id.ToString("D"), letter.Quotation.Revision, letter.Document.Sha256Hex,
        WasOverridden: false, OverrideReason: null, RecipientRoutingId: routingId,
        RecipientAuthorityBasis: contact.SignatoryAuthority, DispatchChannel: channel,
        DispatchEvidenceReference: evidenceReference), ct);
    if (!dispatch.Succeeded) return dispatch;
    await tx.CommitAsync(ct);
    return dispatch;
  }

  public static async Task<CommandResult<Guid>> RecordAcceptanceAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid proposalId, Guid documentId, EngagementLetterTermsAcceptanceRequest request, CancellationToken ct = default)
  {
    var channel = request.Channel?.Trim().ToUpperInvariant() ?? string.Empty;
    var evidenceReference = request.EvidenceReference?.Trim() ?? string.Empty;
    var acceptedAt = NormalizePostgresTimestamp(request.AcceptedAt);
    if (!request.Reviewed || request.DispatchRecordId == Guid.Empty || string.IsNullOrWhiteSpace(request.LetterSha256) ||
        request.LetterSha256.Length != 64 ||
        !request.LetterSha256.All(Uri.IsHexDigit) || !ProposalResponseChannels.All.Contains(channel) ||
        evidenceReference.Length is < 1 or > 1000 || acceptedAt == default || acceptedAt > DateTimeOffset.UtcNow)
      return CommandResult<Guid>.Fail("request.invalid", "Record the verified signatory response, exact letter digest, approved channel, evidence reference and response time.");
    if (!(await AuthorizePartnerAsync(db, actor, null, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current firm-wide Partner grant is required.");
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var current = await ResolveCurrentLetterAsync(db, actor.FirmId, proposalId, documentId,
      request.LetterSha256, ct);
    if (!current.Succeeded) return CommandResult<Guid>.Fail(current.ErrorCode!, current.Message!);
    var letter = current.Value!;
    if (!(await AuthorizePartnerAsync(db, actor, letter.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current Partner grant is required for this client.");
    if (await CurrentAuthorizationAsync(db, actor.FirmId, letter, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "A Partner must authorize this exact letter before client acceptance is recorded.");
    var dispatches = await DispatchesFor(db, actor.FirmId, letter).Take(2).ToListAsync(ct);
    var dispatch = dispatches.Count == 1 ? dispatches[0] : null;
    var dispatchEvidenceReference = dispatch?.DispatchEvidenceReference;
    if (dispatch is null || dispatch.Id != request.DispatchRecordId || dispatch.WasOverridden ||
        dispatch.RecipientRoutingId is null || string.IsNullOrWhiteSpace(dispatch.RecipientAuthorityBasis) ||
        dispatch.DispatchChannel is null || !ProposalResponseChannels.All.Contains(dispatch.DispatchChannel) ||
        string.IsNullOrWhiteSpace(dispatchEvidenceReference) || dispatchEvidenceReference.Length > 1000 ||
        acceptedAt < dispatch.DispatchedAt)
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
        "Acceptance must be recorded against the exact dispatched letter and its designated signatory.");
    var requestHash = AcceptanceRequestHash(actor.UserId, dispatch.Id, letter.Document.Sha256Hex,
      channel, evidenceReference, acceptedAt);
    var prior = await db.EngagementLetterAcceptanceEvidence.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == actor.FirmId && x.CommercialDocumentId == letter.Document.Id, ct);
    if (prior is not null)
    {
      if (prior.RequestHash != requestHash ||
          await AcceptanceEvidenceAsync(db, actor.FirmId, letter, dispatch, ct) is null)
        return CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict,
          "This exact engagement letter already has different retained acceptance evidence; reconcile it before proceeding.");
      await tx.CommitAsync(ct);
      return CommandResult<Guid>.Ok(prior.Id);
    }
    var evidence = new EngagementLetterAcceptanceEvidence
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, PracticeClientId = letter.Client.Id,
      CommercialDocumentId = letter.Document.Id, CorrespondenceDispatchRecordId = dispatch.Id,
      RespondentContactId = dispatch.RecipientContactId, LetterSha256 = letter.Document.Sha256Hex,
      RespondentName = dispatch.RecipientName, RespondentEmail = dispatch.RecipientEmail,
      RespondentAuthorityBasis = dispatch.RecipientAuthorityBasis!, EvidenceReference = evidenceReference,
      Channel = channel, AcceptedAt = acceptedAt, RecordedByUserId = actor.UserId,
      RecordedAt = DateTimeOffset.UtcNow, RequestHash = requestHash
    };
    db.EngagementLetterAcceptanceEvidence.Add(evidence);
    await db.SaveChangesAsync(ct);
    if (!(await AuthorizePartnerAsync(db, actor, letter.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Partner authorization changed before the command completed.");
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(evidence.Id);
  }

  public static async Task<EngagementLetterTermsWorkspace> WorkspaceAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid proposalId, CancellationToken ct = default)
  {
    var accessible = await CommercialWorkspaceQuery.ProposalAsync(db, actor, proposalId, ct);
    if (!accessible.Succeeded)
      return UnavailableWorkspace();
    var proposal = await db.Proposals.AsNoTracking()
      .SingleAsync(x => x.FirmId == actor.FirmId && x.Id == proposalId, ct);
    return await WorkspaceForProposalAsync(db, actor, proposal, ct);
  }

  /// <summary>
  /// Projects the exact letter terms for an already-authorized activation read. The expected client fence avoids the
  /// standalone proposal workspace, whose contract requires an independent read snapshot when a transaction is active.
  /// </summary>
  internal static async Task<EngagementLetterTermsWorkspace> WorkspaceForActivationAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid proposalId, Guid expectedClientId,
    CancellationToken ct = default)
  {
    var proposal = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(
      x => x.FirmId == actor.FirmId && x.Id == proposalId && x.PracticeClientId == expectedClientId, ct);
    return proposal is null
      ? UnavailableWorkspace()
      : await WorkspaceForProposalAsync(db, actor, proposal, ct);
  }

  private static async Task<EngagementLetterTermsWorkspace> WorkspaceForProposalAsync(
    IAuditSphereDbContext db, ActorContext actor, Proposal proposal, CancellationToken ct)
  {
    var proposalId = proposal.Id;
    var clientId = proposal.PracticeClientId;
    var hasPartner = (await AuthorizePartnerAsync(db, actor, clientId, ct)).Succeeded;
    var documents = await db.CommercialDocuments.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.ProposalId == proposalId && x.Kind == CommercialDocumentKinds.EngagementLetter)
      .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(1).ToListAsync(ct);
    if (documents.Count == 0)
      return new(StateNotGenerated, null, null, null, null, null, null, null, null, null, null, null, null, null,
        "Generate the engagement letter from the current accepted offer and unconditional Partner clearance.",
        false, false, false);
    if (clientId is null)
      return new(StateStale, documents[0].Id, documents[0].Sha256Hex, null, null, null, null, null, null,
        null, null, null, null, null, "A converted client is required before the engagement letter can be issued.", false, false, false);
    var current = await ResolveCurrentLetterAsync(db, actor.FirmId, proposalId, documents[0].Id, null, ct);
    if (!current.Succeeded)
      return new(StateStale, documents[0].Id, documents[0].Sha256Hex, null, null, null, null, null, null,
        null, null, null, null, null, current.Message, false, false, false);
    var letter = current.Value!;
    var authorization = await CurrentAuthorizationAsync(db, actor.FirmId, letter, ct);
    var anyAuthorization = await db.EngagementLetterAuthorizationEvidence.AsNoTracking().AnyAsync(
      x => x.FirmId == actor.FirmId && x.CommercialDocumentId == letter.Document.Id, ct);
    if (anyAuthorization && authorization is null)
      return new(StateStale, letter.Document.Id, letter.Document.Sha256Hex, null, null, null, null, null, null,
        null, null, null, null, null, "Retained Partner authorization evidence does not match this exact letter.",
        false, false, false);
    if (authorization is null)
      return new(StateGenerated, letter.Document.Id, letter.Document.Sha256Hex, null, null, null, null, null, null,
        null, null, null, null, null, "A Partner must authorize this exact generated letter before dispatch.",
        hasPartner, false, false);
    var dispatches = await DispatchesFor(db, actor.FirmId, letter).Take(2).ToListAsync(ct);
    if (dispatches.Count > 1)
      return new(StateStale, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id, authorization.AuthorizedAt,
        null, null, null, null, null, null, null, null, null,
        "Multiple dispatch records exist for this exact letter; reconcile them before recording terms acceptance.",
        false, false, false);
    if (dispatches.Count == 0)
    {
      var asOf = DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
      var route = await PracticeCrmService.ResolveCorrespondenceRecipientAsync(db, actor, letter.Client.Id,
        CorrespondencePurposes.Commercial, asOf, ct: ct);
      var contact = route.ClientContactId is { } contactId ? await db.ClientContacts.AsNoTracking()
        .SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.PracticeClientId == letter.Client.Id && x.Id == contactId, ct) : null;
      var canDispatch = hasPartner && route.Status == RecipientResolutionStatus.Resolved &&
        route.RoutingId is not null && contact is { IsActive: true } && !string.IsNullOrWhiteSpace(contact.SignatoryAuthority);
      return new(StateAuthorized, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id,
        authorization.AuthorizedAt, null, contact?.FullName, contact?.Email, contact?.SignatoryAuthority,
        null, null, null, null, null,
        canDispatch ? "Review the designated commercial signatory and record the completed dispatch." :
          route.Message ?? "A current designated commercial signatory with recorded authority is required.",
        false, canDispatch, false);
    }
    var dispatch = dispatches[0];
    if (dispatch.WasOverridden || dispatch.RecipientRoutingId is null ||
        string.IsNullOrWhiteSpace(dispatch.RecipientAuthorityBasis) || dispatch.DispatchChannel is null ||
        !ProposalResponseChannels.All.Contains(dispatch.DispatchChannel) ||
        string.IsNullOrWhiteSpace(dispatch.DispatchEvidenceReference) || dispatch.DispatchEvidenceReference.Length > 1000)
      return new(StateStale, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id, authorization.AuthorizedAt,
        dispatch.Id, dispatch.RecipientName, dispatch.RecipientEmail, dispatch.RecipientAuthorityBasis,
        dispatch.DispatchedAt, null, null, null, null,
        "This dispatch lacks the current designated signatory evidence required for engagement terms.", false, false, false);
    var acceptanceEvidence = await AcceptanceEvidenceAsync(db, actor.FirmId, letter, dispatch, ct);
    var acceptance = await CurrentAcceptanceAsync(db, actor.FirmId, letter, dispatch, ct);
    var anyAcceptance = await db.EngagementLetterAcceptanceEvidence.AsNoTracking().AnyAsync(
      x => x.FirmId == actor.FirmId && x.CommercialDocumentId == letter.Document.Id, ct);
    if (acceptanceEvidence is { Channel: ProposalResponseChannels.SignedLetter } && acceptance is null)
    {
      var verification = await db.EngagementLetterSignedPdfVerifications.AsNoTracking().SingleOrDefaultAsync(
        x => x.FirmId == actor.FirmId && x.AcceptanceEvidenceId == acceptanceEvidence.Id, ct);
      var candidateRows = await db.EngagementLetterSignedPdfEvidences.AsNoTracking()
        .Where(x => x.FirmId == actor.FirmId && x.PracticeClientId == letter.Client.Id &&
          x.AcceptanceEvidenceId == acceptanceEvidence.Id)
        .OrderByDescending(x => x.UploadedAt).ThenBy(x => x.Id).Take(21)
        .Select(x => new { x.Id, x.FileName, x.ContentSha256, x.UploadedAt, x.UploadedByUserId })
        .ToListAsync(ct);
      var candidates = candidateRows.Select(x => new EngagementLetterSignedPdfCandidate(x.Id, x.FileName,
        x.ContentSha256, x.UploadedAt, x.UploadedByUserId,
        verification?.SignedPdfEvidenceId == x.Id ? verification.VerifiedByUserId : null,
        verification?.SignedPdfEvidenceId == x.Id ? verification.VerifiedAt : null,
        verification?.SignedPdfEvidenceId == x.Id ? verification.Reason : null)).ToArray();
      if (verification is not null || candidates.Length > 20)
        return new(StateStale, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id, authorization.AuthorizedAt,
          dispatch.Id, dispatch.RecipientName, dispatch.RecipientEmail, dispatch.RecipientAuthorityBasis,
          dispatch.DispatchedAt, acceptanceEvidence.Id, acceptanceEvidence.AcceptedAt, acceptanceEvidence.Channel,
          acceptanceEvidence.EvidenceReference,
          verification is not null
            ? "Retained signed-PDF verification no longer matches the exact uploaded bytes; preserve it and resolve the integrity exception."
            : "Too many signed-PDF candidates exist for this response; resolve the evidence history before proceeding.",
          false, false, false, dispatch.DispatchChannel, dispatch.DispatchEvidenceReference, candidates.Take(20).ToArray());
      return new(StateSignedPdfPending, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id, authorization.AuthorizedAt,
        dispatch.Id, dispatch.RecipientName, dispatch.RecipientEmail, dispatch.RecipientAuthorityBasis,
        dispatch.DispatchedAt, acceptanceEvidence.Id, acceptanceEvidence.AcceptedAt, acceptanceEvidence.Channel,
        acceptanceEvidence.EvidenceReference,
        "The signed-letter response is recorded. Upload the exact signed PDF, then have a Partner review and verify that retained file before engagement work can begin.",
        false, false, false, dispatch.DispatchChannel, dispatch.DispatchEvidenceReference, candidates,
        CanUploadSignedPdf: hasPartner, CanVerifySignedPdf: hasPartner && candidates.Length > 0);
    }
    if (anyAcceptance && (acceptanceEvidence is null || acceptance is null))
      return new(StateStale, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id, authorization.AuthorizedAt,
        dispatch.Id, dispatch.RecipientName, dispatch.RecipientEmail, dispatch.RecipientAuthorityBasis,
        dispatch.DispatchedAt, null, null, null, null, "Retained client response evidence does not match this exact dispatch or letter.",
        false, false, false);
    if (acceptance is not null)
    {
      IReadOnlyList<EngagementLetterSignedPdfCandidate>? signedPdfEvidence = null;
      if (acceptance.Channel == ProposalResponseChannels.SignedLetter)
      {
        var verification = await CurrentSignedPdfVerificationAsync(db, letter, acceptance, ct);
        if (verification is not null)
        {
          var pdf = await db.EngagementLetterSignedPdfEvidences.AsNoTracking().SingleAsync(x =>
            x.FirmId == actor.FirmId && x.PracticeClientId == letter.Client.Id &&
            x.AcceptanceEvidenceId == acceptance.Id && x.Id == verification.SignedPdfEvidenceId, ct);
          signedPdfEvidence = [new(pdf.Id, pdf.FileName, pdf.ContentSha256, pdf.UploadedAt, pdf.UploadedByUserId,
            verification.VerifiedByUserId, verification.VerifiedAt, verification.Reason)];
        }
      }
      return new(StateAccepted, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id, authorization.AuthorizedAt,
        dispatch.Id, dispatch.RecipientName, dispatch.RecipientEmail, dispatch.RecipientAuthorityBasis,
        dispatch.DispatchedAt, acceptance.Id, acceptance.AcceptedAt, acceptance.Channel, acceptance.EvidenceReference,
        "Client terms acceptance is recorded against this exact letter. Staff evidence does not establish external signature-provider acceptance or legal validity.",
        false, false, false, dispatch.DispatchChannel, dispatch.DispatchEvidenceReference, signedPdfEvidence);
    }
    return new(StateDispatched, letter.Document.Id, letter.Document.Sha256Hex, authorization.Id, authorization.AuthorizedAt,
      dispatch.Id, dispatch.RecipientName, dispatch.RecipientEmail, dispatch.RecipientAuthorityBasis,
      dispatch.DispatchedAt, null, null, null, null,
      "Record the designated signatory's response only after reviewing its source evidence.", false, false, hasPartner,
      dispatch.DispatchChannel, dispatch.DispatchEvidenceReference);
  }

  public static async Task<bool> HasCurrentAcceptanceAsync(IAuditSphereDbContext db, Guid firmId,
    Guid proposalId, Guid acceptanceDecisionId, CancellationToken ct = default)
  {
    var documents = await db.CommercialDocuments.AsNoTracking().Where(x => x.FirmId == firmId &&
        x.ProposalId == proposalId && x.Kind == CommercialDocumentKinds.EngagementLetter)
      .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(1).ToListAsync(ct);
    if (documents.Count != 1) return false;
    var current = await ResolveCurrentLetterAsync(db, firmId, proposalId, documents[0].Id, null, ct);
    if (!current.Succeeded || current.Value!.RiskDecision.Id != acceptanceDecisionId ||
        await CurrentAuthorizationAsync(db, firmId, current.Value, ct) is null)
      return false;
    var dispatches = await DispatchesFor(db, firmId, current.Value).Take(2).ToListAsync(ct);
    return dispatches.Count == 1 && await CurrentAcceptanceAsync(db, firmId, current.Value, dispatches[0], ct) is not null;
  }

  /// <summary>
  /// Validates the accepted terms already pinned to a fee agreement's exact quotation. Unlike activation and new-letter
  /// eligibility, an existing agreement does not become unbillable when later client inputs make its original risk decision
  /// stale. The immutable letter, its exact dispatch/response, and any required signed-PDF verification remain mandatory.
  /// </summary>
  internal static async Task<bool> HasAcceptedTermsForFeeAgreementAsync(IAuditSphereDbContext db,
    EngagementFeeAgreement agreement, CancellationToken ct = default)
  {
    var documents = await db.CommercialDocuments.AsNoTracking()
      .Where(x => x.FirmId == agreement.FirmId && x.ProposalId == agreement.ProposalId &&
        x.QuotationVersionId == agreement.QuotationVersionId && x.Kind == CommercialDocumentKinds.EngagementLetter)
      .Take(2).ToListAsync(ct);
    if (documents.Count != 1 || documents[0].AcceptanceDecisionId is not { } decisionId)
      return false;

    var document = documents[0];
    if (document.Bytes.Length == 0 ||
        !string.Equals(document.Sha256Hex, Hashing.Sha256Hex(document.Bytes), StringComparison.Ordinal))
      return false;

    var proposal = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == agreement.FirmId && x.Id == agreement.ProposalId &&
      x.PracticeClientId == agreement.PracticeClientId, ct);
    if (proposal is null)
      return false;

    var opportunity = await db.Opportunities.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == agreement.FirmId && x.Id == proposal.OpportunityId, ct);
    var client = await db.PracticeClients.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == agreement.FirmId && x.Id == agreement.PracticeClientId, ct);
    var quotation = await db.QuotationVersions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == agreement.FirmId && x.ProposalId == agreement.ProposalId &&
      x.Id == agreement.QuotationVersionId, ct);
    var decision = await db.AcceptanceDecisions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == agreement.FirmId && x.Id == decisionId &&
      x.PracticeClientId == agreement.PracticeClientId && x.Decision == "Accepted" &&
      x.DecidedByUserId != null && x.DecidedAt != null, ct);

    if (opportunity is null || client is null || quotation is null || decision is null ||
        !string.Equals(decision.ServiceRoute, opportunity.ServiceRoute, StringComparison.Ordinal) ||
        (decision.OpportunityId is { } decisionOpportunityId && decisionOpportunityId != opportunity.Id) ||
        quotation.Fee != agreement.AgreedFee ||
        !string.Equals(quotation.Currency, agreement.Currency, StringComparison.OrdinalIgnoreCase) ||
        (decision.EngagementId is { } decisionEngagementId && decisionEngagementId != agreement.EngagementId))
      return false;

    var letter = new CurrentLetter(proposal, opportunity, client, quotation, decision, document);
    var dispatches = await DispatchesFor(db, agreement.FirmId, letter).Take(2).ToListAsync(ct);
    return dispatches.Count == 1 && await CurrentAcceptanceAsync(db, agreement.FirmId, letter, dispatches[0], ct) is not null;
  }
}
