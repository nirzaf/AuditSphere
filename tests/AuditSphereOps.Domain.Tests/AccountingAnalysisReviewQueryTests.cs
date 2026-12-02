using System.Data.Common;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Reviews;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AuditSphereOps.Domain.Tests;

public sealed class AccountingAnalysisReviewQueryTests
{
  [Fact]
  [Trait("Profile", "Database")]
  public async Task InvestigationSuggestionsUseCurrentExactScopeAndRetainedEvidence()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var f = await PbcSeed.SeedAsync(pg);
    var staff = PbcSeed.Actor(f.Staff, "Staff");
    var request = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, f, staff, PbcSeed.Actor(f.Client, "ClientUser"));
    await using var db = new AuditSphereDbContext(pg.Options);
    var accountingGrant = PbcSeed.Grant(f.FirmId, f.Staff, "AccountingPreparer", f.ClientId, f.EngagementId);
    db.RoleGrants.Add(accountingGrant);
    await db.SaveChangesAsync();
    var batch = await GeneralLedgerWorkspaceSeed.SeedAsync(db, f, journals: 1);
    var period = await db.SourceImportBatches.AsNoTracking().Where(x => x.Id == batch).Select(x => x.PeriodId).SingleAsync();
    var transaction = await db.GeneralLedgerTransactions.AsNoTracking().Where(x => x.ImportBatchId == batch).Select(x => x.Id).SingleAsync();
    var flag = await AccountingAnalysisService.AddJournalRiskFlagAsync(db, staff, new(f.ClientId, f.EngagementId, batch,
      transaction, "MANUAL_ENTRY", "Synthetic corroboration check", 70m, "Retained synthetic evidence", false));
    Assert.True(flag.Succeeded, flag.Message);
    var movement = await AccountingAnalysisService.CreateAnalyticalReviewAsync(db, staff, new(f.ClientId, f.EngagementId,
      period, null, "REVENUE", "Revenue comparison", 120.123456m, 100m, null, "Prior period", "comparative.v1", "Synthetic movement"));
    var noPrior = await AccountingAnalysisService.CreateAnalyticalReviewAsync(db, staff, new(f.ClientId, f.EngagementId,
      period, null, "REVENUE", "Missing prior", 120.123456m, 0m, null, "Prior period", "comparative.v1", "Synthetic missing prior"));
    Assert.True(movement.Succeeded, movement.Message);
    Assert.True(noPrior.Succeeded, noPrior.Message);

    var taskId = Guid.NewGuid();
    var now = DateTimeOffset.UtcNow;
    db.WorkTasks.Add(new WorkTask { Id = taskId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
      AssigneeUserId = f.Staff.Id, Title = "Inspect bank statements", CreatedAt = now });
    db.WorkflowTaskBindings.Add(new WorkflowTaskBinding { Id = Guid.NewGuid(), FirmId = f.FirmId, ClientId = f.ClientId,
      EngagementId = f.EngagementId, WorkTaskId = taskId, PbcRequestId = request, Phase = WorkflowTaskPhases.AuditFieldwork,
      SourceKey = "INVESTIGATION-TEST", CreationRequestDigest = new string('b', 64), CreatedByUserId = f.Staff.Id, CreatedAt = now });
    var finding = new Finding { Id = Guid.NewGuid(), FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
      ActorId = f.Staff.Id, FindingType = "Synthetic scope finding", ImpactDescription = "Private supporting details", CreatedAt = now };
    db.Findings.Add(finding);
    var point = new ReviewPoint { Id = Guid.NewGuid(), FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
      TargetId = finding.Id, TargetKind = "FINDING", TargetRevision = 1, Significant = true, Comment = "Private review comment",
      RaisedByUserId = f.Reviewer.Id, RaisedAt = now };
    db.ReviewPoints.Add(point);
    await db.SaveChangesAsync();

    var observed = await AuditFieldworkWorkspaceQuery.InvestigationsAsync(db, staff, f.EngagementId, workflowEnabled: true);
    Assert.True(observed.Succeeded, observed.Message);
    Assert.True(observed.Value!.CanOpenGeneralLedger);
    var groups = observed.Value.Groups.ToDictionary(x => x.Category, x => x.Items);
    Assert.Equal(flag.Value, Assert.Single(groups["TRANSACTIONS"]).SourceId);
    var comparison = Assert.Single(groups["MOVEMENTS"]);
    Assert.Equal(movement.Value, comparison.SourceId);
    Assert.Equal("QAR 100 to 120.123456 (20.1235%)", comparison.Observation);
    Assert.Equal(taskId, Assert.Single(groups["EVIDENCE"]).SourceId);
    Assert.Equal(new[] { point.Id, finding.Id }, groups["REVIEWS"].Select(row => row.SourceId).ToArray());
    Assert.DoesNotContain(groups["REVIEWS"], row => row.Observation.Contains("Private", StringComparison.Ordinal));
    Assert.False((await AuditFieldworkWorkspaceQuery.InvestigationsAsync(db, staff, Guid.NewGuid(), true)).Succeeded);
    Assert.False((await AuditFieldworkWorkspaceQuery.InvestigationsAsync(db, PbcSeed.Actor(f.Client, "ClientUser"), f.EngagementId, true)).Succeeded);

    await db.ClientSafetyStates.Where(x => x.FirmId == f.FirmId && x.Id == f.ClientId)
      .ExecuteUpdateAsync(x => x.SetProperty(v => v.InputGeneration, v => v.InputGeneration + 1));
    var stale = await AuditFieldworkWorkspaceQuery.InvestigationsAsync(db, staff, f.EngagementId, workflowEnabled: false);
    Assert.Empty(stale.Value!.Groups.Single(x => x.Category == "MOVEMENTS").Items);
    Assert.DoesNotContain(stale.Value.Groups, x => x.Category == "EVIDENCE");

    accountingGrant.RevokedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync();
    var restricted = await AuditFieldworkWorkspaceQuery.InvestigationsAsync(db, staff, f.EngagementId, workflowEnabled: true);
    Assert.False(restricted.Value!.CanOpenGeneralLedger);
    Assert.DoesNotContain(restricted.Value.Groups, x => x.Category is "TRANSACTIONS" or "MOVEMENTS");
    Assert.Contains(restricted.Value.Groups, x => x.Category == "EVIDENCE");
  }

  [Fact]
  [Trait("Profile", "Database")]
  public async Task GenericSourceOnlyEvidenceNamesTheMissingIndependentControlBlocker()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var seed = await AccountingAnalysisReviewSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);

    var result = await AccountingAnalysisReviewQuery.GetAsync(db,
      PbcSeed.Actor(seed.Fixture.Staff, "AccountingPreparer"), "ECL", seed.Evidence["ECL"]);

    Assert.True(result.Succeeded, result.Message);
    Assert.False(result.Value!.InputsCurrent);
    Assert.Contains(ReconciliationWorkspaceQuery.MissingIndependentControlBlocker, result.Value.Blockers);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  [InlineData(2)]
  public async Task LateGenerationEpochOrExactSourceChangePublishesNoProtectedReview(int change)
  {
    await using var pg=await PgTestSchema.CreateAsync();var s=await AccountingAnalysisReviewSeed.SeedAsync(pg);
    var interceptor=new ChangeDuringLinks(pg,s,change);
    var options=new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(interceptor).Options;
    await using var db=new AuditSphereDbContext(options);
    var r=await AccountingAnalysisReviewQuery.GetAsync(db,PbcSeed.Actor(s.Fixture.Staff,"AccountingPreparer"),"ECL",s.Evidence["ECL"]);
    Assert.True(interceptor.Fired);Assert.False(r.Succeeded);Assert.Null(r.Value);
    var foreign=PbcSeed.Actor(s.Fixture.Staff,"AccountingPreparer") with { FirmId=Guid.NewGuid() };
    Assert.False((await AccountingAnalysisReviewQuery.GetAsync(db,foreign,"ECL",s.Evidence["ECL"])).Succeeded);
  }
  private sealed class ChangeDuringLinks(ITestPostgresDatabase pg,AccountingAnalysisReviewSeed.Result s,int change):DbCommandInterceptor
  {
    public bool Fired {get;private set;}
    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,CommandExecutedEventData data,DbDataReader result,CancellationToken ct=default)
    {
      if(!Fired && command.CommandText.Contains("accounting_evidence_audit_links",StringComparison.Ordinal))
      {
        Fired=true;await using var db=new AuditSphereDbContext(pg.Options);
        if(change==0)await db.ClientSafetyStates.Where(x=>x.Id==s.Fixture.ClientId).ExecuteUpdateAsync(x=>x.SetProperty(v=>v.InputGeneration,v=>v.InputGeneration+1),ct);
        else if(change==1)await db.Users.Where(x=>x.Id==s.Fixture.Staff.Id).ExecuteUpdateAsync(x=>x.SetProperty(v=>v.SessionEpoch,v=>v.SessionEpoch+1),ct);
        else await db.TrialBalanceDatasets.Where(x=>x.Id==s.SourceId).ExecuteUpdateAsync(x=>x.SetProperty(v=>v.NormalizedDatasetDigest,new string('e',64)),ct);
      }
      return result;
    }
  }
}
