using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Testing;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Api.Tests;

public static class ApiTestDatabaseTemplateWarmup
{
  public static async Task<string[]> PrepareAsync()
  {
    await using var database = await OwnedPostgresDatabase.CreateAsync("API-TEMPLATE-WARMUP");
    await using var db = new AuditSphereDbContext(database.Options);

    if (!await db.Database.CanConnectAsync())
      throw new InvalidOperationException("The complete-migration PostgreSQL template cannot connect.");

    var migrations = db.Database.GetMigrations().ToArray();
    var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
    if (!migrations.SequenceEqual(applied, StringComparer.Ordinal))
      throw new InvalidOperationException("The PostgreSQL test template does not contain every applied migration.");

    return applied;
  }
}

public sealed class ApiTestDatabaseTemplateWarmupTests
{
  [Fact]
  public async Task CompleteMigrationTemplateClonesAllAppliedMigrations()
  {
    Assert.NotEmpty(await ApiTestDatabaseTemplateWarmup.PrepareAsync());
  }
}
