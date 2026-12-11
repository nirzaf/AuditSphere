using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuditSphereOps.Domain.Tests;

/// <summary>STE v2.1 §4.1.5 / mandatory control C-02: every activation requires the paid 50% advance.</summary>
public sealed class EngagementActivationAdvanceGateTests
{
  [Fact]
  public async Task SeparateExactLetterAcceptanceIsRequiredAlongsideOfferAcceptanceAndAdvance()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    var decisionId = await EngagementActivationReviewSeed.PopulateAsync(db, f, includeLetterTerms: false);
    var partner = PbcSeed.Actor(f.Staff, "Partner");

    var blocked = (await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId)).Value!;
    Assert.False(blocked.Eligible);
    Assert.Contains(blocked.Blockers, x => x.Code == "engagement-terms.not-accepted");
    Assert.Equal(ErrorCodes.GateBlocked,
      (await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).ErrorCode);
    Assert.Empty(await db.EngagementActivations.ToListAsync());

    var evidence = await EngagementActivationReviewSeed.SeedCurrentLetterTermsAsync(db, f, decisionId);
    var ready = (await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId)).Value!;
    Assert.Equal("ACCEPTED", ready.LetterTerms?.Status);
    Assert.Equal(evidence.AcceptanceId, ready.LetterTerms?.AcceptanceEvidenceId);
    Assert.True(ready.Eligible, string.Join("; ", ready.Blockers.Select(x => x.Message)));
    var proposal = await db.Proposals.AsNoTracking().SingleAsync(x => x.FirmId == f.FirmId && x.PracticeClientId == f.ClientId);
    var acceptedTerms = await db.EngagementLetterAcceptanceEvidence.AsNoTracking()
      .SingleAsync(x => x.FirmId == f.FirmId && x.CommercialDocumentId == evidence.DocumentId);
    var dispatchReplay = await EngagementLetterTermsService.RecordDispatchAsync(db, partner, proposal.Id,
      evidence.DocumentId, acceptedTerms.LetterSha256, ProposalResponseChannels.Email,
      "Synthetic dispatch source evidence", reviewed: true);
    Assert.True(dispatchReplay.Succeeded, dispatchReplay.Message);
    Assert.Equal(evidence.DispatchId, dispatchReplay.Value);
    var conflictingDispatchReplay = await EngagementLetterTermsService.RecordDispatchAsync(db, partner, proposal.Id,
      evidence.DocumentId, acceptedTerms.LetterSha256, ProposalResponseChannels.Email,
      "Different dispatch source evidence", reviewed: true);
    Assert.False(conflictingDispatchReplay.Succeeded);
    Assert.Equal(ErrorCodes.IdempotencyConflict, conflictingDispatchReplay.ErrorCode);
    var replay = await EngagementLetterTermsService.RecordAcceptanceAsync(db, partner, proposal.Id, evidence.DocumentId,
      new(evidence.DispatchId, acceptedTerms.LetterSha256, acceptedTerms.Channel, acceptedTerms.EvidenceReference,
        acceptedTerms.AcceptedAt, Reviewed: true));
    Assert.True(replay.Succeeded, replay.Message);
    Assert.Equal(evidence.AcceptanceId, replay.Value);
    var conflictingReplay = await EngagementLetterTermsService.RecordAcceptanceAsync(db, partner, proposal.Id, evidence.DocumentId,
      new(evidence.DispatchId, acceptedTerms.LetterSha256, acceptedTerms.Channel, "different acceptance evidence",
        acceptedTerms.AcceptedAt, Reviewed: true));
    Assert.False(conflictingReplay.Succeeded);
    Assert.Equal(ErrorCodes.IdempotencyConflict, conflictingReplay.ErrorCode);
    Assert.True((await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).Succeeded);
  }

  [Fact]
  public async Task SignedLetterAcceptanceRequiresExactUploadedPdfAndHumanPartnerVerification()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    var decisionId = await EngagementActivationReviewSeed.PopulateAsync(db, f, includeLetterTerms: false);
    var evidence = await EngagementActivationReviewSeed.SeedCurrentLetterTermsAsync(db, f, decisionId,
      ProposalResponseChannels.SignedLetter);
    var partner = PbcSeed.Actor(f.Staff, "Partner");
    var proposal = await db.Proposals.AsNoTracking().SingleAsync(x => x.FirmId == f.FirmId && x.PracticeClientId == f.ClientId);
    var document = await db.CommercialDocuments.AsNoTracking().SingleAsync(x => x.FirmId == f.FirmId && x.Id == evidence.DocumentId);

    Assert.False(await EngagementLetterTermsService.HasCurrentAcceptanceAsync(db, f.FirmId, proposal.Id, decisionId));
    var pending = await EngagementLetterTermsService.WorkspaceAsync(db, partner, proposal.Id);
    Assert.Equal("SIGNED_PDF_PENDING", pending.Status);
    Assert.Equal(evidence.AcceptanceId, pending.AcceptanceEvidenceId);
    Assert.True(pending.CanUploadSignedPdf);
    Assert.False(pending.CanVerifySignedPdf);

    var pdf = FinancialPackageOfficeRenderer.Render(FinancialPackageArtifactVersions.Pdf,
      "Synthetic management-signed engagement letter for exact-evidence verification.").ArtifactBytes;
    var reviewer = PbcSeed.Actor(f.Reviewer, "Reviewer");
    var deniedUpload = await EngagementLetterTermsService.UploadSignedAcceptancePdfAsync(db, reviewer, proposal.Id,
      document.Id, evidence.AcceptanceId, document.Sha256Hex, "management-signed-terms.pdf", pdf);
    Assert.False(deniedUpload.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, deniedUpload.ErrorCode);

    var uploaded = await EngagementLetterTermsService.UploadSignedAcceptancePdfAsync(db, partner, proposal.Id,
      document.Id, evidence.AcceptanceId, document.Sha256Hex, "management-signed-terms.pdf", pdf);
    Assert.True(uploaded.Succeeded, uploaded.Message);
    var uploadReplay = await EngagementLetterTermsService.UploadSignedAcceptancePdfAsync(db, partner, proposal.Id,
      document.Id, evidence.AcceptanceId, document.Sha256Hex, "management-signed-terms.pdf", pdf);
    Assert.Equal(uploaded.Value, uploadReplay.Value);
    Assert.False(await EngagementLetterTermsService.HasCurrentAcceptanceAsync(db, f.FirmId, proposal.Id, decisionId));

    var candidateWorkspace = await EngagementLetterTermsService.WorkspaceAsync(db, partner, proposal.Id);
    Assert.True(candidateWorkspace.CanVerifySignedPdf);
    var candidate = Assert.Single(candidateWorkspace.SignedPdfEvidence!);
    Assert.Equal(Hashing.Sha256Hex(pdf), candidate.Sha256);
    var download = await EngagementLetterTermsService.GetSignedAcceptancePdfAsync(db, partner, proposal.Id,
      document.Id, evidence.AcceptanceId, uploaded.Value!);
    Assert.True(download.Succeeded, download.Message);
    Assert.Equal(pdf, download.Value!.Content);
    Assert.Equal(Hashing.Sha256Hex(download.Value.Content), download.Value.Sha256);

    var wrongDigest = await EngagementLetterTermsService.VerifySignedAcceptancePdfAsync(db, partner, proposal.Id,
      document.Id, evidence.AcceptanceId, uploaded.Value!, document.Sha256Hex, new string('f', 64),
      "Reviewed the wrong digest", reviewed: true);
    Assert.False(wrongDigest.Succeeded);
    Assert.Equal(ErrorCodes.GenerationStale, wrongDigest.ErrorCode);
    var verified = await EngagementLetterTermsService.VerifySignedAcceptancePdfAsync(db, partner, proposal.Id,
      document.Id, evidence.AcceptanceId, uploaded.Value!, document.Sha256Hex, candidate.Sha256,
      "Compared signatory, complete signed terms and the exact retained PDF.", reviewed: true);
    Assert.True(verified.Succeeded, verified.Message);
    var replay = await EngagementLetterTermsService.VerifySignedAcceptancePdfAsync(db, partner, proposal.Id,
      document.Id, evidence.AcceptanceId, uploaded.Value!, document.Sha256Hex, candidate.Sha256,
      "Compared signatory, complete signed terms and the exact retained PDF.", reviewed: true);
    Assert.Equal(verified.Value, replay.Value);
    Assert.True(await EngagementLetterTermsService.HasCurrentAcceptanceAsync(db, f.FirmId, proposal.Id, decisionId));
    var accepted = await EngagementLetterTermsService.WorkspaceAsync(db, partner, proposal.Id);
    Assert.Equal("ACCEPTED", accepted.Status);
    var verifiedPdf = Assert.Single(accepted.SignedPdfEvidence!);
    Assert.Equal(partner.UserId, verifiedPdf.VerifiedByUserId);
    Assert.NotNull(verifiedPdf.VerifiedAt);

    await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
      $"UPDATE engagement_letter_signed_pdf_evidence SET file_name = 'tampered.pdf' WHERE id = {uploaded.Value}"));
    await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
      $"DELETE FROM engagement_letter_signed_pdf_verifications WHERE id = {verified.Value}"));
  }

  [Fact]
  public async Task MultipleLinkedAgreementsRefuseActivationWithoutChangingEngagement()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    await EngagementActivationReviewSeed.PopulateAsync(db, f, FeeMilestoneStates.Paid);
    EngagementActivationReviewSeed.LinkFeeAgreement(db, f.FirmId, f.ClientId, f.EngagementId,
      f.Staff.Id, FeeMilestoneStates.Paid);
    await db.SaveChangesAsync();
    var partner = PbcSeed.Actor(f.Staff, "Partner");
    var current = await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == f.EngagementId);
    var resolved = await DualKeyEvidence.ResolveEngagementProposalAsync(db, f.FirmId, f.EngagementId,
      f.ClientId, current.ServiceRoute, current.PeriodStart, current.PeriodEnd, default);
    Assert.Null(resolved);

    var state = await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId);
    Assert.True(state.Succeeded, state.Message);
    Assert.False(state.Value!.Eligible);
    Assert.Contains(state.Value.Blockers, b => b.Code == "commercial.not-current");
    Assert.Contains(state.Value.Blockers, b => b.Code == "advance.multiple-agreements");
    var result = await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId);
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.GateBlocked, result.ErrorCode);
    Assert.Empty(await db.EngagementActivations.ToListAsync());
    var engagement = await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == f.EngagementId);
    Assert.Equal("Draft", engagement.Status);
    Assert.True(engagement.ProfessionalWorkBlocked);
  }

  [Fact]
  public async Task LinkingASecondAgreementIsRefusedAndExactLinkReplaySucceeds()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    await EngagementActivationReviewSeed.PopulateAsync(db, f, FeeMilestoneStates.Paid);
    var originalId = await db.EngagementFeeAgreements.Where(x => x.EngagementId == f.EngagementId)
      .Select(x => x.Id).SingleAsync();
    EngagementActivationReviewSeed.LinkFeeAgreement(db, f.FirmId, f.ClientId, f.EngagementId,
      f.Staff.Id, FeeMilestoneStates.Planned);
    var second = db.EngagementFeeAgreements.Local.Single(x => x.Id != originalId);
    second.EngagementId = null;
    await db.SaveChangesAsync();
    var admin = PbcSeed.Actor(f.Admin, "Administrator");
    Assert.True((await FeeAgreementService.LinkEngagementAsync(db, admin, originalId, f.EngagementId)).Succeeded);
    var attempt = await FeeAgreementService.LinkEngagementAsync(db, admin, second.Id, f.EngagementId);
    Assert.False(attempt.Succeeded);
    Assert.Equal(ErrorCodes.GateBlocked, attempt.ErrorCode);
    Assert.Equal(originalId, await db.EngagementFeeAgreements.AsNoTracking()
      .Where(x => x.EngagementId == f.EngagementId).Select(x => x.Id).SingleAsync());
  }

  [Fact]
  public async Task ConcurrentAgreementLinksLeaveOnlyOneLinked()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using (var setup = new AuditSphereDbContext(pg.Options))
    {
      await EngagementActivationReviewSeed.PopulateAsync(setup, f, advanceState: null);
      EngagementActivationReviewSeed.LinkFeeAgreement(setup, f.FirmId, f.ClientId, f.EngagementId,
        f.Staff.Id, FeeMilestoneStates.Planned);
      EngagementActivationReviewSeed.LinkFeeAgreement(setup, f.FirmId, f.ClientId, f.EngagementId,
        f.Staff.Id, FeeMilestoneStates.Planned);
      foreach (var agreement in setup.EngagementFeeAgreements.Local) agreement.EngagementId = null;
      await setup.SaveChangesAsync();
    }
    await using var read = new AuditSphereDbContext(pg.Options);
    var ids = await read.EngagementFeeAgreements.AsNoTracking().Where(x => x.FirmId == f.FirmId)
      .Select(x => x.Id).ToArrayAsync();
    Assert.Equal(2, ids.Length);
    await using var first = new AuditSphereDbContext(pg.Options);
    await using var second = new AuditSphereDbContext(pg.Options);
    var actor = PbcSeed.Actor(f.Admin, "Administrator");
    var results = await Task.WhenAll(FeeAgreementService.LinkEngagementAsync(first, actor, ids[0], f.EngagementId),
      FeeAgreementService.LinkEngagementAsync(second, actor, ids[1], f.EngagementId));
    Assert.Single(results, x => x.Succeeded);
    Assert.Equal(ErrorCodes.GateBlocked, Assert.Single(results, x => !x.Succeeded).ErrorCode);
    Assert.Equal(1, await read.EngagementFeeAgreements.CountAsync(x => x.FirmId == f.FirmId && x.EngagementId == f.EngagementId));
  }

  [Fact]
  public async Task ActivationWithoutLinkedFeeAgreementIsBlocked()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    await EngagementActivationReviewSeed.PopulateAsync(db, f, advanceState: null);
    var partner = PbcSeed.Actor(f.Staff, "Partner");

    var state = (await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId)).Value!;
    Assert.False(state.Eligible);
    Assert.Contains(state.Blockers, x => x.Code == "advance.fee-agreement-missing");
    Assert.Contains(state.Blockers, x => x.Code == "commercial.not-current");
    Assert.Null(state.Commercial);
    Assert.Equal(ErrorCodes.GateBlocked, (await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).ErrorCode);
    var request = new EngagementActivationRequest(Guid.NewGuid(), state.ReviewBasis);
    Assert.False((await EngagementActivationWorkspace.PreviewAsync(db, partner, f.EngagementId, request)).Succeeded);
    Assert.Empty(await db.EngagementActivations.ToListAsync());
  }

  [Fact]
  public async Task LinkedAgreementMustHavePaidAdvanceBeforeActivation()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    await EngagementActivationReviewSeed.PopulateAsync(db, f, FeeMilestoneStates.Planned);
    var partner = PbcSeed.Actor(f.Staff, "Partner");

    var state = (await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId)).Value!;
    Assert.False(state.Eligible);
    Assert.Contains(state.Blockers, x => x.Code == "advance.unpaid");
    Assert.NotNull(state.Commercial);
    Assert.DoesNotContain(state.Blockers, x => x.Code == "commercial.not-current");
    Assert.Equal(ErrorCodes.GateBlocked, (await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).ErrorCode);
    Assert.Empty(await db.EngagementActivations.ToListAsync());
  }

  [Fact]
  public async Task TwentyThousandFeeRequiresFourThousandPlusSixThousandAllocated_NotAPaidMarker()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    // Deliberately inconsistent legacy marker: only a 4,000 receipt is applied.
    // The 20,000 agreement requires a fully allocated 10,000 advance.
    await EngagementActivationReviewSeed.PopulateAsync(db, f, FeeMilestoneStates.Paid, allocatedAdvance: 4000m);
    db.RoleGrants.Add(PbcSeed.Grant(f.FirmId, f.Admin, "FinanceManager", f.ClientId));
    await db.SaveChangesAsync();
    var partner = PbcSeed.Actor(f.Staff, "Partner");
    var state = await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId);
    Assert.True(state.Succeeded, state.Message);
    Assert.False(state.Value!.Eligible);
    Assert.Contains(state.Value.Blockers, x => x.Code == "advance.unpaid");
    Assert.Equal(ErrorCodes.GateBlocked, (await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).ErrorCode);
    Assert.Empty(await db.EngagementActivations.ToListAsync());

    var milestone = await db.FeeMilestones.AsNoTracking().SingleAsync(x => x.FirmId == f.FirmId);
    var finance = PbcSeed.Actor(f.Admin, "FinanceManager");
    var originalReceipt = await db.Receipts.AsNoTracking().SingleAsync(x => x.Id == milestone.ReceiptId!.Value);
    var secondReceipt = await BillingService.RecordReceiptAsync(db, finance,
      new(originalReceipt.BillingAccountId, 5999.99m, "SYNTHETIC-SECOND-ADVANCE", RequestId: Guid.CreateVersion7()));
    Assert.True(secondReceipt.Succeeded, secondReceipt.Message);
    var allocation = await BillingService.AllocateReceiptCommandAsync(db, finance,
      new(secondReceipt.Value, milestone.InvoiceId!.Value, 5999.99m, Guid.CreateVersion7()));
    Assert.True(allocation.Succeeded, allocation.Message);
    Assert.Equal(9999.99m, await BillingService.GetNetAppliedToInvoiceAsync(db, f.FirmId, milestone.InvoiceId.Value));
    var oneCentShort = await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId);
    Assert.True(oneCentShort.Succeeded, oneCentShort.Message);
    Assert.False(oneCentShort.Value!.Eligible);
    Assert.Contains(oneCentShort.Value.Blockers, x => x.Code == "advance.unpaid");
    Assert.Equal(ErrorCodes.GateBlocked,
      (await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).ErrorCode);
    Assert.Empty(await db.EngagementActivations.ToListAsync());
    var finalCentReceipt = await BillingService.RecordReceiptAsync(db, finance,
      new(originalReceipt.BillingAccountId, 0.01m, "SYNTHETIC-FINAL-ADVANCE-CENT", RequestId: Guid.CreateVersion7()));
    Assert.True(finalCentReceipt.Succeeded, finalCentReceipt.Message);
    var finalCent = await BillingService.AllocateReceiptCommandAsync(db, finance,
      new(finalCentReceipt.Value, milestone.InvoiceId.Value, 0.01m, Guid.CreateVersion7()));
    Assert.True(finalCent.Succeeded, finalCent.Message);
    Assert.Equal(10000m, await BillingService.GetNetAppliedToInvoiceAsync(db, f.FirmId, milestone.InvoiceId.Value));
    var ready = await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId);
    Assert.True(ready.Succeeded, ready.Message);
    Assert.True(ready.Value!.Eligible);
    Assert.True((await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).Succeeded);
    Assert.Single(await db.EngagementActivations.ToListAsync());
  }

  [Fact]
  public async Task PaidAdvanceAllowsActivationAfterTheRemainingReviewGatesPass()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    await EngagementActivationReviewSeed.PopulateAsync(db, f, FeeMilestoneStates.Paid);
    var partner = PbcSeed.Actor(f.Staff, "Partner");

    var state = (await EngagementActivationWorkspace.StateAsync(db, partner, f.EngagementId)).Value!;
    Assert.True(state.Eligible);
    Assert.NotNull(state.Commercial);
    Assert.True((await EngagementLifecycleService.ActivateAsync(db, partner, f.EngagementId)).Succeeded);
    Assert.Single(await db.EngagementActivations.ToListAsync());
  }
}
