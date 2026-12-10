using System.Data.Common;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace AuditSphereOps.Domain.Tests;

/// <summary>
/// STE package 3 with real role identities: four-level staffing mapped to engagement roles, the resource grid,
/// phase/risk-area budgets that reconcile, automatic three-tier materiality from the mapped trial balance with
/// staleness, and green/amber/red routing whose colour cannot be edited apart from its inputs.
/// </summary>
[Trait("Profile", "Database")]
public sealed partial class PlanningResourcesAndMaterialityTests
{
  private sealed record World(Guid FirmId, Guid ClientId, Guid EngagementId, Dictionary<string, AppUser> Users)
  {
    public ActorContext Actor(string name, params string[] roles) => new(Users[name].Id, FirmId, Users[name].SessionEpoch, roles);
  }

  private static AppUser NewUser(Guid firmId, string name) => new()
  {
    Id = Guid.NewGuid(), FirmId = firmId, Subject = name + "-" + Guid.NewGuid().ToString("N"), TenantId = "tenant-planning",
    Email = $"{name}-{Guid.NewGuid():N}@example.test", DisplayName = name, UserKind = "Staff", CreatedAt = DateTimeOffset.UtcNow
  };

  private static RoleGrant Grant(Guid firmId, AppUser user, string role, Guid? clientId = null, Guid? engagementId = null) => new()
  {
    Id = Guid.NewGuid(), FirmId = firmId, UserId = user.Id, Role = role, ClientId = clientId, EngagementId = engagementId,
    GrantedAt = DateTimeOffset.UtcNow, GrantedByUserId = user.Id
  };

  private static async Task<World> SeedAsync(PgTestSchema pg)
  {
    var (firmId, clientId, engagementId) = await pg.SeedScopeAsync();
    var users = new[] { "partner", "partner2", "manager", "senior", "associate", "outsider" }.ToDictionary(x => x, x => NewUser(firmId, x));
    await using var db = new AuditSphereDbContext(pg.Options);
    await db.Engagements.Where(x => x.Id == engagementId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Active")
      .SetProperty(x => x.ProfessionalWorkBlocked, false).SetProperty(x => x.ServiceRoute, "FinancialStatementAudit").SetProperty(x => x.PeriodEnd, "2026-12-31"));
    db.Users.AddRange(users.Values);
    db.RoleGrants.AddRange(Grant(firmId, users["partner"], "Partner"), Grant(firmId, users["partner2"], "Partner"),
      Grant(firmId, users["manager"], "Manager"));
    await db.SaveChangesAsync();
    return new(firmId, clientId, engagementId, users);
  }

  private static async Task VerifyCertificationsAsync(AuditSphereDbContext db, World w, params Guid[] certificationIds)
  {
    var administrator = await StaffingCertificationTestEvidence.CreateAdministratorAsync(db, w.FirmId);
    foreach (var certificationId in certificationIds)
      await StaffingCertificationTestEvidence.ReviewAsync(db, administrator, certificationId);
  }

