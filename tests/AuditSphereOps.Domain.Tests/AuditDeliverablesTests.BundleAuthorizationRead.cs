using System.Data.Common;
using AuditSphereOps.Application.Completion;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AuditSphereOps.Domain.Tests;

public sealed partial class AuditDeliverablesTests
{
  [Fact]
  [Trait("CompletionUnit", "WU-015")]
  public async Task BundleState_DeniesWhenEngagementAuthorityIsRevokedAfterBundleRowsAreRead()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var world = await SeedAsync(pg);
    var manager = world.A("manager", "Manager");
    Guid managerGrantId;
    await using (var setup = new AuditSphereDbContext(pg.Options))
      managerGrantId = await setup.RoleGrants.AsNoTracking().Where(x => x.FirmId == world.FirmId &&
          x.UserId == manager.UserId && x.Role == "Manager" && x.ClientId == world.ClientId &&
          x.EngagementId == world.EngagementId && x.RevokedAt == null)
        .Select(x => x.Id).SingleAsync();

    var interceptor = new RevokeBundleReadAuthorityAfterRows(async () =>
    {
      await using var revoker = new AuditSphereDbContext(pg.Options);
      var revoked = await RoleAdministrationService.RevokeRoleGrantAsync(revoker,
        world.A("administrator", "Administrator"), new(managerGrantId, Reason: "Synthetic read-fence regression."));
      Assert.True(revoked.Succeeded, revoked.Message);
    });
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(interceptor).Options;
    await using var db = new AuditSphereDbContext(options);
    var state = await AuditDeliverableService.BundleStateAsync(db, manager, world.EngagementId);

    Assert.True(interceptor.Fired, "The test must revoke the scoped role after the bundle list query returns.");
    Assert.False(state.Succeeded);
    Assert.Equal(ErrorCodes.GenerationStale, state.ErrorCode);
  }

  private sealed class RevokeBundleReadAuthorityAfterRows(Func<Task> revoke) : DbCommandInterceptor
  {
    private int fired;
    public bool Fired => Volatile.Read(ref fired) == 1;

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
      DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (command.CommandText.Contains("commercial_deliverable_bundles", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
        await revoke();
      return result;
    }
  }
}
