using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Completion;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
namespace AuditSphereOps.Domain.Tests;
internal static class EngagementActivationReviewSeed
{
  /// <param name="advanceState">
  /// STE 4.1.5 / C-02: the activation gate requires a linked fee agreement whose 50% advance is fully paid, so the
  /// default seeds a <c>PAID</c> advance. Pass another milestone state to model an unpaid advance, or <c>null</c> to
  /// leave the engagement with no linked fee agreement at all.
  /// </param>
  internal static async Task<Guid> PopulateAsync(AuditSphereDbContext db,PbcSeed.Fixture f,string? advanceState=FeeMilestoneStates.Paid,
    decimal allocatedAdvance=10000m,bool includeLetterTerms=true)
  {
    const long generation=9007199254740993;
    await db.Engagements.Where(e=>e.Id==f.EngagementId).ExecuteUpdateAsync(s=>s.SetProperty(e=>e.Status,"Draft")
      .SetProperty(e=>e.ProfessionalWorkBlocked,true).SetProperty(e=>e.Generation,generation).SetProperty(e=>e.ServiceRoute,"FinancialStatementAudit")
      .SetProperty(e=>e.ServiceProfileId,"Synthetic annual audit").SetProperty(e=>e.PeriodStart,"2026-01-01").SetProperty(e=>e.PeriodEnd,"2026-12-31"));
    await db.ClientSafetyStates.Where(c=>c.Id==f.ClientId).ExecuteUpdateAsync(s=>s.SetProperty(c=>c.InputGeneration,generation));
    db.RoleGrants.Add(PbcSeed.Grant(f.FirmId,f.Staff,"Partner",f.ClientId,f.EngagementId));
    db.RoleGrants.Add(PbcSeed.Grant(f.FirmId,f.Staff,"Partner"));
    var id=Guid.NewGuid();db.AcceptanceDecisions.Add(new(){Id=id,FirmId=f.FirmId,PracticeClientId=f.ClientId,ServiceRoute="FinancialStatementAudit",
      Decision="Accepted",Path=AcceptancePaths.NewClient,Generation=generation,Rationale="Synthetic owner-approved test evidence",
      EvaluationTemplateVersion="synthetic.v1",EvaluationSnapshotDigest=new string('a',64),DecidedByUserId=f.Staff.Id,DecidedAt=DateTimeOffset.Parse("2026-10-01T12:00:00Z")});
    if(advanceState is not null) LinkFeeAgreement(db,f.FirmId,f.ClientId,f.EngagementId,f.Staff.Id,advanceState,allocatedAdvance:allocatedAdvance);
    await db.SaveChangesAsync();
    if(includeLetterTerms && advanceState is not null) await SeedCurrentLetterTermsAsync(db,f,id);
    return id;
  }

