using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Pdf.IO;

namespace AuditSphereOps.Application.Practice;

public sealed record SignedEngagementLetterPdfFile(string FileName, byte[] Content, string Sha256);

public static partial class EngagementLetterTermsService
{
  public const int MaxSignedEngagementLetterPdfBytes = 10 * 1024 * 1024;
  private const int MaxSignedPdfCandidatesPerResponse = 20;

  private static async Task<EngagementLetterAcceptanceEvidence?> CurrentAcceptanceAsync(
    IAuditSphereDbContext db, Guid firmId, CurrentLetter letter, CorrespondenceDispatchRecord? dispatch,
    CancellationToken ct)
  {
    var acceptance = await AcceptanceEvidenceAsync(db, firmId, letter, dispatch, ct);
    if (acceptance is null || acceptance.Channel != ProposalResponseChannels.SignedLetter)
      return acceptance;
    return await CurrentSignedPdfVerificationAsync(db, letter, acceptance, ct) is null ? null : acceptance;
  }

  private static string SignedPdfVerificationRequestHash(Guid actorId, Guid acceptanceEvidenceId,
    Guid pdfEvidenceId, string letterSha256, string pdfSha256, string reason) =>
    Hashing.Sha256Hex(JsonSerializer.Serialize(new
    {
      actorId, acceptanceEvidenceId, pdfEvidenceId, letterSha256, pdfSha256, reason
    }));

