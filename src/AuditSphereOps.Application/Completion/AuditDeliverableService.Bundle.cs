using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Completion;

public record BundleView(Guid Id, string Sha256, DateTimeOffset AssembledAt);
public sealed record ClientBundleView(Guid Id, string Sha256, DateTimeOffset AssembledAt, string ManifestSha256, DateTimeOffset? AcknowledgedAt)
  : BundleView(Id, Sha256, AssembledAt);
public sealed record BundleAssemblyState(IReadOnlyList<string> Blockers, IReadOnlyList<BundleView> Bundles);

public static partial class AuditDeliverableService
{
  internal const int MaxClientPortalBundles = 100;
  private const long MaximumBundleBytes = 100L * 1024 * 1024;

  /// <summary>All byte assembly is local. The financial release/checkpoint and posted invoice must already exist.</summary>
  public static Task<CommandResult<Guid>> AssembleBundleAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId,
    bool financialStatementsReviewed, CancellationToken ct = default, IReportSigningCredentialSource? signing = null)
    => AssembleBundleCoreAsync(db, actor, engagementId, financialStatementsReviewed, MaximumBundleBytes, ct, signing);

  internal static Task<CommandResult<Guid>> AssembleBundleWithByteLimitForTestsAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid engagementId, bool financialStatementsReviewed, long finalByteLimit, CancellationToken ct = default,
    IReportSigningCredentialSource? signing = null)
  {
    if (finalByteLimit is < 0 or > MaximumBundleBytes) throw new ArgumentOutOfRangeException(nameof(finalByteLimit));
    return AssembleBundleCoreAsync(db, actor, engagementId, financialStatementsReviewed, finalByteLimit, ct, signing);
  }

  private static async Task<CommandResult<Guid>> AssembleBundleCoreAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId,
    bool financialStatementsReviewed, long finalByteLimit, CancellationToken ct, IReportSigningCredentialSource? signing)
  {
    var auth = await AuthorizePartnerAsync(db, actor, engagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (!financialStatementsReviewed) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Confirm that you reviewed the exact released financial statements for certification with this report.");
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, engagementId, ct);
    auth = await AuthorizePartnerAsync(db, actor, engagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var inputs = await BundleInputsAsync(db, actor, engagementId, includeContent: true, ct);
    if (inputs.Blockers.Count != 0) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, string.Join(" ", inputs.Blockers));
    var report = inputs.Report!; var management = inputs.Management!; var scan = inputs.Scan!;
    var release = inputs.Release!; var statements = inputs.Statements!; var composition = inputs.Composition!;
    var statementWord = inputs.StatementWord!; var statementExcel = inputs.StatementExcel!; var invoice = inputs.Invoice!;
    var representation = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == scan.DeliverableId && x.FirmId == actor.FirmId, ct);
    var engagement = await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == engagementId && x.FirmId == actor.FirmId, ct);
    var client = await db.PracticeClients.AsNoTracking().SingleAsync(x => x.Id == engagement.PracticeClientId && x.FirmId == actor.FirmId, ct);
    var firm = await db.FirmCommercialProfiles.AsNoTracking().Where(x => x.FirmId == actor.FirmId).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
    const int maxCorrespondenceRows = 10000;
    if (await db.PbcCommunications.CountAsync(x => x.FirmId == actor.FirmId && x.ClientId == client.Id && x.EngagementId == engagementId, ct) > maxCorrespondenceRows ||
        await db.ClientDeliverableComments.CountAsync(x => x.FirmId == actor.FirmId && db.ClientDeliverableReviews.Any(r => r.FirmId == actor.FirmId && r.EngagementId == engagementId && r.Id == x.ReviewId), ct) > maxCorrespondenceRows)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The correspondence exceeds the bounded assembly limit; request an approved delivery arrangement.");
    var confirmationRows = await ConfirmationRowsAsync(db, actor.FirmId, engagementId, ct);
    var communications = await db.PbcCommunications.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.ClientId == client.Id && x.EngagementId == engagementId)
      .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Take(maxCorrespondenceRows + 1)
      .Select(x => new { x.Id, x.PbcRequestId, x.Kind, x.Body, x.AuthorUserId, x.CreatedAt }).ToListAsync(ct);
    var reviewIds = db.ClientDeliverableReviews.Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId).Select(x => x.Id);
    var comments = await db.ClientDeliverableComments.AsNoTracking().Where(x => x.FirmId == actor.FirmId && reviewIds.Contains(x.ReviewId))
      .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Take(maxCorrespondenceRows + 1)
      .Select(x => new { x.Id, x.ReviewId, x.Body, x.CreatedAt, x.Resolution, x.ResolvedAt }).ToListAsync(ct);
    // Recheck the bounded reads: correspondence can be appended after the early count queries.
    if (communications.Count > maxCorrespondenceRows || comments.Count > maxCorrespondenceRows)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The correspondence exceeds the bounded assembly limit; request an approved delivery arrangement.");
    var correspondenceJson = JsonSerializer.Serialize(new { Confirmations = confirmationRows, Communications = communications, ClearedQueries = comments });
    var lines = await db.InvoiceLines.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.InvoiceId == invoice.Id).OrderBy(x => x.Id).ToListAsync(ct);
    var sourceDigest = Digest(new { Report = report.Id, Management = management.Id, Scan = scan.Id, Release = release.Id, Artifact = statements.Id,
      Composition = composition.Id, CompositionManifest = composition.ManifestDigest,
      StatementWord = new { statementWord.Id, statementWord.ArtifactSha256Hex },
      StatementExcel = new { statementExcel.Id, statementExcel.ArtifactSha256Hex },
      Invoice = invoice.Id, InvoiceRevision = invoice.Revision, InvoiceStatus = invoice.Status, invoice.Total, invoice.PostedAt,
      Lines = lines.Select(x => new { x.Id, x.Description, x.Quantity, x.UnitPrice, x.LineTotal }), Correspondence = correspondenceJson,
      Profile = firm?.Id, CertifiedBy = actor.UserId });
    var prior = await db.CommercialDeliverableBundles.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.SourceDigest == sourceDigest, ct);
    if ((long)report.Content.Length + management.Content.Length + scan.Content.Length + statements.ArtifactBytes.Length +
        statementWord.ArtifactBytes.Length + statementExcel.ArtifactBytes.Length + Encoding.UTF8.GetByteCount(correspondenceJson) > MaximumBundleBytes)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The bundle exceeds the 100 MB assembly limit; request an approved delivery arrangement.");
    if (!ValidPdf(report.Content) || !ValidPdf(statements.ArtifactBytes))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The report or financial statements are not readable PDF artifacts.");
    var date = DateOnly.FromDateTime(release.ReleasedAt.UtcDateTime);
    var feePdf = AuditDeliverableRenderer.RenderPdf(new(firm?.LegalName ?? "Audit firm", "Final balance fee note", invoice.InvoiceNumber, date, client.LegalName,
      [new("Posted invoice", [$"Invoice {invoice.InvoiceNumber}; revision {invoice.Revision}; status {invoice.Status}.",
        $"Total: {invoice.Total:N2} {invoice.Currency}. Posted: {invoice.PostedAt:yyyy-MM-dd}.",
        "This note references the posted balance invoice; payments and finance approvals remain in the finance workflow."],
        new DocumentTable(["Description", "Quantity", "Unit price", "Amount"], lines.Select(x => (IReadOnlyList<string>)[x.Description,
          x.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), x.UnitPrice.ToString(System.Globalization.CultureInfo.InvariantCulture), x.LineTotal.ToString(System.Globalization.CultureInfo.InvariantCulture)]).ToList()))]));
    var signatureApplication = await db.SignatureApplications.AsNoTracking().SingleAsync(x => x.FirmId == actor.FirmId && x.SignedDeliverableId == report.Id, ct);
    // A certificate-signed report must still verify before it is released, and when certificate signing is required
    // an image-only report cannot be bundled (ADR-0016). The certified statements are signed with the same certificate.
    var certificateSigned = signatureApplication.SignatureKind == ReportSignatureKinds.Certificate;
    if ((signing?.Required ?? false) && !certificateSigned)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        "Certificate signing is required, but this report carries a signature image only. Generate a new report version and sign it with the firm's certificate.");
    System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null;
    if (certificateSigned)
    {
      var integrity = CheckReportSignature(report, signatureApplication);
      if (integrity.State != ReportSignatureStates.Valid)
        return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, $"The signed report failed its certificate check and cannot be released: {integrity.Message}");
      var credential = ReportCertificateSigning.Resolve(signing, DateTimeOffset.UtcNow);
      if (!credential.Succeeded) return CommandResult<Guid>.Fail(credential.ErrorCode!, credential.Message!);
      certificate = credential.Value;
      if (certificate is null)
        return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
          "The report is certificate-signed, but no report-signing certificate is available to certify the financial statements.");
    }
    using var certificateScope = certificate;
    if (certificate is not null && !string.Equals(ReportCertificateSigning.ThumbprintSha256(certificate),
        signatureApplication.CertificateThumbprintSha256, StringComparison.OrdinalIgnoreCase))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        "The certification credential does not match the certificate on the signed report. Restore the approved matching credential or review and sign a new report version.");
    // Replay is an assembly action too: a stored bundle must not bypass the current signing policy or credential checks.
    if (prior is not null) return CommandResult<Guid>.Ok(prior.Id);
    var specimen = await db.SignatureSpecimens.AsNoTracking().SingleAsync(x => x.FirmId == actor.FirmId && x.Id == signatureApplication.SpecimenId, ct);
    using var summary = JsonDocument.Parse(report.InputSummaryJson);
    var sealId = summary.RootElement.GetProperty("Seal").GetGuid();
    var seal = await db.FirmSealSpecimens.AsNoTracking().SingleAsync(x => x.FirmId == actor.FirmId && x.Id == sealId, ct);
    var signer = await db.Users.AsNoTracking().SingleAsync(x => x.FirmId == actor.FirmId && x.Id == report.CreatedByUserId, ct);
    var cover = AuditDeliverableRenderer.RenderPdf(new(firm?.LegalName ?? "Audit firm", "Financial statements certification", statements.Id.ToString("D"), date,
      client.LegalName, [new("Exact reviewed financial statements", [$"Package: {statements.FinancialPackageId}; revision: {statements.PackageRevision}.",
        $"Source PDF SHA-256: {statements.ArtifactSha256Hex}", $"Released under manifest: {release.ManifestDigest}.",
        certificateSigned
          ? "The Engagement Partner confirms these exact released statements accompany the signed auditor's report. This document is certificate-signed; the signature and seal images are its visible appearance."
          : "The Engagement Partner confirms these exact released statements accompany the signed auditor's report. Signature and seal are approved visual images."])],
      "Engagement Partner", new(specimen.PngContent, specimen.WidthPixels, specimen.HeightPixels, signer.DisplayName, "Engagement Partner", date), seal.PngContent));
    var certifiedStatements = JoinPdfs(statements.ArtifactBytes, cover);
    if (certificate is not null)
    {
      certifiedStatements = await AuditDeliverableRenderer.CertificateSignPdfAsync(certifiedStatements, certificate,
        $"Financial statements certified with the independent auditor's report by {signer.DisplayName}, Engagement Partner", firm?.LegalName ?? "Audit firm");
      if (ReportSignatureVerifier.Verify(certifiedStatements).State != ReportSignatureStates.Valid)
        return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The certified statements could not be verified after signing; the bundle was not assembled.");
    }
    var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
    {
      ["01_Report_and_statements/Independent_auditors_report.pdf"] = report.Content,
      ["01_Report_and_statements/Selected_financial_statements.pdf"] = statements.ArtifactBytes,
      ["01_Report_and_statements/Selected_financial_statements.docx"] = statementWord.ArtifactBytes,
      ["01_Report_and_statements/Selected_financial_statements.xlsx"] = statementExcel.ArtifactBytes,
      ["01_Report_and_statements/Certified_financial_statements.pdf"] = certifiedStatements,
      ["02_Management_letter/Management_letter.docx"] = management.Content,
      ["03_Representation_letter/Representation_letter.docx"] = representation.Content,
      ["03_Representation_letter/Management_signed_letter.pdf"] = scan.Content,
      ["04_Management_correspondence/Audit_trail.json"] = Encoding.UTF8.GetBytes(correspondenceJson),
      ["05_Final_balance/Balance_fee_note.pdf"] = feePdf
    };
    var manifest = JsonSerializer.Serialize(new
    {
      Format = "STE-FIVE-PART-v1", actor.FirmId, ClientId = client.Id, EngagementId = engagementId,
      SignedReport = report.Id, FinancialPackageRelease = release.Id, FinancialPackageArtifact = statements.Id, statements.ArtifactSha256Hex,
      SelectedStatementComposition = new
      {
        composition.Id, composition.PresentationRevisionId, composition.PackageCalculationHash,
        ManifestDigest = composition.ManifestDigest,
        Pdf = new { ArtifactId = statements.Id, Sha256 = statements.ArtifactSha256Hex },
        Word = new { ArtifactId = statementWord.Id, Sha256 = statementWord.ArtifactSha256Hex },
        Excel = new { ArtifactId = statementExcel.Id, Sha256 = statementExcel.ArtifactSha256Hex },
      },
      ManagementLetter = management.Id, RepresentationLetter = representation.Id, SignedRepresentation = scan.Id, scan.ContentSha256,
      BalanceInvoice = invoice.Id, InvoiceRevision = invoice.Revision, InvoiceStatus = invoice.Status,
      CertifiedBy = actor.UserId, SourceSignature = specimen.Sha256, Seal = seal.Sha256,
      ReportSignatureKind = signatureApplication.SignatureKind, ReportCertificateThumbprintSha256 = signatureApplication.CertificateThumbprintSha256,
      Parts = files.Select(x => new { Path = x.Key, Sha256 = Hashing.Sha256Hex(x.Value), Bytes = x.Value.Length })
    });
    var digest = Hashing.Sha256Hex(manifest);
    files["manifest.json"] = Encoding.UTF8.GetBytes(manifest);
    if (!BundlePartsWithinLimit(files.Values.Select(x => x.LongLength), finalByteLimit, out _))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The bundle exceeds the 100 MB assembly limit; request an approved delivery arrangement.");
    using var output = new MemoryStream();
    using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
      foreach (var (name, bytes) in files)
      {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open(); stream.Write(bytes);
      }
    if (output.Length > finalByteLimit)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The bundle exceeds the 100 MB assembly limit; request an approved delivery arrangement.");
    var content = output.ToArray();
    var bundle = new CommercialDeliverableBundle
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = client.Id, EngagementId = engagementId, SignedReportId = report.Id,
      FinancialPackageReleaseId = release.Id, FinancialPackageArtifactId = statements.Id,
      FinancialStatementCompositionId = composition.Id, CompositionManifestDigest = composition.ManifestDigest, ManagementLetterId = management.Id,
      SignedRepresentationLetterId = scan.Id, BalanceInvoiceId = invoice.Id, ManifestJson = manifest, ManifestSha256 = digest,
      SourceDigest = sourceDigest, Content = content, ContentSha256 = Hashing.Sha256Hex(content), AssembledByUserId = actor.UserId, AssembledAt = DateTimeOffset.UtcNow
    };
    db.CommercialDeliverableBundles.Add(bundle);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(bundle.Id);
  }

  internal static bool BundlePartsWithinLimit(IEnumerable<long> partLengths, long maximumBytes, out long totalBytes)
  {
    ArgumentNullException.ThrowIfNull(partLengths);
    totalBytes = 0;
    try
    {
      foreach (var partLength in partLengths)
      {
        if (partLength < 0) return false;
        totalBytes = checked(totalBytes + partLength);
      }
    }
    catch (OverflowException)
    {
      totalBytes = long.MaxValue;
      return false;
    }
    return totalBytes <= maximumBytes;
  }

  private sealed record BundleInputs(List<string> Blockers, AuditDeliverable? Report, AuditDeliverable? Management,
    SignedRepresentationLetter? Scan, Release? Release, FinancialPackageArtifact? Statements,
    FinancialStatementComposition? Composition, FinancialPackageArtifact? StatementWord, FinancialPackageArtifact? StatementExcel, Invoice? Invoice);

  private static async Task<BundleInputs> BundleInputsAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId,
    bool includeContent, CancellationToken ct)
  {
    var blockers = new List<string>();
    var rows = await db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId)
      .OrderByDescending(x => x.Version).ThenByDescending(x => x.CreatedAt)
      .Select(x => new DeliverableMeta(x.Id, x.FirmId, x.ClientId, x.EngagementId, x.Kind, x.Version,
        x.InputDigest, x.InputSummaryJson, x.SignedFromDeliverableId, x.ContentSha256, x.CreatedByUserId, x.CreatedAt))
      .ToListAsync(ct);
    var opinion = await CurrentOpinionForAuthorizedScopeAsync(db, actor, engagementId, ct);
    var reportMeta = rows.FirstOrDefault(x => x.Kind == DeliverableKinds.IndependentAuditorsReport && x.SignedFromDeliverableId != null);
    var reportBasis = reportMeta?.SignedFromDeliverableId is { } sourceReportId
      ? rows.SingleOrDefault(x => x.Id == sourceReportId && x.Kind == DeliverableKinds.IndependentAuditorsReport && x.SignedFromDeliverableId == null)
      : null;
    if (opinion is null || reportMeta is null || reportMeta.CreatedByUserId != opinion.DecidedByUserId ||
        !await IsCurrentForAuthorizedScopeAsync(db, actor, reportMeta, ct))
      blockers.Add("The deciding Engagement Partner must sign a current auditor's report.");
    if (reportMeta is not null)
    {
      using var proof = JsonDocument.Parse(reportMeta.InputSummaryJson);
      if (!proof.RootElement.TryGetProperty("Seal", out var sealProof) || !sealProof.TryGetGuid(out var sealId) ||
          !await db.FirmSealSpecimens.AnyAsync(x => x.FirmId == actor.FirmId && x.Id == sealId, ct))
        blockers.Add("The signed report requires a recorded firm-seal version; regenerate and sign through the current workflow.");
    }
    var managementMeta = rows.FirstOrDefault(x => x.Kind == DeliverableKinds.ManagementLetter);
    if (managementMeta is null || !await IsCurrentForAuthorizedScopeAsync(db, actor, managementMeta, ct)) blockers.Add("Generate a current management letter.");
    var letterMeta = rows.FirstOrDefault(x => x.Kind == DeliverableKinds.RepresentationLetter);
    Guid? scanId = letterMeta is null ? null : await db.SignedRepresentationLetters.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.DeliverableId == letterMeta.Id &&
      x.DeliverableSha256 == letterMeta.ContentSha256 && db.RepresentationLetterVerifications.Any(v => v.FirmId == actor.FirmId && v.SignedLetterId == x.Id))
      .OrderByDescending(x => x.UploadedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
    if (scanId is null || letterMeta is null || !await IsCurrentForAuthorizedScopeAsync(db, actor, letterMeta, ct)) blockers.Add("A Partner-verified signed scan of the current representation letter is required.");
    var clientGate = await ClientGateAsync(db, actor, engagementId, ct);
    if (clientGate is not null && scanId is not null) blockers.Add(clientGate);
    var eqr = await db.EqrCases.AsNoTracking().FirstOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct);
    if (eqr is not null)
    {
      var concurrence = await CurrentEqrDecisionAsync(db, actor.FirmId, eqr, ct);
      if (eqr.Status != "CONCURRED" || concurrence is null || concurrence.Status != "CONCURRED")
        blockers.Add($"Engagement quality review (EQR) status is {eqr.Status}; a current retained concurrence is required before releasing the deliverable bundle.");
      else
      {
        var expected = await ExpectedDigestAsync(db, actor, engagementId, DeliverableKinds.IndependentAuditorsReport, ct);
        if (reportBasis is null || !EqrDecisionMatchesReportBasis(concurrence, reportBasis) || concurrence.ReviewedFactsDigest != expected)
          blockers.Add("The EQR concurrence was not recorded against the exact report and current completion basis; re-review the current evidence.");
      }
    }
    var release = await db.Releases.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
      db.ReleaseCandidates.Any(c => c.Id == x.ReleaseCandidateId && c.FirmId == actor.FirmId && c.TargetKind == ReleaseTargetKinds.FinancialPackage))
      .OrderByDescending(x => x.ReleasedAt).FirstOrDefaultAsync(ct);
    FinancialPackageArtifact? artifact = null;
    FinancialStatementComposition? composition = null;
    FinancialPackageArtifact? statementWord = null;
    FinancialPackageArtifact? statementExcel = null;
    if (release is null) blockers.Add("Release the reviewed financial package through its existing approval and checkpoint workflow first.");
    else
    {
      var package = await db.FinancialPackages.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == release.PackageId && x.EngagementId == engagementId && x.ClientId == release.ClientId, ct);
      var accounting = db as IClientAccountingDbContext;
      if (package is not null && accounting is not null)
      {
        var reviewed = await FinancialPackageReviewService.RequireCurrentAsync(accounting, actor, package.Id, true, ct);
        if (!reviewed.Succeeded) blockers.Add("The released financial package's management, accounting and Partner reviews are no longer current.");
      }
      if (release.PinnedCompositionId is Guid compositionId && release.PinnedCompositionManifestDigest is { Length: 64 } compositionDigest &&
          package is not null && package.Revision == release.PackageRevision && accounting is not null)
      {
        composition = await accounting.FinancialStatementCompositions.AsNoTracking().SingleOrDefaultAsync(x =>
          x.FirmId == actor.FirmId && x.ClientId == package.ClientId && x.EngagementId == engagementId &&
          x.FinancialPackageId == package.Id && x.Id == compositionId && x.ManifestDigest == compositionDigest, ct);
        var presentation = composition is null ? null : await accounting.FinancialStatementPresentationRevisions.AsNoTracking().SingleOrDefaultAsync(x =>
          x.FirmId == actor.FirmId && x.ClientId == package.ClientId && x.EngagementId == engagementId &&
          x.FinancialPackageId == package.Id && x.Id == composition.PresentationRevisionId, ct);
        if (composition is null || presentation is null || composition.PdfArtifactId != release.PinnedArtifactId ||
            composition.PdfSha256Hex != release.PinnedArtifactSha256Hex ||
            presentation.Status is not (FinancialStatementPresentationRevisionStatuses.Candidate or FinancialStatementPresentationRevisionStatuses.Approved) ||
            presentation.PackageCalculationHash != package.CalculationHash || presentation.PackageGeneration != package.Generation ||
            !await FinancialStatementService.PresentationSourceIsCurrentAsync(accounting, presentation, ct) ||
            !await FinancialPackageReviewService.CompositionArtifactsAreIntactAsync(accounting, package, presentation, composition, ct))
        {
          blockers.Add("The release's exact statement composition is missing, stale or fails its PDF, Word and Excel integrity check.");
          composition = null;
        }
        else
        {
          var wordId = composition.WordArtifactId;
          var excelId = composition.ExcelArtifactId;
          var formats = await accounting.FinancialPackageArtifacts.AsNoTracking().Where(x =>
            x.FirmId == actor.FirmId && x.ClientId == package.ClientId && x.EngagementId == engagementId &&
            x.FinancialPackageId == package.Id && (x.Id == wordId || x.Id == excelId)).ToListAsync(ct);
          statementWord = formats.SingleOrDefault(x => x.Id == wordId);
          statementExcel = formats.SingleOrDefault(x => x.Id == excelId);
        }
      }
      else
        blockers.Add("The financial-package release has no pinned statement composition; a legacy PDF cannot substitute for the selected PDF, Word and Excel set.");

      // Use only the PDF artifact selected by the release's immutable composition. Never resolve a legacy PDF by package revision.
      if (composition is not null && release.PinnedArtifactId is Guid pinnedArtifactId && package is not null && package.Revision == release.PackageRevision)
        artifact = await db.FinancialPackageArtifacts.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == pinnedArtifactId &&
          x.FinancialPackageId == package.Id && x.EngagementId == engagementId && x.ClientId == package.ClientId &&
          x.PackageRevision == package.Revision && x.PackageGeneration == package.Generation && x.PackageHash == package.CalculationHash &&
          x.ArtifactVersion == release.PinnedArtifactVersion && x.ArtifactSha256Hex == release.PinnedArtifactSha256Hex &&
          x.Id == composition.PdfArtifactId, ct);
      if (artifact is null || artifact.ArtifactBytes.Length == 0 || statementWord is null || statementExcel is null)
        blockers.Add("The release does not pin the complete, available composition artifact set; issue a new composition and release after review.");
    }
    var agreements = await db.EngagementFeeAgreements.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId).Take(2).ToListAsync(ct);
    Invoice? invoice = null;
    if (agreements.Count == 1)
    {
      var agreementId = agreements[0].Id;
      var advancePaid = await FeeAgreementService.AdvanceCurrentlyPaidAsync(db, actor.FirmId, agreementId, ct);
      var milestone = await db.FeeMilestones.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.AgreementId == agreementId && x.Kind == FeeMilestoneKinds.Balance, ct);
      if (advancePaid && milestone?.InvoiceId is { } invoiceId)
      {
        var account = await db.BillingAccounts.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.PracticeClientId == agreements[0].PracticeClientId && x.Currency == agreements[0].Currency, ct);
        invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == invoiceId &&
          (x.Status == BillingStates.InvoicePosted || x.Status == BillingStates.InvoiceSent) && x.PostedAt != null && x.Total == milestone.Amount &&
          account != null && x.BillingAccountId == account.Id && x.Currency == agreements[0].Currency, ct);
      }
    }
    if (invoice is null) blockers.Add("Finance must issue, review and post the final balance invoice for the linked 50/50 agreement; the advance must be paid.");
    if (await db.EngagementFileFreezes.AnyAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.State == "FROZEN", ct)) blockers.Add("The engagement is frozen; an approved amendment is required.");

    AuditDeliverable? report = null;
    AuditDeliverable? management = null;
    SignedRepresentationLetter? scan = null;
    if (includeContent)
    {
      Guid[] selectedDeliverableIds = new[] { reportMeta?.Id, managementMeta?.Id, letterMeta?.Id }
        .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
      var selectedDeliverables = selectedDeliverableIds.Length == 0
        ? new Dictionary<Guid, AuditDeliverable>()
        : await db.AuditDeliverables.AsNoTracking()
          .Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId && selectedDeliverableIds.Contains(x.Id))
          .ToDictionaryAsync(x => x.Id, ct);
      report = reportMeta is not null ? selectedDeliverables.GetValueOrDefault(reportMeta.Id) : null;
      management = managementMeta is not null ? selectedDeliverables.GetValueOrDefault(managementMeta.Id) : null;
      var letter = letterMeta is not null ? selectedDeliverables.GetValueOrDefault(letterMeta.Id) : null;
      scan = scanId is { } selectedScanId
        ? await db.SignedRepresentationLetters.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == selectedScanId, ct)
        : null;
      if (report is not null && Hashing.Sha256Hex(report.Content) != report.ContentSha256 || management is not null && Hashing.Sha256Hex(management.Content) != management.ContentSha256 ||
          letter is not null && Hashing.Sha256Hex(letter.Content) != letter.ContentSha256 ||
          scan is not null && Hashing.Sha256Hex(scan.Content) != scan.ContentSha256)
        blockers.Add("Stored artifact integrity verification failed.");
    }
    if (artifact is not null && Hashing.Sha256Hex(artifact.ArtifactBytes) != artifact.ArtifactSha256Hex ||
        statementWord is not null && Hashing.Sha256Hex(statementWord.ArtifactBytes) != statementWord.ArtifactSha256Hex ||
        statementExcel is not null && Hashing.Sha256Hex(statementExcel.ArtifactBytes) != statementExcel.ArtifactSha256Hex)
      blockers.Add("Stored artifact integrity verification failed.");
    return new(blockers, report, management, scan, release, artifact, composition, statementWord, statementExcel, invoice);
  }

  public static async Task<CommandResult<BundleAssemblyState>> BundleStateAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var auth = await AuthorizeAsync(db, actor, engagementId, ReaderRoles, ct);
    if (!auth.Succeeded) return CommandResult<BundleAssemblyState>.Fail(auth.ErrorCode!, auth.Message!);
    var inputs = await BundleInputsAsync(db, actor, engagementId, includeContent: false, ct);
    var bundles = await db.CommercialDeliverableBundles.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId)
      .OrderByDescending(x => x.AssembledAt).Take(10).Select(x => new BundleView(x.Id, x.ContentSha256, x.AssembledAt)).ToListAsync(ct);
    // A grant may be revoked while the readiness inputs and bounded bundle list are being read.
    // Recheck after the final query so a completed read cannot return protected metadata on stale authority.
    auth = await AuthorizeAsync(db, actor, engagementId, ReaderRoles, ct);
    if (!auth.Succeeded) return CommandResult<BundleAssemblyState>.Fail(auth.ErrorCode!, auth.Message!);
    return CommandResult<BundleAssemblyState>.Ok(new(inputs.Blockers, bundles));
  }

  public static async Task<CommandResult<CommercialDeliverableBundle>> GetBundleAsync(IAuditSphereDbContext db, ActorContext actor, Guid bundleId, CancellationToken ct = default)
  {
    var bundle = await db.CommercialDeliverableBundles.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == bundleId, ct);
    if (bundle is null) return CommandResult<CommercialDeliverableBundle>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var client = actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase);
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new(actor.FirmId, bundle.ClientId, bundle.EngagementId, client ? ["ClientUser"] : ReaderRoles, InternalOnly: !client), ct);
    return auth.Succeeded ? CommandResult<CommercialDeliverableBundle>.Ok(bundle) : CommandResult<CommercialDeliverableBundle>.Fail(auth.ErrorCode!, auth.Message!);
  }

  public static Task<IReadOnlyList<ClientBundleView>> ClientBundlesAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
    => ClientBundlesAsync(db, actor, MaxClientPortalBundles + 1, engagementId, ct);

  internal static async Task<IReadOnlyList<ClientBundleView>> ClientBundlesAsync(IAuditSphereDbContext db, ActorContext actor, int maxItems, Guid engagementId,
    CancellationToken ct = default)
  {
    if (maxItems < 1 || maxItems > MaxClientPortalBundles + 1) throw new ArgumentOutOfRangeException(nameof(maxItems));
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == engagementId, ct);
    if (engagement is null || !(await AuthorizationDecision.AuthorizeAsync(db, actor, new(actor.FirmId, engagement.PracticeClientId, engagementId, ["ClientUser"]), ct)).Succeeded) return [];
    var bundles = await db.CommercialDeliverableBundles.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.ClientId == engagement.PracticeClientId && x.EngagementId == engagementId)
      .OrderByDescending(x => x.AssembledAt).ThenByDescending(x => x.Id).Take(maxItems)
      .Select(x => new { x.Id, x.ContentSha256, x.ManifestSha256, x.AssembledAt }).ToListAsync(ct);
    var bundleIds = bundles.Select(x => x.Id).ToArray();
    var acknowledgements = await db.ClientBundleAcknowledgements.AsNoTracking().Where(x =>
      x.FirmId == actor.FirmId && x.AcknowledgedByUserId == actor.UserId && bundleIds.Contains(x.BundleId))
      .ToDictionaryAsync(x => x.BundleId, x => x.AcknowledgedAt, ct);
    return bundles.Select(x => new ClientBundleView(x.Id, x.ContentSha256, x.AssembledAt, x.ManifestSha256,
      acknowledgements.TryGetValue(x.Id, out var acknowledgedAt) ? acknowledgedAt : null)).ToArray();
  }

  private static byte[] JoinPdfs(byte[] first, byte[] second)
  {
    using var result = new PdfSharp.Pdf.PdfDocument();
    foreach (var bytes in new[] { first, second })
    {
      using var stream = new MemoryStream(bytes);
      using var source = PdfSharp.Pdf.IO.PdfReader.Open(stream, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
      for (var i = 0; i < source.PageCount; i++) result.AddPage(source.Pages[i]);
    }
    using var output = new MemoryStream(); result.Save(output, closeStream: false); return output.ToArray();
  }
}