  internal static async Task<(Guid DocumentId,Guid DispatchId,Guid AcceptanceId)> SeedCurrentLetterTermsAsync(
    AuditSphereDbContext db,PbcSeed.Fixture f,Guid decisionId,string responseChannel=ProposalResponseChannels.Email,
    Guid? proposalId=null)
  {
    var proposal=await db.Proposals.AsNoTracking().SingleAsync(x=>x.FirmId==f.FirmId&&x.PracticeClientId==f.ClientId&&
      (!proposalId.HasValue||x.Id==proposalId.Value));
    var quotation=await db.QuotationVersions.AsNoTracking().SingleAsync(x=>x.FirmId==f.FirmId&&x.ProposalId==proposal.Id);
    var letterEvidence=await CommercialAcceptanceTestSupport.EnsureSignedLetterSpecimensAsync(db,f.FirmId,f.Staff.Id);
    var bytes=System.Text.Encoding.UTF8.GetBytes("Synthetic exact engagement terms, test evidence only.");
    var document=new CommercialDocument{Id=Guid.CreateVersion7(),FirmId=f.FirmId,ProposalId=proposal.Id,
      QuotationVersionId=quotation.Id,AcceptanceDecisionId=decisionId,
      SignatureSpecimenId=letterEvidence.SignatureSpecimenId,FirmSealSpecimenId=letterEvidence.FirmSealSpecimenId,
      CommercialAcceptedAt=proposal.ResponseAt??throw new InvalidOperationException("The activation fixture requires recorded commercial acceptance."),
      Kind=CommercialDocumentKinds.EngagementLetter,
      TemplateVersion="synthetic-letter-v1",ProfileVersion=1,FileName="synthetic-engagement-letter.docx",
      ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document",Bytes=bytes,
      Sha256Hex=Hashing.Sha256Hex(bytes),CreatedByUserId=letterEvidence.PartnerUserId,CreatedAt=DateTimeOffset.UtcNow};
    db.CommercialDocuments.Add(document);
    var hasPrimaryCommercialRoute=await db.ClientContactRoutings.AsNoTracking().AnyAsync(r=>
      r.FirmId==f.FirmId&&r.PracticeClientId==f.ClientId&&r.Purpose==CorrespondencePurposes.Commercial&&
      r.IsPrimaryForPurpose&&db.ClientContacts.Any(c=>c.FirmId==r.FirmId&&c.Id==r.ClientContactId&&c.IsActive));
    if(!hasPrimaryCommercialRoute)
    {
      var contact=new ClientContact{Id=Guid.CreateVersion7(),FirmId=f.FirmId,PracticeClientId=f.ClientId,
        FullName="Synthetic authorized signatory",Email="signatory@example.test",Role="Director",
        SignatoryAuthority="DIRECTOR",Primary=true,IsActive=true};
      db.ClientContacts.Add(contact);
      db.ClientContactRoutings.Add(new ClientContactRouting{Id=Guid.CreateVersion7(),FirmId=f.FirmId,
        PracticeClientId=f.ClientId,ClientContactId=contact.Id,Purpose=CorrespondencePurposes.Commercial,
        IsPrimaryForPurpose=true,CreatedByUserId=f.Staff.Id,CreatedAt=DateTimeOffset.UtcNow});
    }
    await db.SaveChangesAsync();
    var partner=PbcSeed.Actor(f.Staff,"Partner");
    var authorized=await EngagementLetterTermsService.RecordAuthorizationAsync(db,partner,proposal.Id,
      new(document.Id,document.Sha256Hex,Reviewed:true));
    Assert.True(authorized.Succeeded,authorized.Message);
    var dispatched=await EngagementLetterTermsService.RecordDispatchAsync(db,partner,proposal.Id,document.Id,
      document.Sha256Hex,ProposalResponseChannels.Email,"Synthetic dispatch source evidence",reviewed:true);
    Assert.True(dispatched.Succeeded,dispatched.Message);
    var acceptedAtTicks = DateTimeOffset.UtcNow.UtcTicks;
    var acceptedAt = new DateTimeOffset(acceptedAtTicks - acceptedAtTicks % 10 + 7, TimeSpan.Zero);
    var accepted=await EngagementLetterTermsService.RecordAcceptanceAsync(db,partner,proposal.Id,document.Id,
      new(dispatched.Value!,document.Sha256Hex,responseChannel,"Synthetic signed terms acceptance",
        acceptedAt,Reviewed:true));
    Assert.True(accepted.Succeeded,accepted.Message);
    return(document.Id,dispatched.Value!,accepted.Value!);
  }