  [Fact]
  public async Task Staffing_ConcurrentAssignmentPublishesOneGrantAndAssignment()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    async Task<Guid> Assign()
    {
      await using var db = new AuditSphereDbContext(pg.Options);
      var result = await StaffingService.AssignAsync(db, w.Actor("partner", "Partner"),
        new(w.EngagementId, w.Users["associate"].Id, StaffingLevels.StaffAssociate));
      Assert.True(result.Succeeded, result.Message);
      return result.Value;
    }
    var results = await Task.WhenAll(Assign(), Assign());
    Assert.Equal(results[0], results[1]);
    await using var check = new AuditSphereDbContext(pg.Options);
    Assert.Single(await check.EngagementStaffAssignments.Where(x => x.UserId == w.Users["associate"].Id).ToListAsync());
    Assert.Single(await check.RoleGrants.Where(x => x.UserId == w.Users["associate"].Id).ToListAsync());
    Assert.Single(await check.RoleGrantChangeEvidences.Where(x => x.TargetUserId == w.Users["associate"].Id).ToListAsync());
  }

  [Fact]
  public async Task Staffing_RevokeInsideCallerTransactionPreservesIndependentGrant()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var independent = Grant(w.FirmId, w.Users["associate"], "Staff", w.ClientId, w.EngagementId);
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.RoleGrants.Add(independent);
      await db.SaveChangesAsync();
      await using var tx = await db.Database.BeginTransactionAsync();
      var result = await StaffingService.AssignAsync(db, w.Actor("partner", "Partner"),
        new(w.EngagementId, w.Users["associate"].Id, StaffingLevels.StaffAssociate));
      Assert.True(result.Succeeded, result.Message);
      Assert.True((await StaffingService.RevokeAsync(db, w.Actor("partner", "Partner"), result.Value)).Succeeded);
      await tx.CommitAsync();
    }
    await using var check = new AuditSphereDbContext(pg.Options);
    Assert.NotNull((await check.EngagementStaffAssignments.SingleAsync(x => x.UserId == w.Users["associate"].Id)).RevokedAt);
    Assert.Null((await check.RoleGrants.SingleAsync(x => x.Id == independent.Id)).RevokedAt);
    Assert.Equal(w.Users["associate"].SessionEpoch,
      (await check.Users.SingleAsync(x => x.Id == w.Users["associate"].Id)).SessionEpoch);
  }

  [Fact]
  public async Task Staffing_ComposesCallerTransaction_AssignmentAndRevocationRollbackTogether()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    Guid assignmentId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      await using var tx = await db.Database.BeginTransactionAsync();
      var assigned = await StaffingService.AssignAsync(db, w.Actor("partner", "Partner"),
        new(w.EngagementId, w.Users["associate"].Id, StaffingLevels.StaffAssociate));
      Assert.True(assigned.Succeeded, assigned.Message);
      assignmentId = assigned.Value;
      Assert.True((await StaffingService.RevokeAsync(db, w.Actor("partner", "Partner"), assignmentId)).Succeeded);
      Assert.NotNull(db.Database.CurrentTransaction);
      await tx.RollbackAsync();
    }
    await using var check = new AuditSphereDbContext(pg.Options);
    Assert.False(await check.EngagementStaffAssignments.AnyAsync(x => x.Id == assignmentId));
    Assert.False(await check.RoleGrants.AnyAsync(x => x.UserId == w.Users["associate"].Id));
    Assert.False(await check.RoleGrantChangeEvidences.AnyAsync(x => x.TargetUserId == w.Users["associate"].Id));
    Assert.Equal(w.Users["associate"].SessionEpoch,
      (await check.Users.SingleAsync(x => x.Id == w.Users["associate"].Id)).SessionEpoch);
  }

  [Fact]
  public async Task Staffing_ExpiredHigherRoleDoesNotElevateAnActiveManager()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    var expired = Grant(w.FirmId, w.Users["manager"], "Partner");
    expired.GrantedAt = DateTimeOffset.UtcNow.AddDays(-1);
    expired.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
    db.RoleGrants.Add(expired);
    await db.SaveChangesAsync();
    var manager = w.Actor("manager", "Manager", "Partner");
    var result = await StaffingService.AssignAsync(db, manager,
      new(w.EngagementId, w.Users["outsider"].Id, StaffingLevels.EngagementPartner));
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
    Assert.False(await db.EngagementStaffAssignments.AnyAsync(x => x.UserId == w.Users["outsider"].Id));
  }

  [Fact]
  public async Task Staffing_DoesNotReuseExpiredEngagementGrant()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    var expired = Grant(w.FirmId, w.Users["associate"], "Staff", w.ClientId, w.EngagementId);
    expired.GrantedAt = DateTimeOffset.UtcNow.AddDays(-1);
    expired.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
    db.RoleGrants.Add(expired);
    await db.SaveChangesAsync();
    var result = await StaffingService.AssignAsync(db, w.Actor("partner", "Partner"),
      new(w.EngagementId, w.Users["associate"].Id, StaffingLevels.StaffAssociate));
    Assert.True(result.Succeeded, result.Message);
    var assignment = await db.EngagementStaffAssignments.SingleAsync(x => x.Id == result.Value);
    Assert.NotEqual(expired.Id, assignment.RoleGrantId);
    var grant = await db.RoleGrants.SingleAsync(x => x.Id == assignment.RoleGrantId);
    Assert.Null(grant.ExpiresAt);
    Assert.True(await db.RoleGrantChangeEvidences.AnyAsync(x => x.RoleGrantId == grant.Id));
    Assert.NotNull(expired.RevokedAt);
    Assert.Equal(w.Users["associate"].SessionEpoch + 1,
      (await db.Users.SingleAsync(x => x.Id == w.Users["associate"].Id)).SessionEpoch);
    Assert.True(await db.RoleGrantChangeEvidences.AnyAsync(x => x.RoleGrantId == expired.Id && x.Source == "EXPIRY"));
  }

  private static async Task<Guid> SeedApprovedMappingAsync(PgTestSchema pg, World w, int year = 2026)
  {
    await using var db = new AuditSphereDbContext(pg.Options);
    var datasetId = Guid.NewGuid();
    var mappingId = Guid.NewGuid();
    var accounts = new (string Code, string Name, decimal Amount, string Destination, string Section)[]
    {
      ("1000", "Cash", 600_000m, "CASH", "ASSETS"), ("1100", "Receivables", 400_000m, "RECEIVABLES", "ASSETS"),
      ("2000", "Payables", -300_000m, "PAYABLES", "LIABILITIES"), ("3000", "Equity", -200_000m, "EQUITY", "EQUITY"),
      ("4000", "Revenue", -2_000_000m, "REVENUE", "INCOME"), ("5000", "Cost of sales", 1_300_000m, "COST_OF_SALES", "EXPENSE"),
      ("5100", "Administration", 150_000m, "ADMIN_EXPENSES", "EXPENSE"), ("5900", "Income tax", 50_000m, "INCOME_TAX", "EXPENSE")
    };
    db.TrialBalanceDatasets.Add(new TrialBalanceDataset
    {
      Id = datasetId, FirmId = w.FirmId, ClientId = w.ClientId, EngagementId = w.EngagementId, SourceKind = "Raw", Currency = "QAR", Balanced = true,
      ValidationStatus = "Accepted", ImportState = TrialBalanceImportStates.Loading, NormalizedDatasetDigest = Hashing.Sha256Hex(datasetId.ToString()),
      ImportedAt = DateTimeOffset.UtcNow, ImportedByUserId = w.Users["senior"].Id
    });
    db.TrialBalanceRows.AddRange(accounts.Select(a => new TrialBalanceRow
    {
      Id = Guid.NewGuid(), DatasetId = datasetId, AccountCode = a.Code, AccountName = a.Name, Amount = a.Amount, Currency = "QAR", Entity = "TEST"
    }));
    await db.SaveChangesAsync();
    await db.TrialBalanceDatasets.Where(x => x.Id == datasetId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ImportState, TrialBalanceImportStates.Sealed));
    db.MappingVersions.Add(new MappingVersion
    {
      Id = mappingId, FirmId = w.FirmId, ClientId = w.ClientId, EngagementId = w.EngagementId, DatasetId = datasetId, TaxonomyVersion = "tax-v1",
      PeriodStart = $"{year}-01-01", PeriodEnd = $"{year}-12-31", Status = AccountingPackageStates.MappingApproved, CreatedByUserId = w.Users["senior"].Id,
      ApprovedByUserId = w.Users["manager"].Id, ApprovedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow
    });
    db.MappingAllocations.AddRange(accounts.Select(a => new MappingAllocation
    {
      Id = Guid.NewGuid(), FirmId = w.FirmId, ClientId = w.ClientId, EngagementId = w.EngagementId, MappingVersionId = mappingId,
      SourceAccountCode = a.Code, DestinationCode = a.Destination, StatementSection = a.Section, Fraction = 1m, Rationale = "Mapped", CreatedAt = DateTimeOffset.UtcNow
    }));
    await db.SaveChangesAsync();
    return mappingId;
  }

  [Fact(DisplayName = "Materiality source read refuses its mapped balances after planning authority is revoked")]
  public async Task MaterialitySourceRefusesWhenPlanningGrantIsRevokedAfterMappedLinesAreRead()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.Actor("manager", "Manager");
    await SeedApprovedMappingAsync(pg, w);
    var revocation = new RevokePlanningGrantAfterAllocationRead(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == w.FirmId && x.UserId == manager.UserId &&
        x.Role == "Manager" && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(revocation).Options;
    await using var readDb = new AuditSphereDbContext(options);
    revocation.Arm();

    var result = await MaterialityEngineService.GetSourceAsync(readDb, manager, w.EngagementId);

    Assert.True(revocation.AllocationRowsLoaded,
      "The mapped source rows must be read before the final planning authority check.");
    Assert.True(revocation.Fired, "The Manager grant must be revoked during the final source authorization check.");
    Assert.True(revocation.RevokedGrantCount > 0);
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
    Assert.Null(result.Value);
  }

  [Fact(DisplayName = "Materiality context list refuses its page if planning authority is revoked during source reads")]
  public async Task MaterialityContextsRefuseWhenPlanningGrantIsRevokedAfterMappedLinesAreRead()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.Actor("manager", "Manager");
    await SeedApprovedMappingAsync(pg, w);
    var revocation = new RevokePlanningGrantAfterAllocationRead(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == w.FirmId && x.UserId == manager.UserId &&
        x.Role == "Manager" && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(revocation).Options;
    await using var readDb = new AuditSphereDbContext(options);
    revocation.Arm();

    var result = await MaterialityEngineService.GetContextsAsync(readDb, manager, w.EngagementId);

    Assert.True(revocation.AllocationRowsLoaded,
      "The mapped source rows must be read before the final context authority check.");
    Assert.True(revocation.Fired, "The Manager grant must be revoked during the final context authorization check.");
    Assert.True(revocation.RevokedGrantCount > 0);
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
    Assert.Null(result.Value);
  }

  private sealed class RevokePlanningGrantAfterAllocationRead(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, allocationRowsLoaded, fired, revokedGrantCount;
    public bool AllocationRowsLoaded => Volatile.Read(ref allocationRowsLoaded) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref allocationRowsLoaded, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains("mapping_allocations", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref allocationRowsLoaded, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && AllocationRowsLoaded &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  [Fact(DisplayName = "Risk routing refuses its projection after planning authority is revoked")]
  public async Task RiskRoutingRefusesWhenPlanningGrantIsRevokedAfterUserProjection()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.Actor("manager", "Manager");
    Guid riskId;
    await using (var seed = new AuditSphereDbContext(pg.Options))
    {
      var risk = await AuditPlanningService.CreateAuditRiskAsync(seed, manager,
        new(w.EngagementId, "Revenue", "Occurrence", "Synthetic source-linked revenue risk", "Volume",
          SignificanceDecisions.Significant, null, "Focused synthetic routing fixture"));
      Assert.True(risk.Succeeded, risk.Message);
      riskId = risk.Value!.RiskId;
      var positive = await RiskBandService.GetRoutingAsync(seed, manager, w.EngagementId);
      Assert.True(positive.Succeeded, positive.Message);
      Assert.Contains(positive.Value!, x => x.RiskId == riskId);
    }

    var revocation = new RevokePlanningGrantAfterRiskRoutingProjection(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == w.FirmId && x.UserId == manager.UserId &&
        x.Role == "Manager" && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(revocation).Options;
    await using var readDb = new AuditSphereDbContext(options);
    revocation.Arm();

    var result = await RiskBandService.GetRoutingAsync(readDb, manager, w.EngagementId);

    Assert.True(revocation.RoutingUsersLoaded, "Risk rows and routing user labels must be read before the final check.");
    Assert.True(revocation.Fired, "The Manager grant must be revoked during the final routing authorization check.");
    Assert.True(revocation.RevokedGrantCount > 0);
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
    Assert.Null(result.Value);
  }

  private sealed class RevokePlanningGrantAfterRiskRoutingProjection(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, riskRowsLoaded, routingUsersLoaded, fired, revokedGrantCount;
    public bool RoutingUsersLoaded => Volatile.Read(ref routingUsersLoaded) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref riskRowsLoaded, 0);
      Interlocked.Exchange(ref routingUsersLoaded, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains("audit_risks", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref riskRowsLoaded, 1);
      if (Volatile.Read(ref armed) == 1 && Volatile.Read(ref riskRowsLoaded) == 1 &&
          command.CommandText.Contains("users", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref routingUsersLoaded, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && RoutingUsersLoaded &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  [Fact(DisplayName = "Audit planning summary refuses its financial facts after planning authority is revoked")]
  public async Task AuditPlanningSummaryRefusesWhenPlanningGrantIsRevokedAfterProjection()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.Actor("manager", "Manager");
    await using (var seed = new AuditSphereDbContext(pg.Options))
    {
      var materiality = await AuditPlanningService.CreateMaterialityAssessmentAsync(seed, manager,
        new(w.EngagementId, "Revenue", "2026-Q1", "Synthetic revenue benchmark", 1000m, 0.01m, 10m, 5m, 0.5m, null));
      Assert.True(materiality.Succeeded, materiality.Message);
      var positive = await AuditPlanningCompletionService.GetAuditPlanningSummaryAsync(seed, manager, w.EngagementId);
      Assert.True(positive.Succeeded, positive.Message);
      Assert.Equal(10m, positive.Value!.OverallMateriality);
    }

    var revocation = new RevokePlanningGrantAfterSummaryProjection(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == w.FirmId && x.UserId == manager.UserId &&
        x.Role == "Manager" && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(revocation).Options;
    await using var readDb = new AuditSphereDbContext(options);
    revocation.Arm();

    var result = await AuditPlanningCompletionService.GetAuditPlanningSummaryAsync(readDb, manager, w.EngagementId);

    Assert.True(revocation.OpeningBalanceProjectionRead, "The final planning summary query must complete before reauthorization.");
    Assert.True(revocation.Fired, "The Manager grant must be revoked during the final summary authorization check.");
    Assert.True(revocation.RevokedGrantCount > 0);
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
    Assert.Null(result.Value);
  }

  private sealed class RevokePlanningGrantAfterSummaryProjection(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, openingBalanceProjectionRead, fired, revokedGrantCount;
    public bool OpeningBalanceProjectionRead => Volatile.Read(ref openingBalanceProjectionRead) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref openingBalanceProjectionRead, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains("opening_balance_verifications", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref openingBalanceProjectionRead, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && OpeningBalanceProjectionRead &&
          command.CommandText.Contains("role_grants", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }

  [Fact]
  public async Task EngagementOnlyReportingRejectsDistinctApprovedPeriods()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.Actor("manager", "Manager");
    var currentPeriodMapping = await SeedApprovedMappingAsync(pg, w);
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.True((await FinancialStatementDrillDownQuery.GetAsync(db, manager, w.EngagementId)).Succeeded);
    Assert.True((await MaterialityEngineService.GetSourceAsync(db, manager, w.EngagementId)).Succeeded);

    var priorPeriodMapping = await SeedApprovedMappingAsync(pg, w, year: 2025);
    var statements = await FinancialStatementDrillDownQuery.GetAsync(db, manager, w.EngagementId);
    var materiality = await MaterialityEngineService.GetSourceAsync(db, manager, w.EngagementId);
    Assert.Equal((ErrorCodes.GateBlocked, ErrorCodes.GateBlocked), (statements.ErrorCode, materiality.ErrorCode));
    var contexts = await MaterialityEngineService.GetContextsAsync(db, manager, w.EngagementId);
    Assert.True(contexts.Succeeded, contexts.Message);
    Assert.Equal(2, contexts.Value!.Count);

    var current = await MappedTrialBalanceSource.ResolveAsync(db, w.FirmId, w.EngagementId, default, currentPeriodMapping);
    var prior = await MappedTrialBalanceSource.ResolveAsync(db, w.FirmId, w.EngagementId, default, priorPeriodMapping);
    Assert.Equal(currentPeriodMapping, current?.Mapping.Id);
    Assert.Equal(priorPeriodMapping, prior?.Mapping.Id);
    Assert.NotEqual(current?.Dataset.Id, prior?.Dataset.Id);
    Assert.Null(await MappedTrialBalanceSource.ResolveAsync(db, w.FirmId, Guid.NewGuid(), default, currentPeriodMapping));
    Assert.Null(await MappedTrialBalanceSource.ResolveAsync(db, Guid.NewGuid(), w.EngagementId, default, currentPeriodMapping));
    Assert.Null(await MappedTrialBalanceSource.ResolveAsync(db, w.FirmId, w.EngagementId, default, Guid.Empty));

    Assert.Equal(ErrorCodes.AuditPlanning.Invalid,
      (await MaterialityEngineService.GetSourceAsync(db, manager, w.EngagementId, default, Guid.Empty)).ErrorCode);
    Assert.Equal(ErrorCodes.ScopeDenied,
      (await MaterialityEngineService.GetSourceAsync(db, manager, w.EngagementId, default, Guid.NewGuid())).ErrorCode);
    var selected = await MaterialityEngineService.GetSourceAsync(db, manager, w.EngagementId, default, currentPeriodMapping);
    Assert.True(selected.Succeeded, selected.Message);
    var currentSource = current!.Value;
    Assert.Equal((currentPeriodMapping, currentSource.Dataset.Id, currentSource.Mapping.Version, MappedTrialBalanceSource.Digest(currentSource.Dataset)),
      (selected.Value!.MappingVersionId, selected.Value.DatasetId, selected.Value.MappingVersion, selected.Value.DatasetDigest));
    var explicitCalculation = await MaterialityEngineService.CalculateAsync(db, manager,
      new(w.EngagementId, MaterialityBenchmarks.Revenue, null, 1m, 75m, 5m, "Current-period exact planning basis",
        MappingId: currentPeriodMapping, ExpectedDatasetId: selected.Value.DatasetId, ExpectedMappingVersion: selected.Value.MappingVersion,
        ExpectedDatasetDigest: selected.Value.DatasetDigest));
    Assert.True(explicitCalculation.Succeeded, explicitCalculation.Message);
    Assert.Equal(currentPeriodMapping, explicitCalculation.Value!.Calculation.MappingVersionId);
    Assert.True(await MaterialityEngineService.IsAssessmentCurrentAsync(db, w.FirmId, explicitCalculation.Value.AssessmentId));
    var priorSelected = await MaterialityEngineService.GetSourceAsync(db, manager, w.EngagementId, default, priorPeriodMapping);
    Assert.True(priorSelected.Succeeded, priorSelected.Message);
    Assert.Equal(priorPeriodMapping, priorSelected.Value!.MappingVersionId);
    Assert.NotEqual(selected.Value.DatasetId, priorSelected.Value.DatasetId);
    var currentHead = await MaterialityEngineService.GetLatestAsync(db, w.FirmId, w.EngagementId);
    Assert.Equal(MaterialityCalculationStates.Draft, currentHead!.State);
    Assert.Equal(currentPeriodMapping, currentHead.Calculation.MappingVersionId);

    var stalePins = await MaterialityEngineService.CalculateAsync(db, manager,
      new(w.EngagementId, MaterialityBenchmarks.Revenue, null, 1m, 75m, 5m, "Stale reviewed source",
        MappingId: currentPeriodMapping, ExpectedDatasetId: Guid.NewGuid(), ExpectedMappingVersion: selected.Value.MappingVersion,
        ExpectedDatasetDigest: selected.Value.DatasetDigest));
    Assert.Equal(ErrorCodes.StaleRevision, stalePins.ErrorCode);
    Assert.Single(await db.MaterialityCalculations.Where(x => x.EngagementId == w.EngagementId).ToListAsync());
  }

  [Fact]
  public async Task ReviewedMaterialityCommandRetainsTheExactSelectedSource()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.Actor("manager", "Manager");
    var mappingId = await SeedApprovedMappingAsync(pg, w);
    await using var db = new AuditSphereDbContext(pg.Options);
    var selected = await MaterialityEngineService.GetSourceAsync(db, manager, w.EngagementId, default, mappingId);
    Assert.True(selected.Succeeded, selected.Message);

    var fields = new AuditPlanningCommandFields(AuditPlanningActions.CalculateMateriality,
      Calculate: new(MaterialityBenchmarks.Revenue, null, "1.0000", "75.0000", "5.0000", "Reviewed exact reporting context",
        MappingId: mappingId, ExpectedDatasetId: selected.Value!.DatasetId,
        ExpectedMappingVersion: selected.Value.MappingVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ExpectedDatasetDigest: selected.Value.DatasetDigest));
    var read = await AuditPlanningCommandWorkspace.StateAsync(db, manager, w.EngagementId, AuditPlanningActions.CalculateMateriality,
      mappingId: mappingId, expectedDatasetId: selected.Value.DatasetId,
      expectedMappingVersion: selected.Value.MappingVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
      expectedDatasetDigest: selected.Value.DatasetDigest);
    Assert.True(read.Succeeded, read.Message);
    Assert.Equal(mappingId, read.Value!.Source!.MappingId);
    Assert.Equal(selected.Value.DatasetId, read.Value.Source.DatasetId);

    var changedSource = await AuditPlanningCommandWorkspace.StateAsync(db, manager, w.EngagementId,
      AuditPlanningActions.CalculateMateriality, mappingId: mappingId, expectedDatasetId: Guid.NewGuid(),
      expectedMappingVersion: selected.Value.MappingVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
      expectedDatasetDigest: selected.Value.DatasetDigest);
    Assert.Equal(ErrorCodes.StaleRevision, changedSource.ErrorCode);
    var foreignMapping = await AuditPlanningCommandWorkspace.StateAsync(db, manager, w.EngagementId,
      AuditPlanningActions.CalculateMateriality, mappingId: Guid.NewGuid(), expectedDatasetId: selected.Value.DatasetId,
      expectedMappingVersion: selected.Value.MappingVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
      expectedDatasetDigest: selected.Value.DatasetDigest);
    Assert.Equal(ErrorCodes.ScopeDenied, foreignMapping.ErrorCode);

    var request = new AuditPlanningCommandRequest(Guid.NewGuid(), read.Value.ReviewBasis, fields);
    var preview = await AuditPlanningCommandWorkspace.PreviewAsync(db, manager, w.EngagementId, request);
    Assert.True(preview.Succeeded, preview.Message);
    Assert.True(preview.Value!.State.CanProceed, string.Join(';', preview.Value.State.Blockers));
    Assert.Equal(mappingId, preview.Value.State.Source!.MappingId);
    var reviewed = request with { Fields = preview.Value.CanonicalInput, ExpectedRequestHash = preview.Value.RequestHash, Reviewed = true };
    var executed = await AuditPlanningCommandWorkspace.ExecuteAsync(db, manager, w.EngagementId, reviewed);
    Assert.True(executed.Succeeded, executed.Message);
    Assert.Equal(mappingId, executed.Value!.Result.Materiality!.MappingId);
    Assert.Equal(selected.Value.DatasetId, executed.Value.Result.Materiality.DatasetId);
    Assert.Equal(selected.Value.DatasetDigest, executed.Value.Result.Materiality.DatasetDigest);
    Assert.Equal(mappingId, executed.Value.Preview.State.Source!.MappingId);
    Assert.Equal(mappingId, (await MaterialityEngineService.GetLatestAsync(db, w.FirmId, w.EngagementId))!.Calculation.MappingVersionId);
    var receipt = await AuditPlanningCommandWorkspace.LookupAsync(db, manager, w.EngagementId, reviewed.RequestId, reviewed.ExpectedRequestHash);
    Assert.True(receipt.Succeeded, receipt.Message);
    Assert.True(receipt.Value!.Found);
    Assert.Equal(selected.Value.DatasetId, receipt.Value.Receipt!.Result.Materiality!.DatasetId);
  }

  [Fact]
  public async Task Materiality_IsCalculatedFromTheMappedTrialBalance_AndGoesStaleWhenTheSourceIsReplaced()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var preparer = w.Actor("manager", "Manager");
    await using (var db = new AuditSphereDbContext(pg.Options))
      Assert.Equal(ErrorCodes.GateBlocked, (await MaterialityEngineService.GetSourceAsync(db, preparer, w.EngagementId)).ErrorCode);
    await SeedApprovedMappingAsync(pg, w);

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var source = (await MaterialityEngineService.GetSourceAsync(db, preparer, w.EngagementId)).Value!;
      decimal? Amount(string kind, string? code = null) => source.Options.Single(x => x.Kind == kind && x.DestinationCode == code).Amount;
      Assert.Equal(2_000_000m, Amount(MaterialityBenchmarks.Revenue));
      Assert.Equal(550_000m, Amount(MaterialityBenchmarks.ProfitBeforeTax)); // tax line excluded
      Assert.Equal(1_000_000m, Amount(MaterialityBenchmarks.TotalAssets));
      Assert.Equal(700_000m, Amount(MaterialityBenchmarks.NetAssets));
      Assert.Equal(4, source.Options.Count);
      Assert.DoesNotContain(source.Options, x => x.Kind is MaterialityBenchmarks.TotalExpenses or MaterialityBenchmarks.MappedLine);
    }

    Guid assessmentId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.Equal(ErrorCodes.AuditPlanning.Invalid, (await MaterialityEngineService.CalculateAsync(db, preparer,
        new(w.EngagementId, MaterialityBenchmarks.Revenue, null, 5m, 75m, 5m, "Revenue-driven entity"))).ErrorCode); // out of policy
      var result = await MaterialityEngineService.CalculateAsync(db, preparer,
        new(w.EngagementId, MaterialityBenchmarks.Revenue, null, 1m, 75m, 5m, "Revenue-driven trading entity"));
      Assert.True(result.Succeeded, result.Message);
      var calc = result.Value!.Calculation;
      Assert.Equal((2_000_000m, 20_000m, 15_000m, 1_000m), (calc.BenchmarkAmount, calc.PlanningMateriality, calc.TolerableError, calc.SadThreshold));
      Assert.Equal((1, MaterialityCalculator.PolicyVersion), (calc.SourceLineCount, calc.PolicyVersion));
      assessmentId = result.Value.AssessmentId;
      var assessment = await db.MaterialityAssessments.AsNoTracking().SingleAsync(x => x.Id == assessmentId);
      Assert.Equal((20_000m, 15_000m, 1_000m), (assessment.OverallMateriality, assessment.PerformanceMateriality, assessment.ClearlyTrivialThreshold));
    }
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.Equal(ErrorCodes.ScopeDenied, (await AuditPlanningService.ApproveMaterialityAssessmentAsync(db, preparer, assessmentId)).ErrorCode);
      Assert.Equal(ErrorCodes.ScopeDenied, (await AuditPlanningService.ApproveMaterialityAssessmentAsync(db, w.Actor("manager", "Manager"), assessmentId)).ErrorCode);
      Assert.True((await AuditPlanningService.ApproveMaterialityAssessmentAsync(db, w.Actor("partner", "Partner"), assessmentId)).Succeeded);
      Assert.Equal(MaterialityCalculationStates.Approved, (await MaterialityEngineService.GetLatestAsync(db, w.FirmId, w.EngagementId))!.State);
    }
    await using (var immutableDb = new AuditSphereDbContext(pg.Options))
    {
      var approval = await immutableDb.MaterialityApprovals.SingleAsync(x => x.MaterialityAssessmentId == assessmentId);
      approval.ApprovedAt = approval.ApprovedAt.AddSeconds(1);
      var mutation = await Assert.ThrowsAsync<DbUpdateException>(() => immutableDb.SaveChangesAsync());
      var refusal = Assert.IsType<PostgresException>(mutation.InnerException);
      Assert.Equal("55000", refusal.SqlState);
      Assert.Equal("Materiality approvals are immutable evidence.", refusal.MessageText);
    }

    // A replacement approved mapping makes the approved calculation stale; a fresh one bound to the old source cannot be approved.
    Guid draftOnOldSource;
    await using (var db = new AuditSphereDbContext(pg.Options))
      draftOnOldSource = (await MaterialityEngineService.CalculateAsync(db, preparer,
        new(w.EngagementId, MaterialityBenchmarks.TotalAssets, null, 1m, 60m, 3m, "Asset-heavy"))).Value!.AssessmentId;
    await Task.Delay(20);
    await SeedApprovedMappingAsync(pg, w);
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.Equal(MaterialityCalculationStates.Stale, (await MaterialityEngineService.GetLatestAsync(db, w.FirmId, w.EngagementId))!.State);
      Assert.Equal(ErrorCodes.GenerationStale, (await AuditPlanningService.ApproveMaterialityAssessmentAsync(db, w.Actor("partner", "Partner"), draftOnOldSource)).ErrorCode);
      Assert.False(await MaterialityEngineService.IsAssessmentCurrentAsync(db, w.FirmId, assessmentId));
      var completion = await AuditFieldworkService.EvaluateCompletionAsync(db, w.Actor("partner", "Partner"), w.EngagementId);
      Assert.Contains("materiality:stale", completion.Value!.Blockers);
      var calc = await db.MaterialityCalculations.AsNoTracking().FirstAsync();
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"UPDATE materiality_calculations SET planning_materiality = 1 WHERE id = {calc.Id}"));
    }
  }

  [Fact]
  public void MaterialityCalculator_FailsClosedOnLossesAndOutOfPolicyRates()
  {
    MappedBenchmarkLine L(string section, decimal amount, string dest = "X") => new("A", dest, section, amount);
    var loss = MaterialityCalculator.DeriveBenchmark(MaterialityBenchmarks.ProfitBeforeTax, null, [L("INCOME", -100m), L("EXPENSE", 150m)]);
    Assert.Equal(-50m, loss!.Value.Amount);
    Assert.Throws<ArgumentOutOfRangeException>(() => MaterialityCalculator.Calculate(loss.Value.Amount, 2, 5m, 75m, 5m));
    Assert.Null(MaterialityCalculator.DeriveBenchmark(MaterialityBenchmarks.TotalAssets, null, [L("INCOME", -1m)]));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.ProfitBeforeTax, 4.99m, 75m, 5m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.Revenue, 1m, 80m, 5m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.ProfitBeforeTax, 5m, 50m, 1m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.ProfitBeforeTax, 5m, 50m, 3m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.ProfitBeforeTax, 10m, 75m, 5m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.ProfitBeforeTax, 10.01m, 75m, 5m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.TotalAssets, 0.5m, 50m, 3m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.TotalAssets, 1m, 75m, 5m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.TotalAssets, 1.01m, 75m, 5m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.NetAssets, 1m, 50m, 3m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.NetAssets, 2m, 75m, 5m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.NetAssets, 2.01m, 75m, 5m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.Revenue, 0.5m, 50m, 3m));
    Assert.Null(MaterialityCalculator.Validate(MaterialityBenchmarks.Revenue, 2m, 75m, 5m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.TotalExpenses, 1m, 50m, 3m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.MappedLine, 1m, 50m, 3m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.Revenue, 1m, 50m, 2.99m));
    Assert.NotNull(MaterialityCalculator.Validate(MaterialityBenchmarks.Revenue, 1m, 50m, 5.01m));
    Assert.Equal(RiskBands.Green, RiskBandRules.Band(1, 2, false, false));
    Assert.Equal(RiskBands.Amber, RiskBandRules.Band(1, 3, false, false));
    Assert.Equal(RiskBands.Amber, RiskBandRules.Band(2, 2, false, false));
    Assert.Equal(RiskBands.Red, RiskBandRules.Band(2, 3, false, false));
    Assert.Equal(RiskBands.Red, RiskBandRules.Band(1, 1, true, false));
    Assert.Equal(RiskBands.Red, RiskBandRules.Band(1, 1, false, true));
  }

  [Fact]
  public async Task Staffing_MapsFourLevelsToEngagementRoles_AndRiskBandsRouteOwnersAndPartnerReview()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var partner = w.Actor("partner", "Partner");
    var manager = w.Actor("manager", "Manager");
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      // Partner level needs a current independent review; an expired or recorded-only source does not count.
      Assert.True((await ResourcePlanningService.AddCertificationAsync(db, manager, new(w.Users["partner2"].Id, "ACCA", "ACCA", new DateOnly(2020, 1, 1)))).Succeeded);
      Assert.Equal("staffing.certification", (await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["partner2"].Id, StaffingLevels.EngagementPartner))).ErrorCode);
      var partnerCertification = await ResourcePlanningService.AddCertificationAsync(db, manager, new(w.Users["partner2"].Id, "CPA", "AICPA", null));
      var managerCertification = await ResourcePlanningService.AddCertificationAsync(db, manager, new(w.Users["manager"].Id, "ACCA", "ACCA", null));
      Assert.True(partnerCertification.Succeeded);
      Assert.True(managerCertification.Succeeded);
      Assert.Equal("staffing.certification", (await StaffingService.AssignAsync(db, partner,
        new(w.EngagementId, w.Users["partner2"].Id, StaffingLevels.EngagementPartner))).ErrorCode);
      await VerifyCertificationsAsync(db, w, partnerCertification.Value, managerCertification.Value);
    }
    Guid AssignOk(AuditSphereDbContext db, ActorContext actor, string user, string level)
    {
      var result = StaffingService.AssignAsync(db, actor, new(w.EngagementId, w.Users[user].Id, level)).GetAwaiter().GetResult();
      Assert.True(result.Succeeded, $"{user}: {result.Message}");
      return result.Value;
    }
    Guid seniorAssignment;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      AssignOk(db, partner, "partner2", StaffingLevels.EngagementPartner);
      AssignOk(db, partner, "manager", StaffingLevels.AuditManager);
      seniorAssignment = AssignOk(db, manager, "senior", StaffingLevels.SeniorAuditor);
      AssignOk(db, manager, "associate", StaffingLevels.StaffAssociate);
      Assert.Equal("staffing.conflict", (await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["outsider"].Id, StaffingLevels.EngagementPartner))).ErrorCode);
      Assert.Equal(ErrorCodes.ScopeDenied, (await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["partner"].Id, StaffingLevels.SeniorAuditor))).ErrorCode); // self
      Assert.Equal(ErrorCodes.ScopeDenied, (await StaffingService.AssignAsync(db, manager, new(w.EngagementId, w.Users["outsider"].Id, StaffingLevels.EngagementPartner))).ErrorCode);
      Assert.Equal(ErrorCodes.ScopeDenied, (await StaffingService.AssignAsync(db, manager, new(w.EngagementId, w.Users["manager"].Id, StaffingLevels.SeniorAuditor))).ErrorCode);
      var roles = await db.RoleGrants.AsNoTracking().Where(x => x.EngagementId == w.EngagementId && x.RevokedAt == null)
        .ToDictionaryAsync(x => x.UserId, x => x.Role);
      Assert.Equal(("Partner", "Manager", "Senior", "Staff"),
        (roles[w.Users["partner2"].Id], roles[w.Users["manager"].Id], roles[w.Users["senior"].Id], roles[w.Users["associate"].Id]));
      var candidates = await StaffingService.CandidatesAsync(db, partner);
      Assert.Contains(candidates, x => x.UserId == w.Users["manager"].Id && x.Certified);
      Assert.False((await PracticeTimeService.GetBudgetBreakdownAsync(db, partner, w.EngagementId)).Succeeded);
      var list = (await StaffingService.ListAsync(db, w.Actor("senior", "Senior"), w.EngagementId)).Value!;
      Assert.Equal([StaffingLevels.EngagementPartner, StaffingLevels.AuditManager, StaffingLevels.SeniorAuditor, StaffingLevels.StaffAssociate], list.Select(x => x.Level));
      // The Senior grant is engagement-scoped: it never reaches a sibling engagement.
      var sibling = Guid.NewGuid();
      db.Engagements.Add(new AuditSphereOps.Domain.Engagements.Engagement { Id = sibling, FirmId = w.FirmId, PracticeClientId = w.ClientId, Status = "Active", CreatedAt = DateTimeOffset.UtcNow });
      await db.SaveChangesAsync();
      Assert.False((await AuthorizationDecision.AuthorizeAsync(db, w.Actor("senior", "Senior"),
        new AuthorizationRequest(w.FirmId, w.ClientId, sibling, ["Senior"], InternalOnly: true))).Succeeded);
    }

    // Risks: normal-green, normal-amber, significant-red.
    Guid green, amber, red;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      async Task<Guid> Risk(string area, string decision) => (await AuditPlanningService.CreateAuditRiskAsync(db, w.Actor("senior", "Senior"),
        new CreateAuditRiskRequest(w.EngagementId, area, "Existence", $"{area} risk", "Volume", decision, null, "Substantive testing"))).Value!.RiskId;
      green = await Risk("Prepayments", SignificanceDecisions.Normal);
      amber = await Risk("Inventory", SignificanceDecisions.Normal);
      red = await Risk("Revenue", SignificanceDecisions.Significant);
    }
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var senior = w.Actor("senior", "Senior");
      Assert.True((await RiskBandService.AssessAsync(db, senior, new(green, 1, 2, false, "Low volume"))).Succeeded);
      Assert.True((await RiskBandService.AssessAsync(db, senior, new(amber, 2, 2, false, "Moderate"))).Succeeded);
      Assert.True((await RiskBandService.AssessAsync(db, w.Actor("partner2", "Partner"), new(red, 1, 1, false, "Presumed fraud risk in revenue"))).Succeeded);
      var routing = (await RiskBandService.GetRoutingAsync(db, senior, w.EngagementId)).Value!.ToDictionary(x => x.RiskId);
      Assert.Equal((RiskBands.Green, RiskBands.Amber, RiskBands.Red), (routing[green].Band, routing[amber].Band, routing[red].Band));
      Assert.True(routing[red].PartnerReviewRequired);

      // Owner levels: associate may own green but not amber; red needs a manager.
      Assert.True((await RiskBandService.AssignOwnerAsync(db, manager, green, w.Users["associate"].Id)).Succeeded);
      Assert.Equal(ErrorCodes.GateBlocked, (await RiskBandService.AssignOwnerAsync(db, manager, amber, w.Users["associate"].Id)).ErrorCode);
      Assert.True((await RiskBandService.AssignOwnerAsync(db, manager, amber, w.Users["senior"].Id)).Succeeded);
      Assert.Equal(ErrorCodes.GateBlocked, (await RiskBandService.AssignOwnerAsync(db, manager, red, w.Users["senior"].Id)).ErrorCode);
      Assert.True((await RiskBandService.AssignOwnerAsync(db, manager, red, w.Users["manager"].Id)).Succeeded);

      // Partner review: the assessing partner cannot clear; a manager cannot; the other partner can.
      Assert.Contains($"risk:{red}:red-partner-review", (await AuditFieldworkService.EvaluateCompletionAsync(db, w.Actor("partner", "Partner"), w.EngagementId)).Value!.Blockers);
      Assert.Equal(ErrorCodes.ScopeDenied, (await RiskBandService.PartnerClearAsync(db, w.Actor("partner2", "Partner"), red, "Reviewed")).ErrorCode);
      Assert.Equal(ErrorCodes.ScopeDenied, (await RiskBandService.PartnerClearAsync(db, manager, red, "Reviewed")).ErrorCode);
      Assert.True((await RiskBandService.PartnerClearAsync(db, partner, red, "Revenue cut-off and journal testing are sufficient.")).Succeeded);
      Assert.DoesNotContain((await AuditFieldworkService.EvaluateCompletionAsync(db, partner, w.EngagementId)).Value!.Blockers, x => x.StartsWith($"risk:{red}", StringComparison.Ordinal));

      // No bypass by editing colour: an inconsistent band or significance is rejected by the database.
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
        INSERT INTO risk_band_assessments (id, firm_id, client_id, engagement_id, risk_id, likelihood_score, magnitude_score, significant, fraud_risk, band, rule_version, rationale, assessed_by_user_id, assessed_at)
        VALUES ({Guid.NewGuid()}, {w.FirmId}, {w.ClientId}, {w.EngagementId}, {red}, 1, 1, false, false, 'GREEN', 'x', 'bypass', {w.Users["senior"].Id}, now())
        """));
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
        INSERT INTO risk_band_assessments (id, firm_id, client_id, engagement_id, risk_id, likelihood_score, magnitude_score, significant, fraud_risk, band, rule_version, rationale, assessed_by_user_id, assessed_at)
        VALUES ({Guid.NewGuid()}, {w.FirmId}, {w.ClientId}, {w.EngagementId}, {amber}, 3, 3, false, false, 'AMBER', 'x', 'bypass', {w.Users["senior"].Id}, now())
        """));
    }

    // Revoking staffing removes the engagement role and invalidates the session.
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var epoch = (await db.Users.AsNoTracking().SingleAsync(x => x.Id == w.Users["senior"].Id)).SessionEpoch;
      var retainedOwner = await db.RiskOwnerAssignments.AsNoTracking().SingleAsync(x => x.RiskId == amber);
      Assert.True((await StaffingService.RevokeAsync(db, manager, seniorAssignment)).Succeeded);
      var completion = await AuditFieldworkService.EvaluateCompletionAsync(db, partner, w.EngagementId);
      Assert.True(completion.Succeeded, completion.Message);
      var afterRevoke = await RiskBandService.GetRoutingAsync(db, manager, w.EngagementId);
      Assert.True(afterRevoke.Succeeded, afterRevoke.Message);
      var amberRouting = Assert.Single(afterRevoke.Value!, x => x.RiskId == amber);
      Assert.True(completion.Value!.Blockers.Contains($"risk:{amber}:amber-owner") &&
        amberRouting.OwnerName is null && amberRouting.OwnerLevel is null,
        $"Revoked owner must not satisfy current routing/completion. Owner={amberRouting.OwnerName}/{amberRouting.OwnerLevel}; blockers={string.Join(',', completion.Value.Blockers)}");
      var history = await db.RiskOwnerAssignments.AsNoTracking().SingleAsync(x => x.Id == retainedOwner.Id);
      Assert.Equal((retainedOwner.OwnerUserId, retainedOwner.OwnerStaffingLevel, retainedOwner.AssignedByUserId, retainedOwner.AssignedAt),
        (history.OwnerUserId, history.OwnerStaffingLevel, history.AssignedByUserId, history.AssignedAt));
      Assert.False(await db.RoleGrants.AnyAsync(x => x.UserId == w.Users["senior"].Id && x.EngagementId == w.EngagementId && x.RevokedAt == null));
      Assert.True((await db.Users.AsNoTracking().SingleAsync(x => x.Id == w.Users["senior"].Id)).SessionEpoch > epoch);
      var lowerAssignment = await StaffingService.AssignAsync(db, manager,
        new(w.EngagementId, w.Users["senior"].Id, StaffingLevels.StaffAssociate));
      Assert.True(lowerAssignment.Succeeded, lowerAssignment.Message);
      Assert.Null(Assert.Single((await RiskBandService.GetRoutingAsync(db, manager, w.EngagementId)).Value!, x => x.RiskId == amber).OwnerName);
      Assert.Contains($"risk:{amber}:amber-owner", (await AuditFieldworkService.EvaluateCompletionAsync(db, partner, w.EngagementId)).Value!.Blockers);
      Assert.Equal(ErrorCodes.GateBlocked, (await RiskBandService.AssignOwnerAsync(db, manager, amber, w.Users["senior"].Id)).ErrorCode);
      Assert.True((await StaffingService.RevokeAsync(db, manager, lowerAssignment.Value)).Succeeded);
      Assert.True((await StaffingService.AssignAsync(db, manager,
        new(w.EngagementId, w.Users["senior"].Id, StaffingLevels.SeniorAuditor))).Succeeded);
      Assert.True((await RiskBandService.AssignOwnerAsync(db, manager, amber, w.Users["senior"].Id)).Succeeded);
      var restored = Assert.Single((await RiskBandService.GetRoutingAsync(db, manager, w.EngagementId)).Value!, x => x.RiskId == amber);
      Assert.Equal((w.Users["senior"].DisplayName, StaffingLevels.Label(StaffingLevels.SeniorAuditor)), (restored.OwnerName, restored.OwnerLevel));
      Assert.DoesNotContain($"risk:{amber}:amber-owner", (await AuditFieldworkService.EvaluateCompletionAsync(db, partner, w.EngagementId)).Value!.Blockers);
      Assert.Equal(2, await db.RiskOwnerAssignments.CountAsync(x => x.RiskId == amber));
      // A now-invalid latest assignment must not resurrect an older, still-qualified owner.
      Assert.True((await RiskBandService.AssignOwnerAsync(db, partner, amber, w.Users["manager"].Id)).Succeeded);
      var managerStaffing = await db.EngagementStaffAssignments.AsNoTracking().SingleAsync(x =>
        x.EngagementId == w.EngagementId && x.UserId == w.Users["manager"].Id && x.RevokedAt == null);
      Assert.True((await StaffingService.RevokeAsync(db, partner, managerStaffing.Id)).Succeeded);
      var latestRevoked = Assert.Single((await RiskBandService.GetRoutingAsync(db, partner, w.EngagementId)).Value!, x => x.RiskId == amber);
      Assert.Null(latestRevoked.OwnerName);
      Assert.Null(latestRevoked.OwnerLevel);
      var finalCompletion = (await AuditFieldworkService.EvaluateCompletionAsync(db, partner, w.EngagementId)).Value!;
      Assert.Contains($"risk:{amber}:amber-owner", finalCompletion.Blockers);
      Assert.Contains($"risk:{red}:red-owner", finalCompletion.Blockers);
      Assert.DoesNotContain($"risk:{red}:red-partner-review", finalCompletion.Blockers);
      Assert.Equal(3, await db.RiskOwnerAssignments.CountAsync(x => x.RiskId == amber));
      Assert.Single(await db.RiskPartnerClearances.Where(x => x.RiskId == red).ToListAsync());
    }
  }

  [Fact]
  public async Task ResourceGrid_ShowsCapacityUnavailabilityAndOverAllocation_AndBudgetsReconcileByPhaseAndRiskArea()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var partner = w.Actor("partner", "Partner");
    var manager = w.Actor("manager", "Manager");
    var week = new DateOnly(2026, 10, 4); // Sunday, the first day of the firm week
    Guid leaveId;
    Guid holidayId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.True((await ResourcePlanningService.SaveProfileAsync(db, manager, new(w.Users["senior"].Id, "Audit", "ifrs, sampling, IFRS", 2400, 80m))).Succeeded);
      leaveId = (await ResourcePlanningService.AddAvailabilityAsync(db, manager, new(w.Users["senior"].Id, week.AddDays(1), week.AddDays(2), "LEAVE", 480))).Value;
      holidayId = (await ResourcePlanningService.AddAvailabilityAsync(db, manager, new(w.Users["senior"].Id, week.AddDays(3), week.AddDays(3), "PUBLIC_HOLIDAY", 480))).Value;
      Assert.Equal(ErrorCodes.GateBlocked, (await ResourcePlanningService.SetAllocationAsync(db, manager, new(w.EngagementId, w.Users["senior"].Id, week, 1800,
        BudgetPhases.Fieldwork, "Revenue"))).ErrorCode);
      Assert.True((await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["senior"].Id, StaffingLevels.SeniorAuditor))).Succeeded);
      Assert.True((await ResourcePlanningService.SetAllocationAsync(db, manager, new(w.EngagementId, w.Users["senior"].Id, week.AddDays(3), 1800,
        BudgetPhases.Fieldwork, "Revenue"))).Succeeded);
      Assert.Equal(ErrorCodes.ScopeDenied, (await ResourcePlanningService.SaveProfileAsync(db, w.Actor("associate", "Staff"), new(w.Users["associate"].Id, "Audit", "", 2400, 80m))).ErrorCode);
    }
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      foreach (var (date, weeks) in new[] { (DateOnly.MinValue, 1), (DateOnly.MaxValue, 1), (week, 0), (week, 13) })
      {
        var refused = await ResourcePlanningService.GetGridAsync(db, manager, date, weeks);
        Assert.Equal("resource.invalid-range", refused.ErrorCode);
      }
      foreach (var supportedWeek in new[] { new DateOnly(1, 1, 7), new DateOnly(9999, 12, 19) })
      {
        var edgeGrid = await ResourcePlanningService.GetGridAsync(db, manager, supportedWeek, 1);
        Assert.True(edgeGrid.Succeeded, edgeGrid.Message);
        Assert.Equal(supportedWeek, edgeGrid.Value!.FirstWeek);
      }
      var allocationCount = await db.StaffAllocations.CountAsync();
      foreach (var invalidDate in new[] { DateOnly.MinValue, DateOnly.MaxValue })
      {
        var refused = await ResourcePlanningService.SetAllocationAsync(db, manager,
          new(w.EngagementId, w.Users["senior"].Id, invalidDate, 60, BudgetPhases.Fieldwork, "Revenue"));
        Assert.Equal("resource.invalid-range", refused.ErrorCode);
      }
      Assert.Equal(allocationCount, await db.StaffAllocations.CountAsync());
      var grid = (await ResourcePlanningService.GetGridAsync(db, manager, week, 2)).Value!;
      var row = grid.Rows.Single(x => x.UserId == w.Users["senior"].Id);
      Assert.Equal(["IFRS", "SAMPLING"], row.Skills);
      Assert.Equal(new[]
      {
        new ResourceAvailabilityView(leaveId, week.AddDays(1), week.AddDays(2), "LEAVE", 480),
        new ResourceAvailabilityView(holidayId, week.AddDays(3), week.AddDays(3), "PUBLIC_HOLIDAY", 480)
      }, row.Availability);
      var first = row.Weeks[0];
      Assert.Equal((week, 960, 1440, 1800, true), (first.WeekStart, first.CapacityMinutes, first.UnavailableMinutes, first.PlannedMinutes, first.OverAllocated));
      Assert.Equal(187.5m, first.PlannedUtilizationPercent);
      Assert.Equal((2400, 0, false), (row.Weeks[1].CapacityMinutes, row.Weeks[1].PlannedMinutes, row.Weeks[1].OverAllocated));
      var noProfile = grid.Rows.Single(x => x.UserId == w.Users["associate"].Id);
      Assert.False(noProfile.HasProfile);
      Assert.Null(noProfile.Weeks[0].PlannedUtilizationPercent); // no capacity, so no invented utilization
    }

    // Budget by phase and risk area, reconciled to approved time.
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      foreach (var (role, rate) in new[] { ("Senior", 500m), ("Manager", 750m) })
      {
        var card = (await PracticeTimeService.ReviseRateCardAsync(db, manager, new(role, "AUDIT", "QAR", rate))).Value;
        Assert.True((await PracticeTimeService.ApproveRateCardAsync(db, partner, card)).Succeeded);
      }
      var budget = await PracticeTimeService.ReviseBudgetAsync(db, manager, new(w.EngagementId, "QAR",
      [
        new("Senior", "AUDIT", 600, BudgetPhases.Planning, "Revenue"),
        new("Senior", "AUDIT", 1200, BudgetPhases.Fieldwork, "Revenue"),
        new("Senior", "AUDIT", 900, BudgetPhases.Fieldwork, "Inventory"),
        new("Manager", "AUDIT", 300, BudgetPhases.Completion)
      ]));
      Assert.True(budget.Succeeded, budget.Message);
      Assert.Equal("time.invalid", (await PracticeTimeService.ReviseBudgetAsync(db, manager, new(w.EngagementId, "QAR", [new("Senior", "AUDIT", 60, "LUNCH")]))).ErrorCode);
      Assert.True((await PracticeTimeService.ApproveBudgetAsync(db, partner, budget.Value)).Succeeded);
      var task = (await PracticeTimeService.CreateTaskAsync(db, manager, new("Revenue cut-off", w.ClientId, w.EngagementId, w.Users["senior"].Id,
        Phase: BudgetPhases.Fieldwork, RiskArea: "Revenue"))).Value;
      var senior = w.Actor("senior", "Senior");
      var entry = await PracticeTimeService.SaveTimeDraftAsync(db, senior, new(task, new DateOnly(2026, 10, 6), 540, 240, "Senior", "AUDIT", Currency: "QAR"));
      Assert.True(entry.Succeeded, entry.Message);
      Assert.True((await PracticeTimeService.SubmitTimeAsync(db, senior, entry.Value)).Succeeded);
      Assert.True((await PracticeTimeService.ApproveTimeAsync(db, manager, entry.Value)).Succeeded);
    }
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var breakdown = (await PracticeTimeService.GetBudgetBreakdownAsync(db, manager, w.EngagementId)).Value!;
      var fieldworkRevenue = breakdown.Rows.Single(x => x.Phase == BudgetPhases.Fieldwork && x.RiskArea == "Revenue");
      Assert.Equal((1200, 10_000m, 240, 2_000m), (fieldworkRevenue.ForecastMinutes, fieldworkRevenue.ForecastCost, fieldworkRevenue.ActualMinutes, fieldworkRevenue.ActualCost));
      Assert.Equal(breakdown.ForecastMinutes, breakdown.Rows.Sum(x => x.ForecastMinutes));
      Assert.Equal(breakdown.ForecastCost, breakdown.Rows.Sum(x => x.ForecastCost));
      Assert.Equal(breakdown.ActualMinutes, breakdown.Rows.Sum(x => x.ActualMinutes));
      Assert.Equal(breakdown.ActualCost, breakdown.Rows.Sum(x => x.ActualCost));
      Assert.Equal((3000, 240), (breakdown.ForecastMinutes, breakdown.ActualMinutes));
      var grid = (await ResourcePlanningService.GetGridAsync(db, manager, week, 1)).Value!;
      Assert.Equal(240, grid.Rows.Single(x => x.UserId == w.Users["senior"].Id).Weeks[0].ApprovedActualMinutes);
    }
  }

  [Theory]
  [InlineData(false, true, ErrorCodes.ScopeDenied)]
  [InlineData(false, false, ErrorCodes.GenerationStale)]
  [InlineData(true, true, ErrorCodes.ScopeDenied)]
  [InlineData(true, false, ErrorCodes.GenerationStale)]
  public async Task ResourcePlanningRead_RevokedAuthorityAfterFinalReadReturnsNoProjection(
    bool readWorkspace, bool revokeGrant, string expectedError)
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.Actor("manager", "Manager");
    var interceptor = new RevokePlanningReadAuthority(pg, w.FirmId, manager.UserId, readWorkspace, revokeGrant);
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(interceptor).Options;

    async Task<(int Profiles, int Certifications, int Availability, int Allocations, int TimeEntries)> ResourceCountsAsync()
    {
      await using var counts = new AuditSphereDbContext(pg.Options);
      return (await counts.StaffProfiles.CountAsync(), await counts.StaffCertifications.CountAsync(),
        await counts.StaffAvailabilities.CountAsync(), await counts.StaffAllocations.CountAsync(),
        await counts.TimeEntries.CountAsync());
    }

    var before = await ResourceCountsAsync();
    await using (var db = new AuditSphereDbContext(options))
    {
      if (readWorkspace)
      {
        var result = await ResourcePlanningWorkspaceQuery.GetAsync(db, manager, new DateOnly(2026, 10, 4), 1);
        Assert.Equal(1, interceptor.Calls);
        Assert.False(result.Succeeded);
        Assert.Equal(expectedError, result.ErrorCode);
        Assert.Null(result.Value);
      }
      else
      {
        var result = await ResourcePlanningService.GetGridAsync(db, manager, new DateOnly(2026, 10, 4), 1);
        Assert.Equal(1, interceptor.Calls);
        Assert.False(result.Succeeded);
        Assert.Equal(expectedError, result.ErrorCode);
        Assert.Null(result.Value);
      }
    }
    Assert.Equal(1, interceptor.Calls);
    Assert.Equal(before, await ResourceCountsAsync());
  }

  private sealed class RevokePlanningReadAuthority(
    ITestPostgresDatabase pg, Guid firmId, Guid userId, bool readWorkspace, bool revokeGrant) : DbCommandInterceptor
  {
    private int matchingReads;
    private int interleaved;
    public int Calls => Volatile.Read(ref matchingReads);

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
      DbDataReader result, CancellationToken cancellationToken = default)
    {
      var targetRead = readWorkspace
        ? command.CommandText.Contains("engagements", StringComparison.Ordinal) &&
          command.CommandText.Contains("LIMIT", StringComparison.OrdinalIgnoreCase)
        : command.CommandText.Contains("time_entries", StringComparison.Ordinal);
      if (!targetRead) return result;
      Interlocked.Increment(ref matchingReads);
      if (Interlocked.CompareExchange(ref interleaved, 1, 0) != 0) return result;
      await using var change = new AuditSphereDbContext(pg.Options);
      var affected = revokeGrant
        ? await change.RoleGrants.Where(x => x.FirmId == firmId && x.UserId == userId && x.Role == "Manager" &&
            x.ClientId == null && x.EngagementId == null && x.RevokedAt == null)
          .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, DateTimeOffset.UtcNow), cancellationToken)
        : await change.Users.Where(x => x.FirmId == firmId && x.Id == userId)
          .ExecuteUpdateAsync(s => s.SetProperty(x => x.SessionEpoch, x => x.SessionEpoch + 1), cancellationToken);
      if (affected != 1) throw new InvalidOperationException("The planning-read authority interleaving did not update exactly one row.");
      return result;
    }
  }

  [Fact]
  public async Task ResourcePlanningReadsRequireThePlanningRoleOnTheFirmWideGrant()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var senior = w.Users["senior"];
    var actor = w.Actor("senior", "Manager");
    await using var db = new AuditSphereDbContext(pg.Options);
    db.RoleGrants.AddRange(Grant(w.FirmId, senior, "Manager", w.ClientId), Grant(w.FirmId, senior, "Staff"));
    await db.SaveChangesAsync();

    var deniedGrid = await ResourcePlanningService.GetGridAsync(db, actor, new DateOnly(2026, 10, 4), 1);
    Assert.False(deniedGrid.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, deniedGrid.ErrorCode);
    Assert.Null(deniedGrid.Value);
    var deniedWorkspace = await ResourcePlanningWorkspaceQuery.GetAsync(db, actor, new DateOnly(2026, 10, 4), 1);
    Assert.False(deniedWorkspace.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, deniedWorkspace.ErrorCode);
    Assert.Null(deniedWorkspace.Value);

    db.RoleGrants.Add(Grant(w.FirmId, senior, "Manager"));
    await db.SaveChangesAsync();
    var grid = await ResourcePlanningService.GetGridAsync(db, actor, new DateOnly(2026, 10, 4), 1);
    Assert.True(grid.Succeeded, grid.Message);
    Assert.Contains(grid.Value!.Rows, x => x.UserId == senior.Id);
    var workspace = await ResourcePlanningWorkspaceQuery.GetAsync(db, actor, new DateOnly(2026, 10, 4), 1);
    Assert.True(workspace.Succeeded, workspace.Message);
    Assert.Contains(workspace.Value!.Grid.Rows, x => x.UserId == senior.Id);
    Assert.Contains(workspace.Value.Engagements, x => x.Id == w.EngagementId);
  }

  [Fact]
  public void FsliRiskBandRules_PureCalculator_EnforcesThresholdsAndQualitativeTriggers()
  {
    // STE 2.1 §4.2.4 & Fixture F05:
    // TE = 37,500, PM = 50,000
    const decimal te = 37_500m;
    const decimal pm = 50_000m;

    // Green: |balance| < TE
    Assert.Equal(RiskBands.Green, FsliRiskBandRules.Band(10_000m, te, pm));
    Assert.Equal(RiskBands.Green, FsliRiskBandRules.Band(-10_000m, te, pm));
    Assert.Equal(RiskBands.Green, FsliRiskBandRules.Band(37_499.99m, te, pm));

    // Amber: TE <= |balance| <= PM
    Assert.Equal(RiskBands.Amber, FsliRiskBandRules.Band(37_500m, te, pm));
    Assert.Equal(RiskBands.Amber, FsliRiskBandRules.Band(-37_500m, te, pm));
    Assert.Equal(RiskBands.Amber, FsliRiskBandRules.Band(45_000m, te, pm));
    Assert.Equal(RiskBands.Amber, FsliRiskBandRules.Band(50_000m, te, pm));
    Assert.Equal(RiskBands.Amber, FsliRiskBandRules.Band(-50_000m, te, pm));

    // Red: |balance| > PM
    Assert.Equal(RiskBands.Red, FsliRiskBandRules.Band(50_000.01m, te, pm));
    Assert.Equal(RiskBands.Red, FsliRiskBandRules.Band(-60_000m, te, pm));
    Assert.Equal(RiskBands.Red, FsliRiskBandRules.Band(100_000m, te, pm));

    // Qualitative triggers always override low balance to Red
    Assert.Equal(RiskBands.Red, FsliRiskBandRules.Band(5_000m, te, pm, criticalEstimate: true));
    Assert.Equal(RiskBands.Red, FsliRiskBandRules.Band(5_000m, te, pm, highInherentRisk: true));
    Assert.Equal(RiskBands.Red, FsliRiskBandRules.Band(5_000m, te, pm, significantRisk: true));
    Assert.Equal(RiskBands.Red, FsliRiskBandRules.Band(5_000m, te, pm, fraudRisk: true));

    // Invalid parameters throw ArgumentException
    Assert.Throws<ArgumentException>(() => FsliRiskBandRules.Band(10_000m, 0m, pm));
    Assert.Throws<ArgumentException>(() => FsliRiskBandRules.Band(10_000m, te, 0m));
    Assert.Throws<ArgumentException>(() => FsliRiskBandRules.Band(10_000m, 60_000m, 50_000m)); // TE > PM

    // Minimum staffing ranks
    Assert.Equal(1, FsliRiskBandRules.MinimumExecutorRank(RiskBands.Green));
    Assert.Equal(2, FsliRiskBandRules.MinimumExecutorRank(RiskBands.Amber));
    Assert.Equal(3, FsliRiskBandRules.MinimumExecutorRank(RiskBands.Red));

    Assert.Equal(2, FsliRiskBandRules.MinimumReviewerRank(RiskBands.Green));
    Assert.Equal(3, FsliRiskBandRules.MinimumReviewerRank(RiskBands.Amber));
    Assert.Equal(4, FsliRiskBandRules.MinimumReviewerRank(RiskBands.Red));
  }

  [Fact]
  public async Task AuditProcedure_ExecutionAndReviewStaffingRanks_EnforcesRiskBandRules()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var partner = w.Actor("partner", "Partner");
    var partner2 = w.Actor("partner2", "Partner");
    var manager = w.Actor("manager", "Manager");
    var senior = w.Actor("senior", "Senior");
    var associate = w.Actor("associate", "Staff");

    // Add certifications and staffing assignments
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var partnerCertification = await ResourcePlanningService.AddCertificationAsync(db, manager, new(w.Users["partner2"].Id, "CPA", "AICPA", null));
      var managerCertification = await ResourcePlanningService.AddCertificationAsync(db, manager, new(w.Users["manager"].Id, "ACCA", "ACCA", null));
      Assert.True(partnerCertification.Succeeded);
      Assert.True(managerCertification.Succeeded);
      await VerifyCertificationsAsync(db, w, partnerCertification.Value, managerCertification.Value);
      Assert.True((await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["partner2"].Id, StaffingLevels.EngagementPartner))).Succeeded);
      Assert.True((await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["manager"].Id, StaffingLevels.AuditManager))).Succeeded);
      Assert.True((await StaffingService.AssignAsync(db, manager, new(w.EngagementId, w.Users["senior"].Id, StaffingLevels.SeniorAuditor))).Succeeded);
      Assert.True((await StaffingService.AssignAsync(db, manager, new(w.EngagementId, w.Users["associate"].Id, StaffingLevels.StaffAssociate))).Succeeded);
    }

    // Publish and adopt program
    Guid procedureId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var pub = await AuditProgramTestHelpers.PublishAsync(db, partner, new PublishAuditProgramRequest("2026.1", AuditProgramCatalog.SourceHash));
      Assert.True(pub.Succeeded);
      var adopt = await AuditProgramService.AdoptAsync(db, partner, new AdoptAuditProgramRequest(w.EngagementId, pub.Value!.ProgramVersionId));
      Assert.True(adopt.Succeeded);
      var proc = await db.AuditProcedures.FirstAsync(x => x.EngagementId == w.EngagementId);
      procedureId = proc.Id;
      Assert.True((await AuditProgramTestHelpers.MarkApplicableAsync(db, partner, proc.Id)).Succeeded);
    }

    // Create a Red risk and assess it
    Guid redRiskId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var r = await AuditPlanningService.CreateAuditRiskAsync(db, senior,
        new CreateAuditRiskRequest(w.EngagementId, "Revenue", "Completeness", "Presumed fraud in revenue recognition", "Volume", SignificanceDecisions.Significant, null, "Detailed testing"));
      Assert.True(r.Succeeded);
      redRiskId = r.Value!.RiskId;
      var assess = await RiskBandService.AssessAsync(db, partner, new AssessRiskBandRequest(redRiskId, 1, 1, true, "Presumed fraud risk"));
      Assert.True(assess.Succeeded);
      var routing = (await RiskBandService.GetRoutingAsync(db, senior, w.EngagementId)).Value!.Single(x => x.RiskId == redRiskId);
      Assert.Equal(RiskBands.Red, routing.Band);

      // Link procedure to the Red risk
      var link = await AuditProgramService.LinkRiskAsync(db, partner, procedureId, redRiskId);
      Assert.True(link.Succeeded);

      // Substantive execution of the Red procedure requires the approved planning basis (STE-REM-04):
      // sealed balanced TB, approved mapping and materiality via the real commands, approved
      // independently by partner2.
      await PlanningBasisSeed.EstablishAsync(db, w.FirmId, w.ClientId, w.EngagementId, partner, partner2);
    }

    // Associate attempts to execute Red procedure -> Rejected (minimum executor rank is 3 - Manager)
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var submitAssoc = await AuditProgramService.SubmitResultAsync(db, associate,
        new SubmitProcedureResultRequest(procedureId, 1, "Tested revenue", "{\"result\":\"PASS\"}", ["ref:rev-1"], "Conclusion"));
      Assert.Equal(ErrorCodes.ScopeDenied, submitAssoc.ErrorCode);
      Assert.Contains("requires execution by Audit Manager or above", submitAssoc.Message);

      // Senior attempts to execute Red procedure -> Rejected
      var submitSenior = await AuditProgramService.SubmitResultAsync(db, senior,
        new SubmitProcedureResultRequest(procedureId, 1, "Tested revenue", "{\"result\":\"PASS\"}", ["ref:rev-1"], "Conclusion"));
      Assert.Equal(ErrorCodes.ScopeDenied, submitSenior.ErrorCode);
      Assert.Contains("requires execution by Audit Manager or above", submitSenior.Message);

      // Manager executes Red procedure -> Succeeded!
      var submitMgr = await AuditProgramService.SubmitResultAsync(db, manager,
        new SubmitProcedureResultRequest(procedureId, 1, "Tested revenue thoroughly", "{\"result\":\"PASS\"}", ["ref:rev-1"], "Conclusion confirmed"));
      Assert.True(submitMgr.Succeeded, submitMgr.Message);

      // Senior attempts to review Red procedure -> Rejected (minimum reviewer rank is 4 - Partner)
      var revSenior = await AuditProgramService.ReviewResultAsync(db, senior, new(submitMgr.Value!.AuditProcedureResultId, "REVIEWED", null));
      Assert.Equal(ErrorCodes.ScopeDenied, revSenior.ErrorCode);

      // Partner2 reviews Red procedure -> Succeeded!
      var revPartner = await AuditProgramService.ReviewResultAsync(db, partner2, new(submitMgr.Value!.AuditProcedureResultId, "REVIEWED", null));
      Assert.True(revPartner.Succeeded, revPartner.Message);
    }
  }

  [Fact]
  public async Task FieldworkOnSeparateFslisRunsInParallelForDifferentStaffWithoutInterference()
  {
    // STE J23: assigned staff work different FSLI areas of one engagement at the same time. Each result is recorded
    // against its own procedure and preparer, and neither submission blocks or overwrites the other.
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var partner = w.Actor("partner", "Partner");
    var partner2 = w.Actor("partner2", "Partner");
    var manager = w.Actor("manager", "Manager");
    var senior = w.Actor("senior", "Senior");
    var associate = w.Actor("associate", "Staff");
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var partnerCertification = await ResourcePlanningService.AddCertificationAsync(db, manager, new(w.Users["partner2"].Id, "CPA", "AICPA", null));
      var managerCertification = await ResourcePlanningService.AddCertificationAsync(db, manager, new(w.Users["manager"].Id, "ACCA", "ACCA", null));
      Assert.True(partnerCertification.Succeeded);
      Assert.True(managerCertification.Succeeded);
      await VerifyCertificationsAsync(db, w, partnerCertification.Value, managerCertification.Value);
      Assert.True((await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["partner2"].Id, StaffingLevels.EngagementPartner))).Succeeded);
      Assert.True((await StaffingService.AssignAsync(db, partner, new(w.EngagementId, w.Users["manager"].Id, StaffingLevels.AuditManager))).Succeeded);
      Assert.True((await StaffingService.AssignAsync(db, manager, new(w.EngagementId, w.Users["senior"].Id, StaffingLevels.SeniorAuditor))).Succeeded);
      Assert.True((await StaffingService.AssignAsync(db, manager, new(w.EngagementId, w.Users["associate"].Id, StaffingLevels.StaffAssociate))).Succeeded);
    }

    Guid cashProcedure, receivablesProcedure;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var published = await AuditProgramTestHelpers.PublishAsync(db, partner, new PublishAuditProgramRequest("2026.1", AuditProgramCatalog.SourceHash));
      Assert.True(published.Succeeded, published.Message);
      Assert.True((await AuditProgramService.AdoptAsync(db, partner, new AdoptAuditProgramRequest(w.EngagementId, published.Value!.ProgramVersionId))).Succeeded);
      // Section 2 is Cash & Bank and section 3 is Receivables in the adopted program.
      cashProcedure = (await db.AuditProcedures.AsNoTracking().Where(x => x.EngagementId == w.EngagementId && x.SourceProcedureId.StartsWith("AWP-02-"))
        .OrderBy(x => x.SourceProcedureId).FirstAsync()).Id;
      receivablesProcedure = (await db.AuditProcedures.AsNoTracking().Where(x => x.EngagementId == w.EngagementId && x.SourceProcedureId.StartsWith("AWP-03-"))
        .OrderBy(x => x.SourceProcedureId).FirstAsync()).Id;
      foreach (var id in new[] { cashProcedure, receivablesProcedure })
        Assert.True((await AuditProgramTestHelpers.MarkApplicableAsync(db, partner, id)).Succeeded);
      await PlanningBasisSeed.EstablishAsync(db, w.FirmId, w.ClientId, w.EngagementId, partner, partner2);
    }

    async Task<(bool Succeeded, string? Message)> SubmitAsync(ActorContext actor, Guid procedureId, string area)
    {
      await using var db = new AuditSphereDbContext(pg.Options);
      var result = await AuditProgramService.SubmitResultAsync(db, actor,
        new SubmitProcedureResultRequest(procedureId, 1, $"Tested {area}", "{\"result\":\"PASS\"}", [$"ref:{area}"], $"{area} conclusion"));
      return (result.Succeeded, result.Message);
    }
    var outcomes = await Task.WhenAll(SubmitAsync(senior, cashProcedure, "cash"), SubmitAsync(associate, receivablesProcedure, "receivables"));
    Assert.All(outcomes, x => Assert.True(x.Succeeded, x.Message));

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var results = await db.AuditProcedureResults.AsNoTracking().Where(x => x.EngagementId == w.EngagementId).ToListAsync();
      Assert.Equal(2, results.Count);
      Assert.Equal(w.Users["senior"].Id, results.Single(x => x.AuditProcedureId == cashProcedure).PreparedByUserId);
      Assert.Equal(w.Users["associate"].Id, results.Single(x => x.AuditProcedureId == receivablesProcedure).PreparedByUserId);
      Assert.All(results, x => Assert.Equal(AuditProcedureResultStatuses.Submitted, x.Status));
      var procedures = await db.AuditProcedures.AsNoTracking().Where(x => x.Id == cashProcedure || x.Id == receivablesProcedure).ToListAsync();
      Assert.All(procedures, p => Assert.Equal(1L, p.CurrentResultRevision));
    }
  }
}