  private static async Task<EngagementLetterSignedPdfVerification?> CurrentSignedPdfVerificationAsync(
    IAuditSphereDbContext db, CurrentLetter letter, EngagementLetterAcceptanceEvidence acceptance,
    CancellationToken ct)
  {
    var verifications = await db.EngagementLetterSignedPdfVerifications.AsNoTracking()
      .Where(x => x.FirmId == letter.Client.FirmId && x.PracticeClientId == letter.Client.Id &&
        x.AcceptanceEvidenceId == acceptance.Id)
      .Take(2).ToListAsync(ct);
    if (verifications.Count != 1) return null;
    var verification = verifications[0];
    var pdf = await db.EngagementLetterSignedPdfEvidences.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == letter.Client.FirmId && x.PracticeClientId == letter.Client.Id &&
      x.AcceptanceEvidenceId == acceptance.Id && x.Id == verification.SignedPdfEvidenceId, ct);
    if (pdf is null || verification.LetterSha256 != letter.Document.Sha256Hex ||
        verification.SignedPdfSha256 != pdf.ContentSha256 || pdf.Content.Length is < 1 or > MaxSignedEngagementLetterPdfBytes ||
        Hashing.Sha256Hex(pdf.Content) != pdf.ContentSha256 || !ValidPdf(pdf.Content) ||
        verification.VerifiedAt < pdf.UploadedAt || verification.VerifiedAt > DateTimeOffset.UtcNow ||
        string.IsNullOrWhiteSpace(verification.Reason) || verification.Reason.Length is < 10 or > 2000 ||
        !string.Equals(verification.RequestHash, SignedPdfVerificationRequestHash(verification.VerifiedByUserId,
          acceptance.Id, pdf.Id, verification.LetterSha256, verification.SignedPdfSha256, verification.Reason),
          StringComparison.Ordinal))
      return null;
    return verification;
  }

  private static bool ValidPdf(byte[] bytes)
  {
    if (bytes.Length < 5 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) return false;
    try
    {
      using var stream = new MemoryStream(bytes);
      using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
      return document.PageCount > 0 && !document.SecuritySettings.IsEncrypted;
    }
    catch { return false; }
  }

  public static async Task<CommandResult<Guid>> UploadSignedAcceptancePdfAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid proposalId, Guid documentId, Guid acceptanceEvidenceId, string letterSha256,
    string fileName, byte[] pdfBytes, CancellationToken ct = default)
  {
    var safeName = Path.GetFileName(fileName ?? string.Empty).Trim();
    if (documentId == Guid.Empty || acceptanceEvidenceId == Guid.Empty || letterSha256?.Length != 64 ||
        !letterSha256.All(Uri.IsHexDigit) || safeName.Length is < 5 or > 255 ||
        !safeName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || pdfBytes is null ||
        pdfBytes.Length is < 1 or > MaxSignedEngagementLetterPdfBytes || !ValidPdf(pdfBytes))
      return CommandResult<Guid>.Fail("request.invalid", "Upload a readable, unencrypted signed PDF of at most 10 MB with a .pdf filename.");
    if (!(await AuthorizePartnerAsync(db, actor, null, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current firm-wide Partner grant is required.");

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var current = await ResolveCurrentLetterAsync(db, actor.FirmId, proposalId, documentId, letterSha256, ct);
    if (!current.Succeeded) return CommandResult<Guid>.Fail(current.ErrorCode!, current.Message!);
    var letter = current.Value!;
    if (!(await AuthorizePartnerAsync(db, actor, letter.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current Partner grant is required for this client.");
    var dispatches = await DispatchesFor(db, actor.FirmId, letter).Take(2).ToListAsync(ct);
    var dispatch = dispatches.Count == 1 ? dispatches[0] : null;
    var acceptance = await AcceptanceEvidenceAsync(db, actor.FirmId, letter, dispatch, ct);
    if (acceptance is null || acceptance.Id != acceptanceEvidenceId ||
        acceptance.Channel != ProposalResponseChannels.SignedLetter)
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
        "The signed PDF must be linked to the current recorded signed-letter response for this exact letter.");

    var sha = Hashing.Sha256Hex(pdfBytes);
    var prior = await db.EngagementLetterSignedPdfEvidences.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.AcceptanceEvidenceId == acceptance.Id && x.ContentSha256 == sha, ct);
    if (prior is not null)
    {
      if (!prior.Content.AsSpan().SequenceEqual(pdfBytes) || Hashing.Sha256Hex(prior.Content) != prior.ContentSha256)
        return CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "The retained PDF digest does not match its exact bytes.");
      await tx.CommitAsync(ct);
      return CommandResult<Guid>.Ok(prior.Id);
    }
    if (await db.EngagementLetterSignedPdfVerifications.AnyAsync(x =>
          x.FirmId == actor.FirmId && x.AcceptanceEvidenceId == acceptance.Id, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState,
        "A Partner has already verified a PDF for this response; preserve the verified evidence and resolve any later change through a new engagement-letter version.");
    if (await db.EngagementLetterSignedPdfEvidences.CountAsync(x =>
          x.FirmId == actor.FirmId && x.AcceptanceEvidenceId == acceptance.Id, ct) >= MaxSignedPdfCandidatesPerResponse)
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState,
        "Twenty signed-PDF candidates are already retained for this response; preserve them and resolve the evidence history before adding another.");

    var evidence = new EngagementLetterSignedPdfEvidence
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, PracticeClientId = letter.Client.Id,
      AcceptanceEvidenceId = acceptance.Id, FileName = safeName, Content = pdfBytes.ToArray(),
      ContentSha256 = sha, UploadedByUserId = actor.UserId, UploadedAt = DateTimeOffset.UtcNow
    };
    db.EngagementLetterSignedPdfEvidences.Add(evidence);
    await db.SaveChangesAsync(ct);
    if (!(await AuthorizePartnerAsync(db, actor, letter.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Partner authorization changed before the upload completed.");
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(evidence.Id);
  }

  public static async Task<CommandResult<Guid>> VerifySignedAcceptancePdfAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid proposalId, Guid documentId, Guid acceptanceEvidenceId, Guid pdfEvidenceId,
    string letterSha256, string pdfSha256, string reason, bool reviewed, CancellationToken ct = default)
  {
    var normalizedReason = (reason ?? string.Empty).Trim();
    if (!reviewed || documentId == Guid.Empty || acceptanceEvidenceId == Guid.Empty || pdfEvidenceId == Guid.Empty ||
        letterSha256?.Length != 64 || !letterSha256.All(Uri.IsHexDigit) ||
        pdfSha256?.Length != 64 || !pdfSha256.All(Uri.IsHexDigit) || normalizedReason.Length is < 10 or > 2000)
      return CommandResult<Guid>.Fail("request.invalid", "Review the exact uploaded PDF and record 10 to 2,000 characters describing the Partner's verification.");
    if (!(await AuthorizePartnerAsync(db, actor, null, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current firm-wide Partner grant is required.");

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var current = await ResolveCurrentLetterAsync(db, actor.FirmId, proposalId, documentId, letterSha256, ct);
    if (!current.Succeeded) return CommandResult<Guid>.Fail(current.ErrorCode!, current.Message!);
    var letter = current.Value!;
    if (!(await AuthorizePartnerAsync(db, actor, letter.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "A current Partner grant is required for this client.");
    var dispatches = await DispatchesFor(db, actor.FirmId, letter).Take(2).ToListAsync(ct);
    var dispatch = dispatches.Count == 1 ? dispatches[0] : null;
    var acceptance = await AcceptanceEvidenceAsync(db, actor.FirmId, letter, dispatch, ct);
    if (acceptance is null || acceptance.Id != acceptanceEvidenceId ||
        acceptance.Channel != ProposalResponseChannels.SignedLetter)
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
        "The signed PDF response no longer matches the current dispatched engagement letter.");
    var pdf = await db.EngagementLetterSignedPdfEvidences.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.PracticeClientId == letter.Client.Id &&
      x.AcceptanceEvidenceId == acceptance.Id && x.Id == pdfEvidenceId, ct);
    if (pdf is null || pdf.ContentSha256 != pdfSha256 || Hashing.Sha256Hex(pdf.Content) != pdf.ContentSha256 ||
        !ValidPdf(pdf.Content))
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
        "The uploaded PDF bytes or digest changed; refresh the exact retained candidate before verification.");

    var requestHash = SignedPdfVerificationRequestHash(actor.UserId, acceptance.Id, pdf.Id,
      letter.Document.Sha256Hex, pdf.ContentSha256, normalizedReason);
    var prior = await db.EngagementLetterSignedPdfVerifications.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.AcceptanceEvidenceId == acceptance.Id, ct);
    if (prior is not null)
    {
      if (prior.SignedPdfEvidenceId != pdf.Id || prior.RequestHash != requestHash ||
          await CurrentSignedPdfVerificationAsync(db, letter, acceptance, ct) is null)
        return CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict,
          "A different signed PDF verification is already retained for this exact response.");
      await tx.CommitAsync(ct);
      return CommandResult<Guid>.Ok(prior.Id);
    }

    var verification = new EngagementLetterSignedPdfVerification
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, PracticeClientId = letter.Client.Id,
      AcceptanceEvidenceId = acceptance.Id, SignedPdfEvidenceId = pdf.Id,
      LetterSha256 = letter.Document.Sha256Hex, SignedPdfSha256 = pdf.ContentSha256,
      VerifiedByUserId = actor.UserId, VerifiedAt = DateTimeOffset.UtcNow,
      Reason = normalizedReason, RequestHash = requestHash
    };
    db.EngagementLetterSignedPdfVerifications.Add(verification);
    await db.SaveChangesAsync(ct);
    if (!(await AuthorizePartnerAsync(db, actor, letter.Client.Id, ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Partner authorization changed before verification completed.");
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(verification.Id);
  }

  public static async Task<CommandResult<SignedEngagementLetterPdfFile>> GetSignedAcceptancePdfAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid proposalId, Guid documentId,
    Guid acceptanceEvidenceId, Guid pdfEvidenceId, CancellationToken ct = default)
  {
    var authorized = await CommercialWorkspaceQuery.ProposalAsync(db, actor, proposalId, ct);
    if (!authorized.Succeeded)
      return CommandResult<SignedEngagementLetterPdfFile>.Fail(ErrorCodes.ScopeDenied, "Signed letter evidence unavailable.");
    var document = await db.CommercialDocuments.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.ProposalId == proposalId && x.Id == documentId &&
      x.Kind == CommercialDocumentKinds.EngagementLetter, ct);
    var acceptance = await db.EngagementLetterAcceptanceEvidence.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.Id == acceptanceEvidenceId && x.CommercialDocumentId == documentId &&
      x.Channel == ProposalResponseChannels.SignedLetter, ct);
    var pdf = await db.EngagementLetterSignedPdfEvidences.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.AcceptanceEvidenceId == acceptanceEvidenceId && x.Id == pdfEvidenceId, ct);
    if (document is null || acceptance is null || pdf is null || acceptance.LetterSha256 != document.Sha256Hex ||
        Hashing.Sha256Hex(document.Bytes) != document.Sha256Hex ||
        pdf.PracticeClientId != acceptance.PracticeClientId || pdf.Content.Length is < 1 or > MaxSignedEngagementLetterPdfBytes ||
        pdf.ContentSha256.Length != 64 || Hashing.Sha256Hex(pdf.Content) != pdf.ContentSha256 || !ValidPdf(pdf.Content))
      return CommandResult<SignedEngagementLetterPdfFile>.Fail(ErrorCodes.ScopeDenied, "Signed letter evidence unavailable.");
    var finalAuthorization = await CommercialWorkspaceQuery.ProposalAsync(db, actor, proposalId, ct);
    if (!finalAuthorization.Succeeded)
      return CommandResult<SignedEngagementLetterPdfFile>.Fail(ErrorCodes.ScopeDenied, "Signed letter evidence unavailable.");
    return CommandResult<SignedEngagementLetterPdfFile>.Ok(
      new(pdf.FileName, pdf.Content.ToArray(), pdf.ContentSha256));
  }
}