  /// <summary>
  /// Stages the linked commercial chain the STE 4.1.5 / C-02 advance gate requires: lead → opportunity → accepted
  /// proposal → fee agreement → advance milestone. Rows are staged only, so the caller owns SaveChanges.
  /// </summary>
  internal static (Guid ProposalId,Guid AgreementId,Guid AdvanceMilestoneId) LinkFeeAgreement(
    AuditSphereDbContext db,Guid firmId,Guid clientId,Guid? engagementId,Guid userId,
    string advanceState,string serviceRoute="FinancialStatementAudit",decimal allocatedAdvance=10000m)
  {
    var leadId=Guid.NewGuid();
    db.Leads.Add(new Lead{Id=leadId,FirmId=firmId,Name="Synthetic lead",Source=LeadChannels.Email,Status=CrmStates.LeadQualified,
      CreatedAt=DateTimeOffset.UtcNow});
    var opportunityId=Guid.NewGuid();
    db.Opportunities.Add(new Opportunity{Id=opportunityId,FirmId=firmId,LeadId=leadId,PracticeClientId=clientId,
      ServiceRoute=serviceRoute,EntityScope="Synthetic entity",PeriodStart="2026-01-01",PeriodEnd="2026-12-31",
      ExpectedFee=20000m,Currency="QAR",Stage=CrmStates.OpportunityWon,CreatedAt=DateTimeOffset.UtcNow});
    var proposalId=Guid.NewGuid();
    var now=DateTimeOffset.UtcNow;
    var offerBytes=System.Text.Encoding.UTF8.GetBytes("Synthetic approved offer for activation fixture.");
    var offerHash=Hashing.Sha256Hex(offerBytes);
    var quotationId=Guid.NewGuid();
    var dispatchId=Guid.NewGuid();
    var documentId=Guid.NewGuid();
    db.Proposals.Add(new Proposal{Id=proposalId,FirmId=firmId,OpportunityId=opportunityId,PracticeClientId=clientId,Revision=1,
      Status=CrmStates.ProposalAccepted,ServiceProfileId="Synthetic annual audit",Scope="Synthetic engagement scope",
      Deliverables="Synthetic engagement deliverables",PeriodStart="2026-01-01",PeriodEnd="2026-12-31",Fee=20000m,Currency="QAR",
      SentAt=now,SentOfferSha256=offerHash,ResponseAt=now,ResponseOfferSha256=offerHash,RespondentName="Synthetic owner",
      RespondentEmail="owner@example.test",ResponseEvidenceReference="Synthetic signed acceptance",ResponseChannel=ProposalResponseChannels.Email,
      CreatedAt=now});
    db.QuotationVersions.Add(new QuotationVersion{Id=quotationId,FirmId=firmId,ProposalId=proposalId,Revision=1,Currency="QAR",
      LinesJson="[]",ComplexityFactor=1m,BaseAmount=20000m,Fee=20000m,InputHash=new string('a',64),Status=QuotationStates.Approved,
      RequiredApprovalsJson="[]",CreatedByUserId=userId,CreatedAt=now,ApprovedAt=now});
    db.CommercialDocuments.Add(new CommercialDocument{Id=documentId,FirmId=firmId,ProposalId=proposalId,QuotationVersionId=quotationId,
      Kind=CommercialDocumentKinds.Quotation,TemplateVersion="synthetic-quotation-v1",ProfileVersion=1,FileName="synthetic-offer.docx",
      ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document",Bytes=offerBytes,Sha256Hex=offerHash,
      CreatedByUserId=userId,CreatedAt=now});
    db.CommercialNotifications.Add(new CommercialNotification{Id=dispatchId,FirmId=firmId,Kind=CommercialNotificationKinds.Proposal,
      ProposalId=proposalId,PracticeClientId=clientId,QuotationVersionId=quotationId,DocumentId=documentId,OfferSha256=offerHash,
      RecipientAuthorityBasis=ProposalRecipientAuthorityBases.ProspectPrimaryContact,Recipient="owner@example.test",
      Subject="Synthetic approved audit offer",Body="Synthetic offer dispatch for activation test.",CreatedAt=now});
    db.ProposalResponseRecords.Add(new ProposalResponseRecord{Id=Guid.NewGuid(),FirmId=firmId,ProposalId=proposalId,
      CommercialNotificationId=dispatchId,Decision=CrmStates.ProposalAccepted,OfferSha256=offerHash,DispatchRecipient="owner@example.test",
      AuthorityBasis=ProposalRecipientAuthorityBases.ProspectPrimaryContact,RespondentName="Synthetic owner",RespondentEmail="owner@example.test",
      EvidenceReference="Synthetic signed acceptance",Channel=ProposalResponseChannels.Email,RecordedByUserId=userId,RecordedAt=now});
    var agreementId=Guid.NewGuid();
    db.EngagementFeeAgreements.Add(new EngagementFeeAgreement{Id=agreementId,FirmId=firmId,ProposalId=proposalId,
      QuotationVersionId=quotationId,PracticeClientId=clientId,EngagementId=engagementId,Currency="QAR",AgreedFee=20000m,
      AdvancePercent=50m,CreatedByUserId=userId,CreatedAt=now});
    var milestone = new FeeMilestone{Id=Guid.CreateVersion7(),FirmId=firmId,AgreementId=agreementId,
      Kind=FeeMilestoneKinds.Advance,Amount=10000m,State=advanceState,
      InvoiceId=advanceState==FeeMilestoneStates.Planned?null:Guid.CreateVersion7(),
      ReceiptId=advanceState==FeeMilestoneStates.Paid?Guid.CreateVersion7():null,
      PaidAt=advanceState==FeeMilestoneStates.Paid?now:null,CreatedAt=now};
    db.FeeMilestones.Add(milestone);
    if (milestone.InvoiceId is { } invoiceId)
    {
      // These are accepted synthetic financial inputs for activation tests, not a
      // substitute for the separate invoice posting/receipt workflow acceptance.
      var account = db.BillingAccounts.Local.FirstOrDefault(x => x.FirmId == firmId && x.PracticeClientId == clientId && x.Currency == "QAR")
        ?? db.BillingAccounts.SingleOrDefault(x => x.FirmId == firmId && x.PracticeClientId == clientId && x.Currency == "QAR");
      if (account is null)
      {
        account = new BillingAccount { Id=Guid.CreateVersion7(),FirmId=firmId,PracticeClientId=clientId,Currency="QAR",CreatedAt=now };
        db.BillingAccounts.Add(account);
      }
      db.Invoices.Add(new Invoice { Id=invoiceId,FirmId=firmId,BillingAccountId=account.Id,
        InvoiceNumber="SYNTHETIC-ADV-"+agreementId.ToString("N"),Currency="QAR",Subtotal=10000m,Total=10000m,
        Status=BillingStates.InvoicePosted,CreatedByUserId=userId,PostedAt=now,CreatedAt=now });
      if (milestone.ReceiptId is { } receiptId)
      {
        db.Receipts.Add(new Receipt { Id=receiptId,FirmId=firmId,BillingAccountId=account.Id,Amount=allocatedAdvance > 0m ? allocatedAdvance : 10000m,Currency="QAR",
          Reference="SYNTHETIC-ADV-"+agreementId.ToString("N"),RecordedByUserId=userId,ReceivedAt=now });
        if (allocatedAdvance > 0m)
          db.ReceiptAllocations.Add(new ReceiptAllocation { Id=Guid.CreateVersion7(),FirmId=firmId,
            ReceiptId=receiptId,InvoiceId=invoiceId,Amount=allocatedAdvance,CreatedAt=now });
      }
    }
    return (proposalId, agreementId, milestone.Id);
  }
}
