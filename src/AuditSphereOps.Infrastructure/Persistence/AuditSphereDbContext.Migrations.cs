using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Infrastructure.Persistence;

public sealed partial class AuditSphereDbContext
{
  private const string MigrationAssemblyName = "AuditSphereOps.Migrations";

  protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
  {
    // Keep historical migration sources out of Infrastructure while every API, Worker and test context
    // resolves the same migration assembly without taking a compile-time dependency from Infrastructure.
    optionsBuilder.UseNpgsql(npgsql => npgsql.MigrationsAssembly(MigrationAssemblyName));
  }
}
