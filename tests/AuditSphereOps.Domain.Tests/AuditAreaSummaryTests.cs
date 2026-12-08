using AuditSphereOps.Application.Audit;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace AuditSphereOps.Domain.Tests;

/// <summary>T061-T072 area summary: one parameterized read over each substantive audit
/// area reporting workpapers, sampling, cut-off, matching, confirmations and differences.</summary>
[Trait("Profile", "Database")]
public sealed class AuditAreaSummaryTests
{
  [Fact(DisplayName = "Area summary reports each substantive area and rejects unsupported codes")]
  public async Task AreaSummary_ReportsCoveragePerArea()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var fixture = await PlanningSeed.CreateAsync(pg, role: "Partner");
    var scope = fixture.Primary;

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var program = await AuditProgramTestHelpers.PublishAsync(db, scope.Actor,
        new PublishAuditProgramRequest("2026.5", AuditProgramCatalog.SourceHash));
      Assert.True((await AuditProgramService.AdoptAsync(db, scope.Actor,
        new AdoptAuditProgramRequest(scope.EngagementId, program.Value!.ProgramVersionId))).Succeeded);
    }

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      // Every substantive area resolves to its source section and the right procedure set.
      var cash = await AuditAreaSummaryQuery.GetAreaSummaryAsync(db, scope.Actor, scope.EngagementId, AuditAreaCodes.CashBank);
      Assert.True(cash.Succeeded, cash.Message);
      Assert.Equal(2, cash.Value!.SectionNumber);
      Assert.Equal("Cash & Bank", cash.Value.SectionTitle);
      Assert.Equal(8, cash.Value.ProcedureCount);
      Assert.Equal(0, cash.Value.ApplicableProcedureCount); // decisions not yet taken
      Assert.Empty(cash.Value.Assessments);
      Assert.Equal(0, cash.Value.SelectionCount);
      Assert.Equal(0, cash.Value.CutOffRecordedCount);
      Assert.False(cash.Value.WorkpapersReviewed);
      Assert.All(cash.Value.Procedures, p => Assert.StartsWith("AWP-02-", p.SourceProcedureId));

      var receivables = await AuditAreaSummaryQuery.GetAreaSummaryAsync(db, scope.Actor, scope.EngagementId, AuditAreaCodes.Receivables);
      Assert.Equal(3, receivables.Value!.SectionNumber);
      Assert.Equal(9, receivables.Value.ProcedureCount);
      Assert.All(receivables.Value.Procedures, p => Assert.StartsWith("AWP-03-", p.SourceProcedureId));

      var tax = await AuditAreaSummaryQuery.GetAreaSummaryAsync(db, scope.Actor, scope.EngagementId, AuditAreaCodes.TaxStatutory);
      Assert.Equal(13, tax.Value!.SectionNumber);
      Assert.Equal("Tax & Statutory Liabilities", tax.Value.SectionTitle);

      // The mapping covers every declared area exactly once.
      Assert.Equal(AuditAreaCodes.All.Count, AuditAreaCodes.SectionByArea.Count);
      Assert.All(AuditAreaCodes.All, code => Assert.True(AuditAreaCodes.SectionByArea.ContainsKey(code)));

      // Unsupported codes and unknown engagements are refused before any read.
      var unsupported = await AuditAreaSummaryQuery.GetAreaSummaryAsync(db, scope.Actor, scope.EngagementId, "NOT_AN_AREA");
      Assert.False(unsupported.Succeeded);
      Assert.Equal(ErrorCodes.Accounting.MappingInvalid, unsupported.ErrorCode);
      var unknown = await AuditAreaSummaryQuery.GetAreaSummaryAsync(db, scope.Actor, Guid.NewGuid(), AuditAreaCodes.CashBank);
      Assert.False(unknown.Succeeded);
      Assert.Equal(ErrorCodes.ScopeDenied, unknown.ErrorCode);

      // The actor's grant covers only the primary engagement, so the sibling is denied.
      var sibling = await AuditAreaSummaryQuery.GetAreaSummaryAsync(db, scope.Actor, fixture.Other.EngagementId, AuditAreaCodes.CashBank);
      Assert.False(sibling.Succeeded);
      Assert.Equal(ErrorCodes.ScopeDenied, sibling.ErrorCode);

      var revocation = new RevokeAreaSummaryGrantAfterProcedureRows(async () =>
      {
        await using var revoke = new AuditSphereDbContext(pg.Options);
        return await revoke.RoleGrants.Where(x => x.FirmId == scope.FirmId && x.UserId == scope.Actor.UserId &&
          x.Role == "Partner" && x.ClientId == scope.ClientId && x.EngagementId == scope.EngagementId &&
          x.RevokedAt == null).ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
      });
      var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(revocation).Options;
      await using var revocationRead = new AuditSphereDbContext(options);
      revocation.Arm();
      var revokedSummary = await AuditAreaSummaryQuery.GetAreaSummaryAsync(
        revocationRead, scope.Actor, scope.EngagementId, AuditAreaCodes.CashBank);
      Assert.True(revocation.ProcedureRowsLoaded,
        "The area procedures must be loaded before revoking their engagement grant.");
      Assert.True(revocation.Fired, "The grant must be revoked while the area summary is loading related evidence.");
      Assert.Equal(1, revocation.RevokedGrantCount);
      Assert.False(revokedSummary.Succeeded);
      Assert.Equal(ErrorCodes.ScopeDenied, revokedSummary.ErrorCode);
      Assert.Null(revokedSummary.Value);
    }
  }

  private sealed class RevokeAreaSummaryGrantAfterProcedureRows(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed, procedureRowsLoaded, fired, revokedGrantCount;
    public bool ProcedureRowsLoaded => Volatile.Read(ref procedureRowsLoaded) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref procedureRowsLoaded, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      var sql = command.CommandText;
      if (Volatile.Read(ref armed) == 1 &&
          sql.Contains("audit_procedures", StringComparison.OrdinalIgnoreCase) &&
          sql.Contains("source_section_number", StringComparison.OrdinalIgnoreCase))
        Interlocked.Exchange(ref procedureRowsLoaded, 1);
      return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result,
      CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && ProcedureRowsLoaded &&
          command.CommandText.Contains("audit_area_assessments", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        Volatile.Write(ref revokedGrantCount, await revoke());
      return result;
    }
  }
}
