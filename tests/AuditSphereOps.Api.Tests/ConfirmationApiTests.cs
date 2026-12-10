using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Domain.Tests;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AuditSphereOps.Api.Tests;
public sealed class ConfirmationApiTests
{
  [Fact]
  public async Task ReviewedLifecycle_RequiresObservedDispatch_IndependentCurrentEvidence_AndReviewedAlternative()
  {
    await using var pg=await OwnedPostgresDatabase.CreateAsync("API-CONFIRMATIONS-LIFECYCLE");var f=await PbcSeed.SeedAsync(pg);
    using var sf=Factory(pg,f.Staff);using var rf=Factory(pg,f.Reviewer);using var af=Factory(pg,f.Admin);
    using var staff=sf.CreateClient(new(){AllowAutoRedirect=false});using var reviewer=rf.CreateClient(new(){AllowAutoRedirect=false});using var admin=af.CreateClient(new(){AllowAutoRedirect=false});
    var sc=await SignIn(staff);var rc=await SignIn(reviewer);var ac=await SignIn(admin);var path=Path(f.EngagementId);
    var register=await Get(staff,path);Assert.Equal(0,register.GetProperty("items").GetArrayLength());
    var body=new{reviewed=true,reviewToken=register.GetProperty("createReviewToken").GetString(),areaCode="CASH_BANK",sourceRecordId="bank-001",bookedAmount="123456789.123456",currency="QAR",confirmationDate="2026-10-02",respondent="Synthetic bank",contactValidationSource="Approved contact register"};
    Assert.Equal(HttpStatusCode.Forbidden,(await staff.PostAsJsonAsync(path,body)).StatusCode);
    var unsupported=JsonSerializer.Deserialize<Dictionary<string,object?>>(JsonSerializer.Serialize(body))!;unsupported["bookedAmount"]="123456789.12345678";
    Assert.Equal(HttpStatusCode.BadRequest,(await Post(staff,path,sc,unsupported)).StatusCode);
    unsupported["bookedAmount"]="1.00000000000000000000000000001";Assert.Equal(HttpStatusCode.BadRequest,(await Post(staff,path,sc,unsupported)).StatusCode);
    using var created=await Post(staff,path,sc,body);Assert.Equal(HttpStatusCode.OK,created.StatusCode);var json=await Json(created);var id=json.GetProperty("value").GetProperty("confirmationCaseId").GetGuid();
    Assert.Equal(HttpStatusCode.Conflict,(await Post(staff,path,sc,body)).StatusCode);
    var detail=await Get(staff,path+"/"+id);Assert.Equal("NOT_DISPATCHED",detail.GetProperty("case").GetProperty("monitoring").GetString());Assert.Equal("123456789.123456",detail.GetProperty("case").GetProperty("bookedAmount").GetString());
    Assert.Equal(HttpStatusCode.BadRequest,(await Action(staff,sc,path,id,"DISPATCH",new{reference="not-sent"})).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden,(await Action(staff,sc,path,id,"APPROVE")).StatusCode);
    Assert.Equal(HttpStatusCode.OK,(await Action(reviewer,rc,path,id,"APPROVE")).StatusCode);
    var legacyCriticalityPath = $"/api/ui/confirmations/{id:D}/criticality";
    foreach (var invalid in new object[] { new { critical = true }, new { critical = true, rationale = "  " }, new { critical = true, rationale = new string('x', 4001) } })
    {
      Assert.Equal(HttpStatusCode.BadRequest, (await Post(admin, legacyCriticalityPath, ac, invalid)).StatusCode);
      await using var invalidDb = new AuditSphereDbContext(pg.Options);
      Assert.Equal(0, await invalidDb.ConfirmationCriticalities.CountAsync(x => x.ConfirmationCaseId == id));
    }
    const string legacyRationale = "  Caller supplied materiality assessment  ";
    using (var legacyResult = await Post(admin, legacyCriticalityPath, ac, new { critical = true, rationale = legacyRationale }))
      Assert.Equal(HttpStatusCode.OK, legacyResult.StatusCode);
    await using (var legacyDb = new AuditSphereDbContext(pg.Options))
    {
      var retained = await legacyDb.ConfirmationCriticalities.SingleAsync(x => x.ConfirmationCaseId == id);
      Assert.Equal("Caller supplied materiality assessment", retained.Rationale);
    }
    Assert.Equal(HttpStatusCode.OK,(await Action(admin,ac,path,id,"CRITICALITY",new{critical=true,rationale="Outstanding critical evidence"})).StatusCode);
    Assert.Equal(1,(await Get(staff,path)).GetProperty("outstandingCritical").GetInt32());
    Assert.Equal(HttpStatusCode.OK,(await Action(staff,sc,path,id,"DISPATCH",new{reference="observed-synthetic-dispatch"})).StatusCode);
    Assert.Equal(HttpStatusCode.OK,(await Action(staff,sc,path,id,"RESPONSE",new{origin="FOLLOW_UP",channel="CONTROLLED",reference="nonresponse-observation",authenticityAssessment="Observed no response",decision="NO_RESPONSE"})).StatusCode);
    detail=await Get(reviewer,path+"/"+id);var response=detail.GetProperty("responses")[0].GetProperty("id").GetGuid();
    Assert.Equal(HttpStatusCode.OK,(await Action(reviewer,rc,path,id,"REVIEW_RESPONSE",new{evidenceId=response})).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest,(await Action(reviewer,rc,path,id,"CLOSE",new{conclusion="Nonresponse is not enough"})).StatusCode);
    Assert.Equal(HttpStatusCode.OK,(await Action(staff,sc,path,id,"ALTERNATIVE",new{purpose="Inspect clearing",evidenceReferences=new[]{"immutable-evidence-001"},conclusion="Supports recorded amount"})).StatusCode);
    detail=await Get(reviewer,path+"/"+id);var alt=detail.GetProperty("alternatives")[0].GetProperty("id").GetGuid();
    Assert.Equal(HttpStatusCode.OK,(await Action(reviewer,rc,path,id,"REVIEW_ALTERNATIVE",new{evidenceId=alt})).StatusCode);
    // A late response appends a revision; the earlier reviewed nonresponse cannot approve it.
    var previousTag=detail.GetProperty("reviewToken").GetString();
    Assert.Equal(HttpStatusCode.BadRequest,(await Action(staff,sc,path,id,"RESPONSE",new{origin="BANK",channel="DIRECT",reference="unexplained-agreement",confirmedAmount="123456789.123457",authenticityAssessment="Validated direct response",decision="AGREED"})).StatusCode);
    Assert.Single((await Get(staff,path+"/"+id)).GetProperty("responses").EnumerateArray());
    Assert.Equal(HttpStatusCode.OK,(await Action(staff,sc,path,id,"RESPONSE",new{origin="BANK",channel="DIRECT",reference="late-response",confirmedAmount="123456789.123457",authenticityAssessment="Validated direct response",decision="DIFFERENCE"})).StatusCode);
    Assert.Equal(HttpStatusCode.Conflict,(await Post(reviewer,path+"/"+id+"/actions",rc,new{action="CLOSE",reviewed=true,reviewToken=previousTag,conclusion="Old evidence"})).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest,(await Action(reviewer,rc,path,id,"REVIEW_RESPONSE",new{evidenceId=response})).StatusCode);
    detail=await Get(reviewer,path+"/"+id);Assert.Equal(2,detail.GetProperty("responses").GetArrayLength());var latest=detail.GetProperty("responses")[0];Assert.Equal("0.000001",latest.GetProperty("differenceAmount").GetString());
    Assert.Equal(HttpStatusCode.OK,(await Action(reviewer,rc,path,id,"REVIEW_RESPONSE",new{evidenceId=latest.GetProperty("id").GetGuid()})).StatusCode);
    Assert.Equal(HttpStatusCode.OK,(await Action(reviewer,rc,path,id,"CLOSE",new{conclusion="Current independently reviewed evidence is sufficient"})).StatusCode);
    Assert.Equal(0,(await Get(staff,path)).GetProperty("outstandingCritical").GetInt32());
    detail=await Get(reviewer,path+"/"+id);var closure=detail.GetProperty("closure");Assert.Equal("Current independently reviewed evidence is sufficient",closure.GetProperty("conclusion").GetString());Assert.Equal(f.Reviewer.Id,closure.GetProperty("closedByUserId").GetGuid());Assert.Equal(64,closure.GetProperty("evidenceSha256").GetString()!.Length);
    Assert.Equal(HttpStatusCode.BadRequest,(await Action(reviewer,rc,path,id,"CLOSE",new{conclusion="A second close must not rewrite evidence"})).StatusCode);
    await using(var proofDb=new AuditSphereDbContext(pg.Options)){
      var proof=await proofDb.AuditConfirmationClosures.SingleAsync();Assert.Equal(closure.GetProperty("id").GetGuid(),proof.Id);
      Assert.Equal(proof.EvidenceSha256,Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(proof.EvidenceSnapshotJson))));
      using var snapshot=JsonDocument.Parse(proof.EvidenceSnapshotJson);Assert.Equal(2,snapshot.RootElement.GetProperty("CurrentResponse").GetProperty("Revision").GetInt64());Assert.Equal(latest.GetProperty("id").GetGuid(),snapshot.RootElement.GetProperty("CurrentResponse").GetProperty("Id").GetGuid());
      await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>proofDb.Database.ExecuteSqlInterpolatedAsync($"UPDATE audit_confirmation_closures SET conclusion = 'tampered' WHERE id = {proof.Id}"));
      await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>proofDb.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM audit_confirmation_closures WHERE id = {proof.Id}"));
    }

    await using var db=new AuditSphereDbContext(pg.Options);Assert.Single(await db.AuditConfirmationCases.ToListAsync());Assert.Equal(2,await db.AuditConfirmationResponses.CountAsync());
  }

  [Fact]
  public async Task BankReconciliationProducer_UsesReviewedSourcesAndRetainsExactIndependentCommandReceipts()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-BANK-RECONCILIATION-COMMANDS");
    var f = await PbcSeed.SeedAsync(pg);
    using var staffFactory = Factory(pg, f.Staff);
    using var reviewerFactory = Factory(pg, f.Reviewer);
    using var staff = staffFactory.CreateClient(new() { AllowAutoRedirect = false });
    using var reviewer = reviewerFactory.CreateClient(new() { AllowAutoRedirect = false });
    var staffCsrf = await SignIn(staff);
    var reviewerCsrf = await SignIn(reviewer);
    var author = PbcSeed.Actor(f.Staff, "Staff");
    var independentReviewer = PbcSeed.Actor(f.Reviewer, "Reviewer");
    var periodId = Guid.CreateVersion7();
    var batchId = Guid.CreateVersion7();
    var transactionId = Guid.CreateVersion7();
    var glHash = new string('a', 64);
    await using (var setup = new AuditSphereDbContext(pg.Options))
    {
      setup.ClientReportingPeriods.Add(new ClientReportingPeriod
      {
        Id = periodId, FirmId = f.FirmId, ClientId = f.ClientId, PeriodCode = "BANK-API-FY26",
        StartDate = new(2026, 1, 1), EndDate = new(2026, 12, 31), Basis = "IFRS", Currency = "QAR",
        CreatedByUserId = f.Staff.Id, CreatedAt = DateTimeOffset.UtcNow
      });
      setup.SourceImportBatches.Add(new SourceImportBatch
      {
        Id = batchId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        PeriodId = periodId, SourceKind = "GL", ProfileVersion = "gl-v1", ParserVersion = "parser-v1",
        RawFileSha256Hex = glHash, NormalizedDatasetDigest = glHash, LegalEntityKey = "BANK-API-001", Currency = "QAR",
        RowCount = 1, ExpectedChunkCount = 1, ExpectedTransactionCount = 1, ExpectedLineCount = 1,
        AcceptedChunkCount = 1, AcceptedTransactionCount = 1, AcceptedLineCount = 1,
        Status = "SEALED", ReceiptReference = "approved-api-bank-source", CreatedByUserId = f.Staff.Id, CreatedAt = DateTimeOffset.UtcNow
      });
      setup.GeneralLedgerTransactions.Add(new GeneralLedgerTransaction
      {
        Id = transactionId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        ImportBatchId = batchId, StableJournalId = "BANK-API-GL-001", DocumentNumber = "BANK-API-GL-001",
        PostingDate = new(2026, 9, 19), SourceUser = "synthetic-client", SourceSystem = "LEDGER",
        Currency = "QAR", CreatedAt = DateTimeOffset.UtcNow
      });
      setup.GeneralLedgerLines.Add(new GeneralLedgerLine
      {
        Id = Guid.CreateVersion7(), FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        ImportBatchId = batchId, TransactionId = transactionId, StableLineId = "BANK-API-GL-L1", AccountCode = "1100",
        Debit = 100m, Credit = 0m, OriginalCurrency = "QAR", OriginalAmount = 100m, FunctionalAmount = 100m,
        CreatedAt = DateTimeOffset.UtcNow
      });
      await setup.SaveChangesAsync();

      var ledger = await AuditFieldworkService.CreateScheduleAsync(setup, author, new CreateScheduleRequest(
        f.EngagementId, "BANK_LEDGER", "BANK-API-001", "receipt-api-bank-ledger", new DateTimeOffset(2026, 9, 19, 0, 0, 0, TimeSpan.Zero),
        new(2026, 1, 1), new(2026, 9, 19), "QAR", "debits positive; credits negative", glHash, 100m,
        [new("api-ledger-001", 1, "1100", "Operating account ledger", 100m, "QAR", null, new(2026, 9, 19), null, null, "{\"source\":\"sealed-gl\"}")], batchId));
      var statement = await AuditFieldworkService.CreateScheduleAsync(setup, author, new CreateScheduleRequest(
        f.EngagementId, "BANK_STATEMENT", "BANK-API-001", "receipt-api-bank-statement", new DateTimeOffset(2026, 9, 19, 0, 0, 0, TimeSpan.Zero),
        new(2026, 1, 1), new(2026, 9, 19), "QAR", "debits positive; credits negative", new string('b', 64), 90m,
        [new("api-statement-001", 1, "1100", "Operating account statement", 90m, "QAR", null, new(2026, 9, 19), null, null, "{\"source\":\"bank-statement\"}")]));
      Assert.True(ledger.Succeeded, ledger.Message);
      Assert.True(statement.Succeeded, statement.Message);
      Assert.True((await AuditFieldworkService.ReviewScheduleAsync(setup, independentReviewer,
        new ReviewScheduleRequest(ledger.Value!.ScheduleId, "Reviewed against the sealed GL source.", true))).Succeeded);
      Assert.True((await AuditFieldworkService.ReviewScheduleAsync(setup, independentReviewer,
        new ReviewScheduleRequest(statement.Value!.ScheduleId, "Reviewed against the retained bank statement source.", true))).Succeeded);
    }

    var path = $"/api/ui/engagements/{f.EngagementId}/fieldwork/bank-reconciliations";
    var authorState = await Get(staff, path + "/command-state");
    Assert.True(authorState.GetProperty("canCreate").GetBoolean());
    Assert.Equal(2, authorState.GetProperty("sources").GetArrayLength());
    var ledgerSource = authorState.GetProperty("sources").EnumerateArray().Single(x => x.GetProperty("scheduleType").GetString() == "BANK_LEDGER");
    var statementSource = authorState.GetProperty("sources").EnumerateArray().Single(x => x.GetProperty("scheduleType").GetString() == "BANK_STATEMENT");
    var requestId = Guid.CreateVersion7();
    object CreateBody(string? requestHash, bool reviewed, bool includeTiming = true, string evidenceSuffix = "", Guid? commandId = null)
    {
      var items = new List<object>
      {
        new { stableItemId = "api-ledger-balance", itemType = "LEDGER", signedAmount = "100.000000", description = "Ledger balance", sourceReference = "receipt-api-bank-ledger", evidenceReference = "ledger-control" + evidenceSuffix, sourceScheduleId = ledgerSource.GetProperty("id").GetGuid(), proposedJournalId = (Guid?)null },
        new { stableItemId = "api-statement-balance", itemType = "STATEMENT", signedAmount = "90.000000", description = "Statement balance", sourceReference = "receipt-api-bank-statement", evidenceReference = "statement-control" + evidenceSuffix, sourceScheduleId = statementSource.GetProperty("id").GetGuid(), proposedJournalId = (Guid?)null }
      };
      if (includeTiming)
        items.Add(new { stableItemId = "api-timing", itemType = "TIMING", signedAmount = "-10.000000", description = "Outstanding cheque", sourceReference = "receipt-api-bank-statement#timing", evidenceReference = "timing-workpaper" + evidenceSuffix, sourceScheduleId = (Guid?)statementSource.GetProperty("id").GetGuid(), proposedJournalId = (Guid?)null });
      return new
      {
        requestId = commandId ?? requestId,
        expectedGeneration = authorState.GetProperty("expectedGeneration").GetString(),
        reviewBasis = authorState.GetProperty("reviewBasis").GetString(),
        create = new
        {
          procedureId = (Guid?)null,
          ledgerScheduleId = ledgerSource.GetProperty("id").GetGuid(),
          statementScheduleId = statementSource.GetProperty("id").GetGuid(),
          asOfDate = "2026-09-19",
          items
        },
        expectedRequestHash = requestHash,
        reviewed
      };
    }

    using (var malformed = await Post(staff, path + "/create/preview", staffCsrf, new
    {
      requestId = Guid.CreateVersion7(), expectedGeneration = authorState.GetProperty("expectedGeneration").GetString(),
      reviewBasis = authorState.GetProperty("reviewBasis").GetString(),
      create = new { procedureId = (Guid?)null, ledgerScheduleId = ledgerSource.GetProperty("id").GetGuid(), statementScheduleId = statementSource.GetProperty("id").GetGuid(), asOfDate = "2026-09-19", items = new object[] { null! } }
    })) Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);

    using var previewResponse = await Post(staff, path + "/create/preview", staffCsrf, CreateBody(null, false));
    Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
    var preview = (await Json(previewResponse)).GetProperty("value");
    Assert.True(preview.GetProperty("canProceed").GetBoolean());
    var requestHash = preview.GetProperty("requestHash").GetString()!;
    using (var createdResponse = await Post(staff, path + "/create", staffCsrf, CreateBody(requestHash, true)))
    {
      Assert.Equal(HttpStatusCode.OK, createdResponse.StatusCode);
      var created = (await Json(createdResponse)).GetProperty("value");
      Assert.Equal("RECONCILED", created.GetProperty("result").GetProperty("status").GetString());
      var reconciliationId = created.GetProperty("bankReconciliationId").GetGuid();

      using (var replay = await Post(staff, path + "/create", staffCsrf, CreateBody(requestHash, true)))
      {
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(created.GetProperty("id").GetGuid(), (await Json(replay)).GetProperty("value").GetProperty("id").GetGuid());
      }
      using (var changed = await Post(staff, path + "/create", staffCsrf, CreateBody(requestHash, true, evidenceSuffix: "-changed")))
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

      await using (var db = new AuditSphereDbContext(pg.Options))
      {
        db.RoleGrants.Add(PbcSeed.Grant(f.FirmId, f.Staff, "Reviewer", f.ClientId, f.EngagementId));
        await db.SaveChangesAsync();
      }
      using (var selfStateResponse = await staff.GetAsync(path + "/command-state?reconciliationId=" + reconciliationId))
      {
        Assert.Equal(HttpStatusCode.OK, selfStateResponse.StatusCode);
        var selfState = await Json(selfStateResponse);
        Assert.True(selfState.GetProperty("canReview").GetBoolean());
        using var selfReview = await Post(staff, path + $"/{reconciliationId}/review/preview", staffCsrf, new
        {
          requestId = Guid.CreateVersion7(), expectedGeneration = selfState.GetProperty("expectedGeneration").GetString(),
          reviewBasis = selfState.GetProperty("reviewBasis").GetString(),
          review = new { reconciliationId, decision = "APPROVED", conclusion = "The preparer must not review their own reconciliation." }
        });
        Assert.Equal(HttpStatusCode.Forbidden, selfReview.StatusCode);
      }

      var reviewerState = await Get(reviewer, path + "/command-state?reconciliationId=" + reconciliationId);
      Assert.True(reviewerState.GetProperty("canReview").GetBoolean());
      var reviewRequestId = Guid.CreateVersion7();
      object ReviewBody(string? hash, bool reviewed) => new
      {
        requestId = reviewRequestId,
        expectedGeneration = reviewerState.GetProperty("expectedGeneration").GetString(),
        reviewBasis = reviewerState.GetProperty("reviewBasis").GetString(),
        review = new { reconciliationId, decision = "APPROVED", conclusion = "Independently reviewed the selected ledger and statement evidence." },
        expectedRequestHash = hash, reviewed
      };
      using var reviewPreviewResponse = await Post(reviewer, path + $"/{reconciliationId}/review/preview", reviewerCsrf, ReviewBody(null, false));
      Assert.Equal(HttpStatusCode.OK, reviewPreviewResponse.StatusCode);
      var reviewPreview = (await Json(reviewPreviewResponse)).GetProperty("value");
      var reviewHash = reviewPreview.GetProperty("requestHash").GetString()!;
      using var reviewResponse = await Post(reviewer, path + $"/{reconciliationId}/review", reviewerCsrf, ReviewBody(reviewHash, true));
      Assert.Equal(HttpStatusCode.OK, reviewResponse.StatusCode);
      var reviewed = (await Json(reviewResponse)).GetProperty("value");
      Assert.Equal("APPROVED", reviewed.GetProperty("result").GetProperty("status").GetString());
      var receiptLookup = await Get(reviewer, path + $"/receipts/{reviewRequestId}?requestHash={reviewHash}&action=REVIEW");
      Assert.True(receiptLookup.GetProperty("found").GetBoolean());
      Assert.Equal(reviewed.GetProperty("id").GetGuid(), receiptLookup.GetProperty("receipt").GetProperty("id").GetGuid());
      await using var verify = new AuditSphereDbContext(pg.Options);
      Assert.Equal(1, await verify.AuditBankReconciliations.CountAsync(x => x.Id == reconciliationId && x.Status == "APPROVED"));
    }

    var nonzeroRequestId = Guid.CreateVersion7();
    using (var nonzeroPreviewResponse = await Post(staff, path + "/create/preview", staffCsrf,
      CreateBody(null, false, includeTiming: false, commandId: nonzeroRequestId)))
    {
      Assert.Equal(HttpStatusCode.OK, nonzeroPreviewResponse.StatusCode);
      var nonzeroPreview = (await Json(nonzeroPreviewResponse)).GetProperty("value");
      Assert.True(nonzeroPreview.GetProperty("canProceed").GetBoolean());
      var nonzeroHash = nonzeroPreview.GetProperty("requestHash").GetString()!;
      using var nonzeroCreateResponse = await Post(staff, path + "/create", staffCsrf,
        CreateBody(nonzeroHash, true, includeTiming: false, commandId: nonzeroRequestId));
      Assert.Equal(HttpStatusCode.OK, nonzeroCreateResponse.StatusCode);
      var nonzeroCreated = (await Json(nonzeroCreateResponse)).GetProperty("value");
      var nonzeroId = nonzeroCreated.GetProperty("bankReconciliationId").GetGuid();
      Assert.Equal("-10.000000", nonzeroCreated.GetProperty("result").GetProperty("residual").GetString());
      var nonzeroReviewerState = await Get(reviewer, path + "/command-state?reconciliationId=" + nonzeroId);
      var blockedReview = new
      {
        requestId = Guid.CreateVersion7(),
        expectedGeneration = nonzeroReviewerState.GetProperty("expectedGeneration").GetString(),
        reviewBasis = nonzeroReviewerState.GetProperty("reviewBasis").GetString(),
        review = new { reconciliationId = nonzeroId, decision = "APPROVED", conclusion = "A nonzero residual must block approval." }
      };
      using var nonzeroReview = await Post(reviewer, path + $"/{nonzeroId}/review/preview", reviewerCsrf, blockedReview);
      Assert.Equal(HttpStatusCode.BadRequest, nonzeroReview.StatusCode);
    }
    await using (var verify = new AuditSphereDbContext(pg.Options))
      Assert.Equal(3, await verify.AuditBankReconciliationCommandReceipts.CountAsync());

    var missingEngagement = Guid.CreateVersion7();
    using var foreignRead = await staff.GetAsync($"/api/ui/engagements/{missingEngagement}/fieldwork/bank-reconciliations/command-state");
    Assert.Equal(HttpStatusCode.Forbidden, foreignRead.StatusCode);
  }
  [Fact]
  public async Task ExactScope_GuessedIds_BoundedWindows_AndRevokedSessions_FailClosed()
  {
    await using var pg=await OwnedPostgresDatabase.CreateAsync("API-CONFIRMATIONS-SCOPE");var f=await PbcSeed.SeedAsync(pg);var other=await PbcSeed.SeedAsync(pg);
    using var factory=Factory(pg,f.Staff);using var c=factory.CreateClient(new(){AllowAutoRedirect=false});var csrf=await SignIn(c);var path=Path(f.EngagementId);
    foreach(var id in new[]{other.EngagementId,Guid.NewGuid()})Assert.Equal(HttpStatusCode.Forbidden,(await c.GetAsync(Path(id))).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden,(await c.GetAsync(path+"/"+Guid.NewGuid())).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest,(await c.GetAsync(path+"?page=-1")).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest,(await c.GetAsync(path+"?filter=ANY")).StatusCode);
    // Bank inspection is a separate authorized read; the aggregate count is not a data grant.
    var bankPath = $"/api/ui/engagements/{f.EngagementId:D}/fieldwork/bank-reconciliations";
    Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(bankPath)).StatusCode);
    // Confirmation preparation has a separate narrow source projection; it does not
    // grant staff the full Bank evidence inspector or guessed sibling sources.
    var bookedSourcesPath = path + "/bank-sources";
    var emptyBookedSources = await Get(c, bookedSourcesPath);
    Assert.Equal(0, emptyBookedSources.GetProperty("total").GetInt32());
    Assert.Empty(emptyBookedSources.GetProperty("sources").EnumerateArray());
    Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync(bookedSourcesPath + "?page=-1")).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync(bookedSourcesPath + "?pageSize=6")).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(bookedSourcesPath + "/" + Guid.NewGuid())).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(Path(other.EngagementId) + "/bank-sources")).StatusCode);
    using var bankReviewerFactory = Factory(pg, f.Reviewer);
    using var bankReviewer = bankReviewerFactory.CreateClient(new() { AllowAutoRedirect = false });
    await SignIn(bankReviewer);
    var emptyBanks = await Get(bankReviewer, bankPath);
    Assert.Equal(f.EngagementId, emptyBanks.GetProperty("engagementId").GetGuid());
    Assert.Equal(0, emptyBanks.GetProperty("total").GetInt32());
    Assert.Empty(emptyBanks.GetProperty("rows").EnumerateArray());
    Assert.Equal(HttpStatusCode.BadRequest, (await bankReviewer.GetAsync(bankPath + "?offset=-1")).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest, (await bankReviewer.GetAsync(bankPath + "?limit=26")).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest, (await bankReviewer.GetAsync(bankPath + "/" + Guid.NewGuid() + "?limit=101")).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden, (await bankReviewer.GetAsync(bankPath + "/" + Guid.NewGuid())).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden, (await bankReviewer.GetAsync($"/api/ui/engagements/{other.EngagementId:D}/fieldwork/bank-reconciliations")).StatusCode);
    await using(var db=new AuditSphereDbContext(pg.Options)){for(var n=0;n<27;n++)db.AuditConfirmationCases.Add(new AuditSphereOps.Domain.Audit.AuditConfirmationCase{Id=Guid.NewGuid(),FirmId=f.FirmId,ClientId=f.ClientId,EngagementId=f.EngagementId,AreaCode="CASH_BANK",SourceRecordId=n.ToString(),ContactValidationSource="Approved synthetic contact",Respondent="Synthetic bank",Currency="QAR",ConfirmationDate=new(2026,10,2),CreatedByUserId=f.Staff.Id,CreatedAt=DateTimeOffset.UtcNow});await db.SaveChangesAsync();}
    var first=await Get(c,path);Assert.Equal(25,first.GetProperty("items").GetArrayLength());Assert.True(first.GetProperty("hasMore").GetBoolean());Assert.Equal(2,(await Get(c,path+"?page=1")).GetProperty("items").GetArrayLength());
    await using(var db=new AuditSphereDbContext(pg.Options)){(await db.Users.SingleAsync(x=>x.Id==f.Staff.Id)).SessionEpoch++;await db.SaveChangesAsync();}
    Assert.Equal(HttpStatusCode.Unauthorized,(await c.GetAsync(path)).StatusCode);Assert.Equal(HttpStatusCode.Unauthorized,(await Post(c,path,csrf,new{})).StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized,(await c.GetAsync(bookedSourcesPath)).StatusCode);
  }
  [Fact]
  public async Task ReviewedBatch_IsAtomic_Bounded_DuplicateSafe_AndScopeFenced()
  {
    await using var pg=await OwnedPostgresDatabase.CreateAsync("API-CONFIRMATIONS-BATCH");var f=await PbcSeed.SeedAsync(pg);var other=await PbcSeed.SeedAsync(pg);
    using var factory=Factory(pg,f.Staff);using var c=factory.CreateClient(new(){AllowAutoRedirect=false});var csrf=await SignIn(c);var path=Path(f.EngagementId);
    var token=(await Get(c,path)).GetProperty("createReviewToken").GetString();
    object Body(string? t,object[] cases,bool reviewed=true)=>new{reviewToken=t,reviewed,areaCode="CASH_BANK",currency="QAR",confirmationDate="2026-10-02",cases};
    object Row(string source,string amount="123456789.123456")=>new{sourceRecordId=source,bookedAmount=amount,respondent="Synthetic "+source,contactValidationSource="Approved synthetic contact"};
    var first=Body(token,new[]{Row("batch-001"),Row("batch-002")});
    Assert.Equal(HttpStatusCode.Forbidden,(await c.PostAsJsonAsync(path+"/batch",first)).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden,(await Post(c,Path(other.EngagementId)+"/batch",csrf,first)).StatusCode);
    Assert.Equal(HttpStatusCode.Conflict,(await Post(c,path+"/batch",csrf,Body(token,new[]{Row("batch-001")},false))).StatusCode);
    foreach(var invalid in new[]{Body(token,new[]{Row("batch-001"),Row("batch-001 ")}),Body(token,new[]{Row("batch-001"),Row("batch-002","1.1234567")}),Body(token,Array.Empty<object>()),Body(token,Enumerable.Range(0,101).Select(n=>Row("row-"+n)).ToArray())})
      Assert.Equal(HttpStatusCode.BadRequest,(await Post(c,path+"/batch",csrf,invalid)).StatusCode);
    await using(var db=new AuditSphereDbContext(pg.Options))Assert.Equal(0,await db.AuditConfirmationCases.CountAsync());
    using var created=await Post(c,path+"/batch",csrf,first);Assert.Equal(HttpStatusCode.OK,created.StatusCode);var result=await Json(created);
    Assert.Equal(2,result.GetProperty("value").GetProperty("createdCount").GetInt32());Assert.Equal("246913578.246912",result.GetProperty("value").GetProperty("totalBookedAmount").GetString());
    Assert.Equal(HttpStatusCode.Conflict,(await Post(c,path+"/batch",csrf,first)).StatusCode);
    token=(await Get(c,path)).GetProperty("createReviewToken").GetString();
    Assert.Equal(HttpStatusCode.BadRequest,(await Post(c,path+"/batch",csrf,Body(token,new[]{Row("batch-003"),Row("batch-002")}))).StatusCode);
    var inapplicable=JsonSerializer.Deserialize<Dictionary<string,object?>>(JsonSerializer.Serialize(Body(token,new[]{Row("batch-003")})))!;inapplicable["procedureId"]=Guid.NewGuid();
    Assert.Equal(HttpStatusCode.BadRequest,(await Post(c,path+"/batch",csrf,inapplicable)).StatusCode);
    // Two concurrent writes with the same reviewed register produce exactly one batch.
    var concurrent=Body(token,new[]{Row("batch-003"),Row("batch-004")});
    var responses=await Task.WhenAll(Post(c,path+"/batch",csrf,concurrent),Post(c,path+"/batch",csrf,concurrent));
    Assert.Single(responses,x=>x.StatusCode==HttpStatusCode.OK);Assert.Single(responses,x=>x.StatusCode==HttpStatusCode.Conflict);foreach(var r in responses)r.Dispose();
    await using(var db=new AuditSphereDbContext(pg.Options)){var cases=await db.AuditConfirmationCases.OrderBy(x=>x.SourceRecordId).ToListAsync();Assert.Equal(4,cases.Count);Assert.All(cases,x=>{Assert.Equal("DRAFT",x.Status);Assert.Null(x.DispatchedAt);Assert.Equal(123456789.123456m,x.BookedAmount);Assert.Equal(f.Staff.Id,x.CreatedByUserId);});(await db.Users.SingleAsync(x=>x.Id==f.Staff.Id)).SessionEpoch++;await db.SaveChangesAsync();}
    Assert.Equal(HttpStatusCode.Unauthorized,(await Post(c,path+"/batch",csrf,concurrent)).StatusCode);
  }

  [Fact(DisplayName = "Confirmation bank-source list and exact reads discard candidates after staff scope revocation")]
  [Trait("CompletionUnit", "WU-015")]
  public async Task BankSourceReadsDiscardMaterializedCandidatesWhenStaffGrantIsRevoked()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-CONFIRMATION-BANK-SOURCE-LATE-REVOKE");
    var f = await PbcSeed.SeedAsync(pg);
    var reconciliationId = Guid.NewGuid();
    var ledgerScheduleId = Guid.NewGuid();
    var statementScheduleId = Guid.NewGuid();
    const string sourceIdentity = "SYNTHETIC-BANK-SOURCE-WITHHELD-AFTER-REVOCATION";
    var now = DateTimeOffset.UtcNow;

    await using (var seed = new AuditSphereDbContext(pg.Options))
    {
      seed.AuditSchedules.AddRange(
        new AuditSchedule
        {
          Id = ledgerScheduleId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
          ScheduleType = "BANK_LEDGER", EntityIdentifier = sourceIdentity,
          SourceReceiptReference = "synthetic-bank-source-ledger", AsOfDate = now,
          PeriodStart = new DateOnly(2026, 1, 1), PeriodEnd = new DateOnly(2026, 12, 31), Currency = "QAR",
          SignConvention = "debits positive; credits negative", SourceHash = new string('a', 64), RowCount = 0,
          SignedControlTotal = 0m, GlControlTotal = 0m, Residual = 0m, InputGeneration = 1,
          CompletenessDecision = "Synthetic incomplete source fixture", Status = AuditScheduleStatuses.PendingReview,
          CreatedByUserId = f.Staff.Id, CreatedAt = now
        },
        new AuditSchedule
        {
          Id = statementScheduleId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
          ScheduleType = "BANK_STATEMENT", EntityIdentifier = sourceIdentity,
          SourceReceiptReference = "synthetic-bank-source-statement", AsOfDate = now,
          PeriodStart = new DateOnly(2026, 1, 1), PeriodEnd = new DateOnly(2026, 12, 31), Currency = "QAR",
          SignConvention = "debits positive; credits negative", SourceHash = new string('b', 64), RowCount = 0,
          SignedControlTotal = 0m, GlControlTotal = 0m, Residual = 0m, InputGeneration = 1,
          CompletenessDecision = "Synthetic incomplete source fixture", Status = AuditScheduleStatuses.PendingReview,
          CreatedByUserId = f.Staff.Id, CreatedAt = now
        });
      seed.AuditBankReconciliations.Add(new AuditBankReconciliation
      {
        Id = reconciliationId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        LedgerScheduleId = ledgerScheduleId, StatementScheduleId = statementScheduleId,
        AsOfDate = new DateOnly(2026, 12, 31), Currency = "QAR", LedgerBalance = 0m,
        StatementBalance = 0m, TimingItemTotal = 0m, ProposedCorrectionTotal = 0m, Residual = 0m,
        InputGeneration = 1, Status = AuditBankReconciliationStatuses.Approved,
        CreatedByUserId = f.Staff.Id, ReviewedByUserId = f.Reviewer.Id, CreatedAt = now, ReviewedAt = now
      });
      await seed.SaveChangesAsync();
    }

    var listPath = Path(f.EngagementId) + "/bank-sources";
    var detailPath = listPath + "/" + reconciliationId.ToString("D");
    using (var baselineFactory = Factory(pg, f.Staff))
    using (var baseline = baselineFactory.CreateClient(new() { AllowAutoRedirect = false }))
    {
      await SignIn(baseline);
      var listed = await Get(baseline, listPath);
      Assert.Equal(reconciliationId, listed.GetProperty("sources")[0].GetProperty("reconciliationId").GetGuid());
      Assert.Contains(sourceIdentity, listed.GetRawText(), StringComparison.Ordinal);
      var exact = await Get(baseline, detailPath);
      Assert.Equal(reconciliationId, exact.GetProperty("reconciliationId").GetGuid());
      Assert.Contains(sourceIdentity, exact.GetRawText(), StringComparison.Ordinal);
    }

    var interceptor = new RevokeStaffGrantAfterBankSourceCandidate(async () =>
    {
      await using var writer = new AuditSphereDbContext(pg.Options);
      return await writer.RoleGrants.Where(grant => grant.FirmId == f.FirmId && grant.UserId == f.Staff.Id &&
          grant.Role == "Staff" && grant.ClientId == f.ClientId && grant.EngagementId == f.EngagementId &&
          grant.RevokedAt == null)
        .ExecuteUpdateAsync(update => update.SetProperty(grant => grant.RevokedAt, DateTimeOffset.UtcNow));
    });
    using var factory = Factory(pg, f.Staff, interceptor);
    using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    await SignIn(client);

    interceptor.Arm();
    using (var revokedList = await client.GetAsync(listPath))
    {
      var body = await revokedList.Content.ReadAsStringAsync();
      Assert.True(interceptor.CandidateRead, "The approved synthetic bank candidate must be materialized before reauthorization.");
      Assert.True(interceptor.Fired, "The Staff grant must be revoked before the final list authorization check.");
      Assert.Equal(1, interceptor.RevokedGrantCount);
      Assert.Equal(HttpStatusCode.Forbidden, revokedList.StatusCode);
      Assert.DoesNotContain(reconciliationId.ToString("D"), body, StringComparison.OrdinalIgnoreCase);
      Assert.DoesNotContain(sourceIdentity, body, StringComparison.Ordinal);
    }

    await using (var restore = new AuditSphereDbContext(pg.Options))
    {
      restore.RoleGrants.Add(PbcSeed.Grant(f.FirmId, f.Staff, "Staff", f.ClientId, f.EngagementId));
      await restore.SaveChangesAsync();
    }

    interceptor.Arm();
    using var revokedDetail = await client.GetAsync(detailPath);
    var detailBody = await revokedDetail.Content.ReadAsStringAsync();
    Assert.True(interceptor.CandidateRead, "The exact synthetic bank candidate must be materialized before reauthorization.");
    Assert.True(interceptor.Fired, "The replacement Staff grant must be revoked before the final detail authorization check.");
    Assert.Equal(1, interceptor.RevokedGrantCount);
    Assert.Equal(HttpStatusCode.Forbidden, revokedDetail.StatusCode);
    Assert.DoesNotContain(reconciliationId.ToString("D"), detailBody, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain(sourceIdentity, detailBody, StringComparison.Ordinal);
  }

  [Fact(DisplayName = "Bank-reconciliation command state discards schedule projections after Staff scope revocation")]
  [Trait("CompletionUnit", "WU-015")]
  public async Task BankReconciliationCommandStateDiscardsSourcesWhenStaffGrantIsRevoked()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-BANK-STATE-LATE-REVOKE");
    var f = await PbcSeed.SeedAsync(pg);
    var scheduleId = Guid.NewGuid();
    const string sourceIdentity = "SYNTHETIC-BANK-STATE-WITHHELD-AFTER-REVOCATION";
    var now = DateTimeOffset.UtcNow;
    await using (var seed = new AuditSphereDbContext(pg.Options))
    {
      seed.AuditSchedules.Add(new AuditSchedule
      {
        Id = scheduleId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        ScheduleType = "BANK_LEDGER", EntityIdentifier = sourceIdentity,
        SourceReceiptReference = "synthetic-bank-state-ledger", AsOfDate = now,
        PeriodStart = new DateOnly(2026, 1, 1), PeriodEnd = new DateOnly(2026, 12, 31), Currency = "QAR",
        SignConvention = "debits positive; credits negative", SourceHash = new string('c', 64), RowCount = 0,
        SignedControlTotal = 0m, GlControlTotal = 0m, Residual = 0m, InputGeneration = 1,
        CompletenessDecision = "Synthetic bounded authorization-race fixture", Status = AuditScheduleStatuses.Approved,
        CreatedByUserId = f.Staff.Id, CreatedAt = now
      });
      await seed.SaveChangesAsync();
    }

    const string pathSuffix = "/fieldwork/bank-reconciliations/command-state";
    var path = $"/api/ui/engagements/{f.EngagementId:D}{pathSuffix}";
    using (var baselineFactory = Factory(pg, f.Staff))
    using (var baseline = baselineFactory.CreateClient(new() { AllowAutoRedirect = false }))
    {
      await SignIn(baseline);
      var allowed = await Get(baseline, path);
      Assert.Equal(sourceIdentity, allowed.GetProperty("sources")[0].GetProperty("entityIdentifier").GetString());
    }

    var interceptor = new RevokeStaffGrantAfterScheduleSourcePage(async () =>
    {
      await using var writer = new AuditSphereDbContext(pg.Options);
      return await writer.RoleGrants.Where(grant => grant.FirmId == f.FirmId && grant.UserId == f.Staff.Id &&
          grant.Role == "Staff" && grant.ClientId == f.ClientId && grant.EngagementId == f.EngagementId &&
          grant.RevokedAt == null)
        .ExecuteUpdateAsync(update => update.SetProperty(grant => grant.RevokedAt, DateTimeOffset.UtcNow));
    });
    using var factory = Factory(pg, f.Staff, interceptor);
    using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    await SignIn(client);
    interceptor.Arm();

    using var revoked = await client.GetAsync(path);
    var body = await revoked.Content.ReadAsStringAsync();
    Assert.True(interceptor.SourcePageRead, "The source page must be materialized before the grant is revoked.");
    Assert.True(interceptor.Fired, "The Staff grant must be revoked during the command-state capability projection.");
    Assert.Equal(1, interceptor.RevokedGrantCount);
    Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    Assert.DoesNotContain(sourceIdentity, body, StringComparison.Ordinal);
    Assert.DoesNotContain(scheduleId.ToString("D"), body, StringComparison.OrdinalIgnoreCase);
  }
  [Fact]
  public async Task Closure_UsesLatestAlternativeEvenAtEqualTimestamps_AndLabelsLegacyEvidence()
  {
    await using var pg=await OwnedPostgresDatabase.CreateAsync("API-CONFIRMATIONS-CLOSURE");var f=await PbcSeed.SeedAsync(pg);
    using var factory=Factory(pg,f.Reviewer);using var c=factory.CreateClient(new(){AllowAutoRedirect=false});var csrf=await SignIn(c);var path=Path(f.EngagementId);
    var caseId=Guid.NewGuid();var legacyId=Guid.NewGuid();var at=DateTimeOffset.UtcNow;
    var oldId=Guid.Parse("11111111-1111-4111-8111-111111111111");var latestId=Guid.Parse("22222222-2222-4222-8222-222222222222");
    await using(var db=new AuditSphereDbContext(pg.Options)){
      foreach(var id in new[]{caseId,legacyId})db.AuditConfirmationCases.Add(new AuditSphereOps.Domain.Audit.AuditConfirmationCase{Id=id,FirmId=f.FirmId,ClientId=f.ClientId,EngagementId=f.EngagementId,AreaCode="CASH_BANK",SourceRecordId=id.ToString(),ContactValidationSource="Approved synthetic source",Respondent="Synthetic bank",Currency="QAR",Status=id==legacyId?"CLOSED":"NO_RESPONSE",DispatchedAt=at.AddDays(-15),ConfirmationDate=new(2026,10,2),CreatedByUserId=f.Staff.Id,CreatedAt=at});
      foreach(var id in new[]{oldId,latestId})db.AuditAlternativeProcedures.Add(new AuditSphereOps.Domain.Audit.AuditAlternativeProcedure{Id=id,FirmId=f.FirmId,ClientId=f.ClientId,EngagementId=f.EngagementId,ConfirmationCaseId=caseId,Purpose="Synthetic alternative revision",EvidenceReferencesJson="[\"immutable-synthetic-evidence\"]",Conclusion=id==oldId?"Old evidence":"Current evidence",Status=id==oldId?"REVIEWED":"SUBMITTED",CreatedByUserId=f.Staff.Id,ReviewedByUserId=id==oldId?f.Reviewer.Id:null,ReviewedAt=id==oldId?at:null,CreatedAt=at});
      await db.SaveChangesAsync();}
    Assert.Equal(JsonValueKind.Null,(await Get(c,path+"/"+legacyId)).GetProperty("closure").ValueKind);
    Assert.Equal(HttpStatusCode.BadRequest,(await Action(c,csrf,path,caseId,"CLOSE",new{conclusion="Old alternative must not suffice"})).StatusCode);
    Assert.Equal(HttpStatusCode.BadRequest,(await Action(c,csrf,path,caseId,"REVIEW_ALTERNATIVE",new{evidenceId=oldId})).StatusCode);
    Assert.Equal(HttpStatusCode.OK,(await Action(c,csrf,path,caseId,"REVIEW_ALTERNATIVE",new{evidenceId=latestId})).StatusCode);
    Assert.Equal(HttpStatusCode.OK,(await Action(c,csrf,path,caseId,"CLOSE",new{conclusion="Current alternative independently reviewed"})).StatusCode);
    var detail=await Get(c,path+"/"+caseId);Assert.Equal("Current alternative independently reviewed",detail.GetProperty("closure").GetProperty("conclusion").GetString());
    await using(var db=new AuditSphereDbContext(pg.Options)){var proof=await db.AuditConfirmationClosures.SingleAsync();using var snapshot=JsonDocument.Parse(proof.EvidenceSnapshotJson);Assert.Equal(latestId,snapshot.RootElement.GetProperty("CurrentAlternative").GetProperty("Id").GetGuid());}
  }
  private static string Path(Guid e)=>"/api/ui/engagements/"+e+"/confirmations";
  private static StandaloneApiApplicationFactory Factory(OwnedPostgresDatabase pg, AuditSphereOps.Domain.Security.AppUser u,
    DbCommandInterceptor? interceptor = null)
  {
    var settings = new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = pg.ConnectionString, ["DevelopmentIdentity:Enabled"] = "true",
      ["DevelopmentIdentity:TenantId"] = u.TenantId, ["DevelopmentIdentity:Subject"] = u.Subject,
      ["Application:AllowSimulationAdapters"] = "true", ["ExternalEffects:Enabled"] = "false"
    };
    if (interceptor is null) return new StandaloneApiApplicationFactory(settings);
    return new StandaloneApiApplicationFactory(settings, services =>
    {
      services.RemoveAll<IDbContextFactory<AuditSphereDbContext>>();
      services.AddSingleton<IDbContextFactory<AuditSphereDbContext>>(
        new InterceptingContextFactory(new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options)
          .AddInterceptors(interceptor).Options));
    });
  }

  private sealed class RevokeStaffGrantAfterBankSourceCandidate(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, candidateRead, fired, revokedGrantCount;
    public bool CandidateRead => Volatile.Read(ref candidateRead) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref candidateRead, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains("audit_bank_reconciliations", StringComparison.OrdinalIgnoreCase) &&
          command.CommandText.Contains("LIMIT", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref candidateRead, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && CandidateRead &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  private sealed class RevokeStaffGrantAfterScheduleSourcePage(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, sourcePageRead, fired, revokedGrantCount;
    public bool SourcePageRead => Volatile.Read(ref sourcePageRead) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref sourcePageRead, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains("audit_schedules", StringComparison.OrdinalIgnoreCase) &&
          command.CommandText.Contains("LIMIT", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref sourcePageRead, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && SourcePageRead &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  private sealed class InterceptingContextFactory(DbContextOptions<AuditSphereDbContext> options)
    : IDbContextFactory<AuditSphereDbContext>
  {
    public AuditSphereDbContext CreateDbContext() => new(options);
  }
  private static async Task<string> SignIn(HttpClient c){await c.GetAsync("/auth/sign-in");using var r=await c.GetAsync("/api/ui/session");Assert.Equal(HttpStatusCode.OK,r.StatusCode);return Uri.UnescapeDataString(r.Headers.GetValues("Set-Cookie").Single(x=>x.StartsWith("XSRF-TOKEN=",StringComparison.Ordinal)).Split(';')[0]["XSRF-TOKEN=".Length..]);}
  private static Task<HttpResponseMessage> Post(HttpClient c,string path,string csrf,object body){var r=new HttpRequestMessage(HttpMethod.Post,path){Content=JsonContent.Create(body)};r.Headers.Add("X-XSRF-TOKEN",csrf);return c.SendAsync(r);}
  private static async Task<JsonElement> Json(HttpResponseMessage r){using var j=JsonDocument.Parse(await r.Content.ReadAsStringAsync());return j.RootElement.Clone();}
  private static async Task<JsonElement> Get(HttpClient c,string path){using var r=await c.GetAsync(path);Assert.Equal(HttpStatusCode.OK,r.StatusCode);return await Json(r);}
  private static async Task<HttpResponseMessage> Action(HttpClient c,string csrf,string path,Guid id,string action,object? fields=null){var d=await Get(c,path+"/"+id);var b=fields==null?new Dictionary<string,object?>():JsonSerializer.Deserialize<Dictionary<string,object?>>(JsonSerializer.Serialize(fields))!;b["action"]=action;b["reviewToken"]=d.GetProperty("reviewToken").GetString();b["reviewed"]=true;return await Post(c,path+"/"+id+"/actions",csrf,b);}
}
