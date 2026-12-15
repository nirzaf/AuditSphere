using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Microsoft365;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Domain.Tests;

// ND-02 / §8: authorization is decided inside commands from current stored state,
// never by the presentation layer. Synthetic firms/clients/users prove cross-scope
// denial through the same code path that real commands use.
[Trait("Profile", "Database")]
public sealed class AuthorizationDecisionTests
{
  [Fact]
  public async Task OversightAccessEvidence_IsImmutableAndDoesNotFlushUnrelatedChanges()
  {
    await using var f = await TenantAdministrationFixture.CreateAsync();
    var requestId = Guid.NewGuid();
    var target = new AdministratorOversightAccessTarget("firm-finance.read", "FIRM");
    await using (var query = f.Db())
    {
      var client = await query.PracticeClients.SingleAsync(x => x.Id == f.ClientId);
      client.LegalName = "UNPUBLISHED QUERY EDIT";
      Assert.Equal(AdministratorOversightAccessEvidence.Unavailable,
        (await AdministratorOversightAccessEvidence.RecordAsync(query, f.AdminActor, requestId, target)).ErrorCode);
      await using var writer = f.Db();
      var first = await AdministratorOversightAccessEvidence.RecordAsync(writer, f.AdminActor, requestId, target);
      Assert.True(first.Succeeded, first.Message);
      var replay = await AdministratorOversightAccessEvidence.RecordAsync(writer, f.AdminActor, requestId, target);
      Assert.Equal(first.Value, replay.Value);
      Assert.Equal(ErrorCodes.IdempotencyConflict, (await AdministratorOversightAccessEvidence.RecordAsync(
        writer, f.AdminActor, requestId, target with { Operation = "firm-books.read" })).ErrorCode);
      Assert.True(query.ChangeTracker.HasChanges());
    }
    await using var verify = f.Db();
    Assert.NotEqual("UNPUBLISHED QUERY EDIT", (await verify.PracticeClients.SingleAsync(x => x.Id == f.ClientId)).LegalName);
    Assert.Single(await verify.AdministratorOversightAccessEvents.ToListAsync());
    var update = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => verify.Database.ExecuteSqlRawAsync(
      "UPDATE administrator_oversight_access_events SET operation = 'changed'"));
    Assert.Equal("55000", update.SqlState);
    var delete = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => verify.Database.ExecuteSqlRawAsync(
      "DELETE FROM administrator_oversight_access_events"));
    Assert.Equal("55000", delete.SqlState);
    var truncate = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => verify.Database.ExecuteSqlRawAsync(
      "TRUNCATE administrator_oversight_access_events"));
    Assert.Equal("55000", truncate.SqlState);
  }

  [Fact]
  public async Task OversightAccessHistory_IsFirmScopedPagedAndCurrentWithoutRecursiveEvents()
  {
    await using var f = await TenantAdministrationFixture.CreateAsync();
    await using var db = f.Db();
    var otherFirm = Guid.NewGuid();
    var other = TenantAdministrationFixture.User(otherFirm, f.TenantId, "other@example.test", "Other firm administrator");
    db.FirmSafetyStates.Add(new AuditSphereOps.Domain.Completion.FirmSafetyState { Id = otherFirm });
    db.Users.Add(other);
    db.RoleGrants.Add(new RoleGrant { Id = Guid.NewGuid(), FirmId = otherFirm, UserId = other.Id,
      Role = "Administrator", GrantedByUserId = other.Id, GrantedAt = DateTimeOffset.UtcNow });
    await db.SaveChangesAsync();
    for (var n = 0; n < 26; n++)
      Assert.True((await AdministratorOversightAccessEvidence.RecordAsync(db, f.AdminActor,
        Guid.NewGuid(), new("firm-finance.read", "FIRM"))).Succeeded);
    Assert.True((await AdministratorOversightAccessEvidence.RecordAsync(db,
      new(other.Id, otherFirm, other.SessionEpoch, ["Administrator"]), Guid.NewGuid(), new("firm-books.read", "FIRM"))).Succeeded);
    var page = (await AdministratorOversightAccessEvidence.PageAsync(db, f.AdminActor)).Value!;
    Assert.Equal(25, page.Items.Count);
    Assert.True(page.HasMore);
    Assert.All(page.Items, x => Assert.Equal(f.Admin.Id, x.ActorUserId));
    var tail = (await AdministratorOversightAccessEvidence.PageAsync(db, f.AdminActor, page.Before, page.BeforeId)).Value!;
    Assert.Single(tail.Items);
    Assert.False(tail.HasMore);
    Assert.DoesNotContain(tail.Items[0].Id, page.Items.Select(x => x.Id));
    Assert.False(db.AdministratorOversightObserved);
    Assert.Equal(27, await db.AdministratorOversightAccessEvents.CountAsync());
    Assert.Equal(ErrorCodes.ScopeDenied, (await AdministratorOversightAccessEvidence.PageAsync(db,
      f.AdminActor with { SessionEpoch = f.AdminActor.SessionEpoch + 1 })).ErrorCode);
    var revoked = await RoleAdministrationService.RevokeRoleGrantAsync(db, f.SecondAdminActor,
      new((await db.RoleGrants.SingleAsync(x => x.UserId == f.Admin.Id && x.Role == "Administrator")).Id,
        Reason: "Remove oversight history access"));
    Assert.True(revoked.Succeeded, revoked.Message);
    Assert.Equal(ErrorCodes.ScopeDenied, (await AdministratorOversightAccessEvidence.PageAsync(db, f.AdminActor)).ErrorCode);
    await using var invalidWriter = f.Db();
    invalidWriter.AdministratorOversightAccessEvents.Add(new AdministratorOversightAccessEvent
    {
      Id = Guid.NewGuid(), FirmId = f.FirmId, ActorUserId = other.Id, SessionEpoch = other.SessionEpoch,
      RequestId = Guid.NewGuid(), Operation = "firm-finance.read", ResourceKind = "FIRM", AuthorizedAt = DateTimeOffset.UtcNow
    });
    var foreignActor = await Assert.ThrowsAsync<DbUpdateException>(() => invalidWriter.SaveChangesAsync());
    Assert.Equal("23503", Assert.IsType<Npgsql.PostgresException>(foreignActor.InnerException).SqlState);
  }

  private sealed record Scope(Guid FirmId, Guid ClientId, Guid EngagementId, Guid DatasetId);

  private static async Task<Scope> SeedScopeAsync(
    AuditSphereDbContext db, Guid firmId, string clientName, bool professionalWorkBlocked = false)
  {
    var clientId = Guid.NewGuid();
    var engagementId = Guid.NewGuid();
    var datasetId = Guid.NewGuid();
    db.PracticeClients.Add(new PracticeClient
    {
      Id = clientId, FirmId = firmId, LegalName = clientName, CreatedAt = DateTimeOffset.UtcNow
    });
    db.Engagements.Add(new Engagement
    {
      Id = engagementId, FirmId = firmId, PracticeClientId = clientId,
      ProfessionalWorkBlocked = professionalWorkBlocked, CreatedAt = DateTimeOffset.UtcNow
    });
    if (!await db.FirmSafetyStates.AnyAsync(f => f.Id == firmId))
      db.FirmSafetyStates.Add(new AuditSphereOps.Domain.Completion.FirmSafetyState { Id = firmId });
    db.ClientSafetyStates.Add(new AuditSphereOps.Domain.Completion.ClientSafetyState
      { Id = clientId, FirmId = firmId });
    db.TrialBalanceDatasets.Add(new TrialBalanceDataset
    {
      Id = datasetId, FirmId = firmId, ClientId = clientId, EngagementId = engagementId,
      Currency = "QAR", ImportedAt = DateTimeOffset.UtcNow,
      ImportState = TrialBalanceImportStates.Sealed
    });
    await db.SaveChangesAsync();
    return new Scope(firmId, clientId, engagementId, datasetId);
  }

  private static async Task<AppUser> SeedUserAsync(
    AuditSphereDbContext db, Guid firmId, string kind = "Staff", bool disabled = false)
  {
    var user = new AppUser
    {
      Id = Guid.NewGuid(), FirmId = firmId,
      Subject = "sub-" + Guid.NewGuid().ToString("N"),
      TenantId = "tenant-" + Guid.NewGuid().ToString("N"),
      Email = $"user-{Guid.NewGuid():N}@example.test",
      DisplayName = "Synthetic User",
      UserKind = kind, Disabled = disabled, SessionEpoch = 1,
      CreatedAt = DateTimeOffset.UtcNow
    };
    db.Users.Add(user);
    await db.SaveChangesAsync();
    return user;
  }

  private static async Task GrantAsync(
    AuditSphereDbContext db, Guid firmId, Guid userId, string role,
    Guid? clientId = null, Guid? engagementId = null, Guid? grantedBy = null)
  {
    db.RoleGrants.Add(new RoleGrant
    {
      Id = Guid.NewGuid(), FirmId = firmId, UserId = userId, Role = role,
      ClientId = clientId, EngagementId = engagementId,
      GrantedAt = DateTimeOffset.UtcNow, GrantedByUserId = grantedBy ?? userId
    });
    await db.SaveChangesAsync();
  }

  private static ActorContext Actor(AppUser user, params string[] roles) =>
    new(user.Id, user.FirmId, user.SessionEpoch, roles);

  [Fact]
  public async Task FirmAdministration_RequiresExplicitUnscopedAdministratorGrant()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope scope;
    AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      scope = await SeedScopeAsync(db, firmId, "ADMIN CLIENT");
      user = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, user.Id, "Administrator", scope.ClientId);
    }

    await using var query = new AuditSphereDbContext(pg.Options);
    var adapter = new OperationContextAdapter(query);
    var scoped = await AuthorizationDecision.AuthorizeAsync(adapter, Actor(user, "Administrator"),
      new AuthorizationRequest(firmId, RequiredRoles: ["Administrator"], InternalOnly: true, RequireFirmWide: true));
    Assert.False(scoped.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, scoped.ErrorCode);

    await GrantAsync(query, firmId, user.Id, "Administrator");
    var firmWide = await AuthorizationDecision.AuthorizeAsync(adapter, Actor(user, "Administrator"),
      new AuthorizationRequest(firmId, RequiredRoles: ["Administrator"], InternalOnly: true, RequireFirmWide: true));
    Assert.True(firmWide.Succeeded);
  }

  [Theory]
  [InlineData("Administrator")]
  [InlineData("FinanceManager")]
  public async Task FirmWidePrivilege_CannotBeAssembledFromDifferentScopedGrants(string scopedPrivilegedRole)
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope scope;
    AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      scope = await SeedScopeAsync(db, firmId, "MIXED GRANT CLIENT");
      user = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, user.Id, "Staff");
      await GrantAsync(db, firmId, user.Id, scopedPrivilegedRole, scope.ClientId);
    }

    await using var query = new AuditSphereDbContext(pg.Options);
    var adapter = new OperationContextAdapter(query);
    var firmWide = await AuthorizationDecision.AuthorizeAsync(adapter, Actor(user, "Staff", scopedPrivilegedRole),
      new AuthorizationRequest(firmId, RequiredRoles: [scopedPrivilegedRole], InternalOnly: true, RequireFirmWide: true));
    Assert.False(firmWide.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, firmWide.ErrorCode);

    var clientScoped = await AuthorizationDecision.AuthorizeAsync(adapter, Actor(user, "Staff", scopedPrivilegedRole),
      new AuthorizationRequest(firmId, ClientId: scope.ClientId, RequiredRoles: [scopedPrivilegedRole], InternalOnly: true));
    Assert.True(clientScoped.Succeeded);
  }

  [Fact]
  public async Task FirmWideGrant_CanReadOwnDataset_ThroughCommand()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope scope;
    AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      scope = await SeedScopeAsync(db, firmId, "CLIENT A");
      user = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, user.Id, "Staff");
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var result = await TrialBalanceDatasetQuery.GetDatasetAsync(
      new OperationContextAdapter(query), Actor(user, "Staff"), scope.DatasetId);
    Assert.True(result.Succeeded);
    Assert.Equal(scope.DatasetId, result.Value!.Id);
  }

  [Fact]
  public async Task EngagementGrantMustMatchItsStoredClientParent()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope clientA;
    Scope clientB;
    AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      clientA = await SeedScopeAsync(db, firmId, "CLIENT A");
      clientB = await SeedScopeAsync(db, firmId, "CLIENT B");
      user = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, user.Id, "Staff", clientA.ClientId, clientB.EngagementId);
    }

    await using var query = new AuditSphereDbContext(pg.Options);
    var result = await AuthorizationDecision.AuthorizeAsync(query, Actor(user, "Staff"),
      new AuthorizationRequest(firmId, clientB.ClientId, clientB.EngagementId, ["Staff"], InternalOnly: true));
    Assert.False(result.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, result.ErrorCode);
  }

  [Fact]
  public async Task CrossFirm_DatasetRead_IsDenied()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    Scope a; Scope b; AppUser userA;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      a = await SeedScopeAsync(db, Guid.NewGuid(), "FIRM A CLIENT");
      b = await SeedScopeAsync(db, Guid.NewGuid(), "FIRM B CLIENT");
      userA = await SeedUserAsync(db, a.FirmId);
      await GrantAsync(db, a.FirmId, userA.Id, "Staff");
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var cross = await TrialBalanceDatasetQuery.GetDatasetAsync(
      new OperationContextAdapter(query), Actor(userA, "Staff"), b.DatasetId);
    Assert.False(cross.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, cross.ErrorCode);
  }

  [Fact]
  public async Task CrossClient_GrantForOtherClient_IsDenied()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope a; Scope b; AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      a = await SeedScopeAsync(db, firmId, "CLIENT A");
      b = await SeedScopeAsync(db, firmId, "CLIENT B");
      user = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, user.Id, "Staff", a.ClientId);
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var denied = await TrialBalanceDatasetQuery.GetDatasetAsync(
      new OperationContextAdapter(query), Actor(user, "Staff"), b.DatasetId);
    Assert.False(denied.Succeeded);
    var allowed = await TrialBalanceDatasetQuery.GetDatasetAsync(
      new OperationContextAdapter(query), Actor(user, "Staff"), a.DatasetId);
    Assert.True(allowed.Succeeded);
  }

  [Fact]
  public async Task EngagementScopedGrant_CoversOnlyItsEngagement()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope a; Scope b; AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      a = await SeedScopeAsync(db, firmId, "CLIENT A");
      // Second engagement under the same client proves engagement scoping, not client scoping.
      b = new Scope(firmId, a.ClientId, Guid.NewGuid(), Guid.NewGuid());
      db.Engagements.Add(new Engagement
      {
        Id = b.EngagementId, FirmId = firmId, PracticeClientId = a.ClientId,
        CreatedAt = DateTimeOffset.UtcNow
      });
      db.TrialBalanceDatasets.Add(new TrialBalanceDataset
      {
        Id = b.DatasetId, FirmId = firmId, ClientId = a.ClientId, EngagementId = b.EngagementId,
        Currency = "QAR", ImportedAt = DateTimeOffset.UtcNow,
        ImportState = TrialBalanceImportStates.Sealed
      });
      await db.SaveChangesAsync();
      user = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, user.Id, "Staff", a.ClientId, a.EngagementId);
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var denied = await TrialBalanceDatasetQuery.GetDatasetAsync(
      new OperationContextAdapter(query), Actor(user, "Staff"), b.DatasetId);
    Assert.False(denied.Succeeded);
    var allowed = await TrialBalanceDatasetQuery.GetDatasetAsync(
      new OperationContextAdapter(query), Actor(user, "Staff"), a.DatasetId);
    Assert.True(allowed.Succeeded);
  }

  [Fact]
  public async Task DisabledUser_AndStaleSession_AreDenied()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope scope; AppUser disabled; AppUser stale;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      scope = await SeedScopeAsync(db, firmId, "CLIENT A");
      disabled = await SeedUserAsync(db, firmId, disabled: true);
      await GrantAsync(db, firmId, disabled.Id, "Staff");
      stale = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, stale.Id, "Staff");
      stale.SessionEpoch = 2;
      await db.SaveChangesAsync();
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var adapter = new OperationContextAdapter(query);
    var deniedDisabled = await TrialBalanceDatasetQuery.GetDatasetAsync(
      adapter, Actor(disabled, "Staff"), scope.DatasetId);
    Assert.False(deniedDisabled.Succeeded);
    // Actor presents the pre-disable epoch captured before the bump.
    var deniedStale = await TrialBalanceDatasetQuery.GetDatasetAsync(
      adapter, new ActorContext(stale.Id, stale.FirmId, 1, ["Staff"]), scope.DatasetId);
    Assert.False(deniedStale.Succeeded);
    Assert.Equal(ErrorCodes.GenerationStale, deniedStale.ErrorCode);
  }

  [Fact]
  public async Task MissingGrant_OrMissingRole_IsDenied()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope scope; AppUser nogt; AppUser wrong;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      scope = await SeedScopeAsync(db, firmId, "CLIENT A");
      nogt = await SeedUserAsync(db, firmId);
      wrong = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, wrong.Id, "Staff", scope.ClientId);
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var adapter = new OperationContextAdapter(query);
    Assert.False((await TrialBalanceDatasetQuery.GetDatasetAsync(
      adapter, Actor(nogt, "Staff"), scope.DatasetId)).Succeeded);
    var firmRequest = new AuthorizationRequest(firmId, InternalOnly: true);
    Assert.Equal(ErrorCodes.ScopeDenied,
      (await AuthorizationDecision.AuthorizeAsync(adapter, Actor(nogt, "Staff"), firmRequest)).ErrorCode);
    Assert.Equal(ErrorCodes.GenerationStale, (await AuthorizationDecision.AuthorizeAsync(adapter,
      Actor(nogt, "Staff") with { SessionEpoch = 0 }, firmRequest)).ErrorCode);
    var roleDenied = await AuthorizationDecision.AuthorizeAsync(adapter,
      Actor(wrong, "Staff"),
      new AuthorizationRequest(firmId, scope.ClientId, scope.EngagementId, ["Partner"]));
    Assert.False(roleDenied.Succeeded);
    var roleAllowed = await AuthorizationDecision.AuthorizeAsync(adapter,
      Actor(wrong, "Staff"),
      new AuthorizationRequest(firmId, scope.ClientId, scope.EngagementId, ["Staff"]));
    Assert.True(roleAllowed.Succeeded);
  }

  [Fact]
  public async Task UnreleasedHold_BlocksProfessionalWork_ButNotPlainReads()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope scope; AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      scope = await SeedScopeAsync(db, firmId, "CLIENT A");
      user = await SeedUserAsync(db, firmId);
      await GrantAsync(db, firmId, user.Id, "Staff");
      db.EngagementHolds.Add(new EngagementHold
      {
        Id = Guid.NewGuid(), FirmId = firmId, EngagementId = scope.EngagementId,
        HoldKind = "Acceptance", Reason = "synthetic", CreatedAt = DateTimeOffset.UtcNow
      });
      await db.SaveChangesAsync();
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var adapter = new OperationContextAdapter(query);
    var blocked = await AuthorizationDecision.AuthorizeAsync(adapter, Actor(user, "Staff"),
      new AuthorizationRequest(firmId, scope.ClientId, scope.EngagementId, null, false, true));
    Assert.False(blocked.Succeeded);
    Assert.Equal(ErrorCodes.GateBlocked, blocked.ErrorCode);
    var read = await TrialBalanceDatasetQuery.GetDatasetAsync(adapter, Actor(user, "Staff"), scope.DatasetId);
    Assert.True(read.Succeeded);
  }

  [Fact]
  public async Task ClientUser_IsDenied_InternalOnlyTargets()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var firmId = Guid.NewGuid();
    Scope scope; AppUser client;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      scope = await SeedScopeAsync(db, firmId, "CLIENT A");
      client = await SeedUserAsync(db, firmId, kind: "Client");
      await GrantAsync(db, firmId, client.Id, "ClientUser", scope.ClientId);
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var adapter = new OperationContextAdapter(query);
    var internalDenied = await AuthorizationDecision.AuthorizeAsync(adapter,
      Actor(client, "ClientUser"),
      new AuthorizationRequest(firmId, scope.ClientId, scope.EngagementId, null, true));
    Assert.False(internalDenied.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, (await AuthorizationDecision.AuthorizeAsync(adapter,
      Actor(client, "Staff"), new AuthorizationRequest(firmId, InternalOnly: true))).ErrorCode);
  }

  [Fact]
  public async Task GuessedDatasetId_DoesNotDiscloseExistence()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    AppUser user;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var scope = await SeedScopeAsync(db, Guid.NewGuid(), "CLIENT A");
      user = await SeedUserAsync(db, scope.FirmId);
      await GrantAsync(db, scope.FirmId, user.Id, "Staff");
    }
    await using var query = new AuditSphereDbContext(pg.Options);
    var guessed = await TrialBalanceDatasetQuery.GetDatasetAsync(
      new OperationContextAdapter(query), Actor(user, "Staff"), Guid.NewGuid());
    Assert.False(guessed.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, guessed.ErrorCode);
  }

  [Fact]
  public async Task DuplicateIdentityBinding_IsRejected()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    await using var db = new AuditSphereDbContext(pg.Options);
    var firmId = Guid.NewGuid();
    db.Users.Add(new AppUser
    {
      Id = Guid.NewGuid(), FirmId = firmId, Subject = "same-sub", TenantId = "same-tenant",
      Email = "a@example.test", DisplayName = "A", CreatedAt = DateTimeOffset.UtcNow
    });
    await db.SaveChangesAsync();
    db.Users.Add(new AppUser
    {
      Id = Guid.NewGuid(), FirmId = firmId, Subject = "same-sub", TenantId = "same-tenant",
      Email = "b@example.test", DisplayName = "B", CreatedAt = DateTimeOffset.UtcNow
    });
    await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
  }

  [Fact]
  public async Task OrphanGrant_OrphanEngagement_AndEngagementGrantWithoutClient_AreRejected()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var user = await SeedUserAsync(db, Guid.NewGuid());
      db.RoleGrants.Add(new RoleGrant
      {
        Id = Guid.NewGuid(), FirmId = user.FirmId, UserId = user.Id, Role = "Staff",
        ClientId = Guid.NewGuid(), GrantedAt = DateTimeOffset.UtcNow, GrantedByUserId = user.Id
      });
      await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.Engagements.Add(new Engagement
      {
        Id = Guid.NewGuid(), FirmId = Guid.NewGuid(), PracticeClientId = Guid.NewGuid(),
        CreatedAt = DateTimeOffset.UtcNow
      });
      await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var scope = await SeedScopeAsync(db, Guid.NewGuid(), "CLIENT A");
      var user = await SeedUserAsync(db, scope.FirmId);
      db.RoleGrants.Add(new RoleGrant
      {
        Id = Guid.NewGuid(), FirmId = scope.FirmId, UserId = user.Id, Role = "Staff",
        EngagementId = scope.EngagementId, GrantedAt = DateTimeOffset.UtcNow, GrantedByUserId = user.Id
      });
      await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
  }

  // Minimal adapter: the decision service operates on the persistence boundary,
  // so commands never depend on the concrete DbContext type directly.
  private sealed class OperationContextAdapter(AuditSphereDbContext db)
    : AuditSphereOps.Application.Operations.IAuditSphereDbContext
  {
    public bool AdministratorOversightObserved { get => db.AdministratorOversightObserved; set => db.AdministratorOversightObserved = value; }
    public DbSet<AdministratorOversightAccessEvent> AdministratorOversightAccessEvents => db.AdministratorOversightAccessEvents;
    public DbSet<AcceptanceQuestionEvidenceAction> AcceptanceQuestionEvidenceActions => db.AcceptanceQuestionEvidenceActions;
    public DbSet<AcceptanceScoringRuleSetRevision> AcceptanceScoringRuleSetRevisions => db.Set<AcceptanceScoringRuleSetRevision>();
    public DbSet<AcceptanceScoringRuleSetDecision> AcceptanceScoringRuleSetDecisions => db.Set<AcceptanceScoringRuleSetDecision>();
    public DbSet<UnlistedServiceRouteRequest> UnlistedServiceRouteRequests => db.Set<UnlistedServiceRouteRequest>();
    public DbSet<UnlistedServiceRouteDecision> UnlistedServiceRouteDecisions => db.Set<UnlistedServiceRouteDecision>();
    public DbSet<AuditSphereOps.Domain.Completion.DurableOperation> DurableOperations => db.DurableOperations;
    public DbSet<AuditSphereOps.Domain.Completion.OperationAttempt> OperationAttempts => db.OperationAttempts;
    public DbSet<AuditSphereOps.Domain.Completion.OperationEvent> OperationEvents => db.OperationEvents;
    public DbSet<AuditSphereOps.Domain.Completion.FirmSafetyState> FirmSafetyStates => db.FirmSafetyStates;
    public DbSet<AuditSphereOps.Domain.Completion.RecoverySession> RecoverySessions => db.RecoverySessions;
    public DbSet<AuditSphereOps.Domain.Completion.ClientSafetyState> ClientSafetyStates => db.ClientSafetyStates;
    public DbSet<TrialBalanceDataset> TrialBalanceDatasets => db.TrialBalanceDatasets;
    public DbSet<AuditSphereOps.Domain.Accounting.TrialBalanceImportBatch> TrialBalanceImportBatches => db.TrialBalanceImportBatches;
    public DbSet<AuditSphereOps.Domain.Accounting.TrialBalanceRow> TrialBalanceRows => db.TrialBalanceRows;
    public DbSet<AuditSphereOps.Domain.Accounting.SourceAcceptanceDecision> SourceAcceptanceDecisions => db.SourceAcceptanceDecisions;
    public DbSet<AuditSphereOps.Domain.Audit.AuditCompletionVarianceCommandReceipt> AuditCompletionVarianceCommandReceipts => db.AuditCompletionVarianceCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.AuditCompletionGoingConcernCommandReceipt> AuditCompletionGoingConcernCommandReceipts => db.AuditCompletionGoingConcernCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.AuditBankReconciliationCommandReceipt> AuditBankReconciliationCommandReceipts => db.AuditBankReconciliationCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.AuditCompletionSubsequentEventCommandReceipt> AuditCompletionSubsequentEventCommandReceipts => db.AuditCompletionSubsequentEventCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.OpeningBalanceCommandReceipt> OpeningBalanceCommandReceipts => db.OpeningBalanceCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Accounting.TrialBalanceValidationIssue> TrialBalanceValidationIssues => db.TrialBalanceValidationIssues;
    public DbSet<AuditSphereOps.Domain.Accounting.StatementLayoutVersion> StatementLayoutVersions => db.StatementLayoutVersions;
    public DbSet<AuditSphereOps.Domain.Accounting.StatementLayoutLine> StatementLayoutLines => db.StatementLayoutLines;
    public DbSet<AuditSphereOps.Domain.Accounting.StatementLayoutCommandReceipt> StatementLayoutCommandReceipts => db.StatementLayoutCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Accounting.MappingRule> MappingRules => db.MappingRules;
    public DbSet<AuditSphereOps.Domain.Accounting.MappingVersion> MappingVersions => db.MappingVersions;
    public DbSet<AuditSphereOps.Domain.Accounting.MappingAllocation> MappingAllocations => db.MappingAllocations;
    public DbSet<AuditSphereOps.Domain.Accounting.AdjustedTrialBalanceSnapshot> AdjustedTrialBalanceSnapshots => db.AdjustedTrialBalanceSnapshots;
    public DbSet<AuditSphereOps.Domain.Accounting.AdjustedTrialBalanceRow> AdjustedTrialBalanceRows => db.AdjustedTrialBalanceRows;
    public DbSet<AuditSphereOps.Domain.Accounting.AdjustmentJournal> AdjustmentJournals => db.AdjustmentJournals;
    public DbSet<AuditSphereOps.Domain.Accounting.AdjustmentLine> AdjustmentLines => db.AdjustmentLines;
    public DbSet<AuditSphereOps.Domain.Accounting.JournalSourceReconciliation> JournalSourceReconciliations => db.JournalSourceReconciliations;
    public DbSet<AuditSphereOps.Domain.Accounting.AdjustmentPlan> AdjustmentPlans => db.AdjustmentPlans;
    public DbSet<AuditSphereOps.Domain.Accounting.AdjustmentPlanLine> AdjustmentPlanLines => db.AdjustmentPlanLines;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackage> FinancialPackages => db.FinancialPackages;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageArtifact> FinancialPackageArtifacts => db.FinancialPackageArtifacts;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialStatementComposition> FinancialStatementCompositions => db.FinancialStatementCompositions;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialStatementPresentationRevision> FinancialStatementPresentationRevisions => db.FinancialStatementPresentationRevisions;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialStatementPresentationArtifact> FinancialStatementPresentationArtifacts => db.FinancialStatementPresentationArtifacts;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageLine> FinancialPackageLines => db.FinancialPackageLines;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageValidation> FinancialPackageValidations => db.FinancialPackageValidations;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageCashFlowLine> FinancialPackageCashFlowLines => db.FinancialPackageCashFlowLines;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageCashFlowAllocation> FinancialPackageCashFlowAllocations => db.FinancialPackageCashFlowAllocations;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageCashFlowScheduleAllocation> FinancialPackageCashFlowScheduleAllocations => db.FinancialPackageCashFlowScheduleAllocations;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageCashFlowMembershipSeal> FinancialPackageCashFlowMembershipSeals => db.FinancialPackageCashFlowMembershipSeals;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageCashFlowSourceReview> FinancialPackageCashFlowSourceReviews => db.FinancialPackageCashFlowSourceReviews;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialStatementContentReview> FinancialStatementContentReviews => db.FinancialStatementContentReviews;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageFxEffect> FinancialPackageFxEffects => db.FinancialPackageFxEffects;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageFxAssessment> FinancialPackageFxAssessments => db.FinancialPackageFxAssessments;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageSeal> FinancialPackageSeals => db.FinancialPackageSeals;
    public DbSet<AuditSphereOps.Domain.Accounting.FinancialPackageDisclosure> FinancialPackageDisclosures => db.FinancialPackageDisclosures;
    public DbSet<AuditSphereOps.Domain.Practice.BillingCommandReceipt> BillingCommandReceipts => db.BillingCommandReceipts;
    public DbSet<Engagement> Engagements => db.Engagements;
    public DbSet<EngagementCreation> EngagementCreations => db.EngagementCreations;
    public DbSet<BudgetPreparation> BudgetPreparations => db.BudgetPreparations;
    public DbSet<BudgetApproval> BudgetApprovals => db.BudgetApprovals;
    public DbSet<StaffingChange> StaffingChanges => db.StaffingChanges;
    public DbSet<EngagementHold> EngagementHolds => db.EngagementHolds;
    public DbSet<AuditSphereOps.Domain.Documents.RepositoryBinding> RepositoryBindings => db.RepositoryBindings;
    public DbSet<AuditSphereOps.Domain.Documents.SyncCursor> SyncCursors => db.SyncCursors;
    public DbSet<AuditSphereOps.Domain.Documents.IntegrationCapability> IntegrationCapabilities => db.IntegrationCapabilities;
    public DbSet<AuditSphereOps.Domain.Documents.DocumentReference> DocumentReferences => db.DocumentReferences;
    public DbSet<AuditSphereOps.Domain.Documents.DocumentSnapshot> DocumentSnapshots => db.DocumentSnapshots;
    public DbSet<AuditSphereOps.Domain.Documents.PbcRequest> PbcRequests => db.PbcRequests;
    public DbSet<AuditSphereOps.Domain.Documents.PbcUploadIntent> PbcUploadIntents => db.PbcUploadIntents;
    public DbSet<AuditSphereOps.Domain.Documents.PbcAcceptanceReceipt> PbcAcceptanceReceipts => db.PbcAcceptanceReceipts;
    public DbSet<AuditSphereOps.Domain.Documents.PbcDocumentRegistration> PbcDocumentRegistrations => db.PbcDocumentRegistrations;
    public DbSet<AuditSphereOps.Domain.Documents.PbcStorageDisposition> PbcStorageDispositions => db.PbcStorageDispositions;
    public DbSet<AuditSphereOps.Domain.Documents.PbcStorageEvent> PbcStorageEvents => db.PbcStorageEvents;
    public DbSet<AuditSphereOps.Domain.Documents.PbcStorageCommandReceipt> PbcStorageCommandReceipts => db.PbcStorageCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Documents.PbcUploadChunk> PbcUploadChunks => db.PbcUploadChunks;
    public DbSet<AuditSphereOps.Domain.Documents.PbcCommunication> PbcCommunications => db.PbcCommunications;
    public DbSet<AuditSphereOps.Domain.Documents.PbcReminderReceipt> PbcReminderReceipts => db.PbcReminderReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.Workpaper> Workpapers => db.Workpapers;
    public DbSet<AuditSphereOps.Domain.Audit.WorkpaperDraft> WorkpaperDrafts => db.WorkpaperDrafts;
    public DbSet<AuditSphereOps.Domain.Audit.WorkpaperSubmission> WorkpaperSubmissions => db.WorkpaperSubmissions;
    public DbSet<AuditSphereOps.Domain.Completion.OperatorCommandEvent> OperatorCommandEvents => db.OperatorCommandEvents;
    public DbSet<AuditSphereOps.Domain.Completion.OperatorCommandReceipt> OperatorCommandReceipts => db.OperatorCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.WorkpaperCommandEvent> WorkpaperCommandEvents => db.WorkpaperCommandEvents;
    public DbSet<AuditSphereOps.Domain.Audit.WorkpaperCommandReceipt> WorkpaperCommandReceipts => db.WorkpaperCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.MaterialityAssessment> MaterialityAssessments => db.MaterialityAssessments;
    public DbSet<AuditSphereOps.Domain.Audit.MaterialityApproval> MaterialityApprovals => db.MaterialityApprovals;
    public DbSet<AuditSphereOps.Domain.Audit.PopulationVersion> PopulationVersions => db.PopulationVersions;
    public DbSet<AuditSphereOps.Domain.Audit.AuditRisk> AuditRisks => db.AuditRisks;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProcedure> AuditProcedures => db.AuditProcedures;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProcedureApplicabilityDecision> AuditProcedureApplicabilityDecisions => db.AuditProcedureApplicabilityDecisions;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProcedureDefinitionRevision> AuditProcedureDefinitionRevisions => db.AuditProcedureDefinitionRevisions;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProcedureCommandReceipt> AuditProcedureCommandReceipts => db.AuditProcedureCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProgramVersion> AuditProgramVersions => db.AuditProgramVersions;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProgramProcedure> AuditProgramProcedures => db.AuditProgramProcedures;
    public DbSet<AuditSphereOps.Domain.Audit.EngagementAuditProgram> EngagementAuditPrograms => db.EngagementAuditPrograms;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProcedureResult> AuditProcedureResults => db.AuditProcedureResults;
    public DbSet<AuditSphereOps.Domain.Audit.AuditProcedureReview> AuditProcedureReviews => db.AuditProcedureReviews;
    public DbSet<AuditSphereOps.Domain.Audit.AuditWorkprogramManagerApproval> AuditWorkprogramManagerApprovals => db.AuditWorkprogramManagerApprovals;
    public DbSet<AuditSphereOps.Domain.Audit.AuditSchedule> AuditSchedules => db.AuditSchedules;
    public DbSet<AuditSphereOps.Domain.Audit.AuditScheduleSourceCapture> AuditScheduleSourceCaptures => db.AuditScheduleSourceCaptures;
    public DbSet<AuditSphereOps.Domain.Audit.AuditScheduleSourceReview> AuditScheduleSourceReviews => db.AuditScheduleSourceReviews;
    public DbSet<AuditSphereOps.Domain.Audit.AuditBankReconciliation> AuditBankReconciliations => db.AuditBankReconciliations;
    public DbSet<AuditSphereOps.Domain.Audit.AuditBankReconciliationItem> AuditBankReconciliationItems => db.AuditBankReconciliationItems;
    public DbSet<AuditSphereOps.Domain.Audit.AuditConfirmationBookedSource> AuditConfirmationBookedSources => db.AuditConfirmationBookedSources;
    public DbSet<AuditSphereOps.Domain.Audit.AuditScheduleRow> AuditScheduleRows => db.AuditScheduleRows;
    public DbSet<AuditSphereOps.Domain.Audit.AuditSelection> AuditSelections => db.AuditSelections;
    public DbSet<AuditSphereOps.Domain.Audit.AuditSelectionItem> AuditSelectionItems => db.AuditSelectionItems;
    public DbSet<AuditSphereOps.Domain.Audit.AuditItemTest> AuditItemTests => db.AuditItemTests;
    public DbSet<AuditSphereOps.Domain.Audit.AuditItemTestReview> AuditItemTestReviews => db.AuditItemTestReviews;
    public DbSet<AuditSphereOps.Domain.Audit.AuditCutOffTestRecord> AuditCutOffTestRecords => db.AuditCutOffTestRecords;
    public DbSet<AuditSphereOps.Domain.Audit.AuditSubsequentMatchRecord> AuditSubsequentMatchRecords => db.AuditSubsequentMatchRecords;
    public DbSet<AuditSphereOps.Domain.Audit.OpeningBalanceVerification> OpeningBalanceVerifications => db.OpeningBalanceVerifications;
    public DbSet<AuditSphereOps.Domain.Audit.AnalyticalReviewVarianceInvestigation> AnalyticalReviewVarianceInvestigations => db.AnalyticalReviewVarianceInvestigations;
    public DbSet<AuditSphereOps.Domain.Audit.GoingConcernAssessment> GoingConcernAssessments => db.GoingConcernAssessments;
    public DbSet<AuditSphereOps.Domain.Audit.SubsequentEventReview> SubsequentEventReviews => db.SubsequentEventReviews;
    public DbSet<AuditSphereOps.Domain.Audit.AuditConfirmationCase> AuditConfirmationCases => db.AuditConfirmationCases;
    public DbSet<AuditSphereOps.Domain.Audit.AuditConfirmationClosure> AuditConfirmationClosures => db.AuditConfirmationClosures;
    public DbSet<AuditSphereOps.Domain.Audit.AuditConfirmationResponse> AuditConfirmationResponses => db.AuditConfirmationResponses;
    public DbSet<AuditSphereOps.Domain.Audit.AuditAlternativeProcedure> AuditAlternativeProcedures => db.AuditAlternativeProcedures;
    public DbSet<AuditSphereOps.Domain.Audit.AuditAreaAssessment> AuditAreaAssessments => db.AuditAreaAssessments;
    public DbSet<AuditSphereOps.Domain.Audit.AuditDifference> AuditDifferences => db.AuditDifferences;
    public DbSet<AuditSphereOps.Domain.Audit.Finding> Findings => db.Findings;
    public DbSet<AuditSphereOps.Domain.Audit.EngagementMilestonePlan> EngagementMilestonePlans => db.EngagementMilestonePlans;
    public DbSet<AuditSphereOps.Domain.Reviews.ReviewPoint> ReviewPoints => db.ReviewPoints;
    public DbSet<AuditSphereOps.Domain.Reviews.ReviewPointDispositionEvent> ReviewPointDispositionEvents => db.ReviewPointDispositionEvents;
    public DbSet<AuditSphereOps.Domain.Reviews.ReviewPointCommandReceipt> ReviewPointCommandReceipts => db.ReviewPointCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Reviews.Approval> Approvals => db.Approvals;
    public DbSet<AuditSphereOps.Domain.Reviews.ApprovalApplicability> ApprovalApplicabilities => db.ApprovalApplicabilities;
    public DbSet<AuditSphereOps.Domain.Completion.ReleaseCandidate> ReleaseCandidates => db.ReleaseCandidates;
    public DbSet<AuditSphereOps.Domain.Completion.Release> Releases => db.Releases;
    public DbSet<AuditSphereOps.Domain.Completion.ReleaseCheckpoint> ReleaseCheckpoints => db.ReleaseCheckpoints;
    public DbSet<AuditSphereOps.Domain.Completion.SignatureLineage> SignatureLineages => db.SignatureLineages;
    public DbSet<AuditSphereOps.Domain.Records.ProtectionAttestation> ProtectionAttestations => db.ProtectionAttestations;
    public DbSet<AuditSphereOps.Domain.Completion.Archive> Archives => db.Archives;
    public DbSet<AuditSphereOps.Domain.Records.RecordsProfile> RecordsProfiles => db.RecordsProfiles;
    public DbSet<AuditSphereOps.Domain.Records.ArchiveManifest> ArchiveManifests => db.ArchiveManifests;
    public DbSet<AuditSphereOps.Domain.Records.ArchiveManifestEntry> ArchiveManifestEntries => db.ArchiveManifestEntries;
    public DbSet<AuditSphereOps.Domain.Records.ArchiveStructuredExport> ArchiveStructuredExports => db.ArchiveStructuredExports;
    public DbSet<AuditSphereOps.Domain.Records.RecordsActionEvidence> RecordsActionEvidences => db.RecordsActionEvidences;
    public DbSet<AuditSphereOps.Domain.Records.RecordsAction> RecordsActions => db.RecordsActions;
    public DbSet<AuditSphereOps.Domain.Records.LegalHold> LegalHolds => db.LegalHolds;
    public DbSet<AuditSphereOps.Domain.Completion.EqrCase> EqrCases => db.EqrCases;
    public DbSet<AuditSphereOps.Domain.Completion.EqrDecision> EqrDecisions => db.EqrDecisions;
    public DbSet<AccountingCapabilityProfile> AccountingCapabilityProfiles => db.AccountingCapabilityProfiles;
    public DbSet<AccountingCapabilityAcceptance> AccountingCapabilityAcceptances => db.AccountingCapabilityAcceptances;
    public DbSet<ClientReportingPeriod> ClientReportingPeriods => db.ClientReportingPeriods;
    public DbSet<AuditSphereOps.Domain.Practice.ClientOffboardingRecord> ClientOffboardingRecords => db.ClientOffboardingRecords;

    public DbSet<AuditSphereOps.Domain.Completion.WrittenRepresentation> WrittenRepresentations => db.WrittenRepresentations;
    public DbSet<AuditSphereOps.Domain.Engagements.EngagementAssignment> EngagementAssignments => db.EngagementAssignments;
    public DbSet<AuditSphereOps.Domain.Acceptance.SpecialistClearance> SpecialistClearances => db.SpecialistClearances;
    public DbSet<AuditSphereOps.Domain.Acceptance.QuestionnaireTemplate> QuestionnaireTemplates => db.QuestionnaireTemplates;
    public DbSet<AuditSphereOps.Domain.Acceptance.QuestionDefinition> QuestionDefinitions => db.QuestionDefinitions;
    public DbSet<AuditSphereOps.Domain.Documents.SourceReceipt> SourceReceipts => db.SourceReceipts;
    public DbSet<AuditSphereOps.Domain.Documents.EvidenceLink> EvidenceLinks => db.EvidenceLinks;
    public DbSet<EvaluationResponse> EvaluationResponses => db.EvaluationResponses;
    public DbSet<AcceptanceDecision> AcceptanceDecisions => db.AcceptanceDecisions;
    public DbSet<Lead> Leads => db.Leads;
    public DbSet<LeadActivityEvent> LeadActivityEvents => db.LeadActivityEvents;
    public DbSet<Opportunity> Opportunities => db.Opportunities;
    public DbSet<Proposal> Proposals => db.Proposals;
    public DbSet<ProposalResponseRecord> ProposalResponseRecords => db.ProposalResponseRecords;
    public DbSet<EngagementActivation> EngagementActivations => db.EngagementActivations;
    public DbSet<global::AuditSphereOps.Domain.Practice.TechnicalLibraryDocument> TechnicalLibraryDocuments => db.TechnicalLibraryDocuments;
    public DbSet<global::AuditSphereOps.Domain.Practice.TechnicalLibraryVersion> TechnicalLibraryVersions => db.TechnicalLibraryVersions;
    public DbSet<global::AuditSphereOps.Domain.Practice.StaffCostRate> StaffCostRates => db.StaffCostRates;
    public DbSet<global::AuditSphereOps.Domain.Practice.FirmExpense> FirmExpenses => db.FirmExpenses;
    public DbSet<global::AuditSphereOps.Domain.Records.EngagementFileFreeze> EngagementFileFreezes => db.EngagementFileFreezes;
    public DbSet<global::AuditSphereOps.Domain.Records.FileFreezeAmendment> FileFreezeAmendments => db.FileFreezeAmendments;
    public DbSet<global::AuditSphereOps.Domain.Records.FileFreezeEarlyLock> FileFreezeEarlyLocks => db.FileFreezeEarlyLocks;
    public DbSet<global::AuditSphereOps.Domain.Records.FrozenAccessAttempt> FrozenAccessAttempts => db.FrozenAccessAttempts;
    public DbSet<global::AuditSphereOps.Domain.Records.DocumentLock> DocumentLocks => db.DocumentLocks;
    public DbSet<global::AuditSphereOps.Domain.Audit.ConfirmationCriticality> ConfirmationCriticalities => db.ConfirmationCriticalities;
    public DbSet<global::AuditSphereOps.Domain.Completion.ProcedureReviewNote> ProcedureReviewNotes => db.ProcedureReviewNotes;
    public DbSet<global::AuditSphereOps.Domain.Completion.ProcedureReviewNoteEvent> ProcedureReviewNoteEvents => db.ProcedureReviewNoteEvents;
    public DbSet<global::AuditSphereOps.Domain.Completion.AuditDeliverable> AuditDeliverables => db.AuditDeliverables;
    public DbSet<global::AuditSphereOps.Domain.Completion.SignedRepresentationLetter> SignedRepresentationLetters => db.SignedRepresentationLetters;
    public DbSet<global::AuditSphereOps.Domain.Completion.RepresentationLetterVerification> RepresentationLetterVerifications => db.RepresentationLetterVerifications;
    public DbSet<global::AuditSphereOps.Domain.Completion.FirmSealSpecimen> FirmSealSpecimens => db.FirmSealSpecimens;
    public DbSet<global::AuditSphereOps.Domain.Completion.CommercialDeliverableBundle> CommercialDeliverableBundles => db.CommercialDeliverableBundles;
    public DbSet<global::AuditSphereOps.Domain.Completion.PartnerCompletionClearance> PartnerCompletionClearances => db.PartnerCompletionClearances;
    public DbSet<global::AuditSphereOps.Domain.Completion.AuditOpinionDecision> AuditOpinionDecisions => db.AuditOpinionDecisions;
    public DbSet<global::AuditSphereOps.Domain.Completion.SignatureSpecimen> SignatureSpecimens => db.SignatureSpecimens;
    public DbSet<global::AuditSphereOps.Domain.Completion.SignatureApplication> SignatureApplications => db.SignatureApplications;
    public DbSet<global::AuditSphereOps.Domain.Completion.ClientDeliverableReview> ClientDeliverableReviews => db.ClientDeliverableReviews;
    public DbSet<global::AuditSphereOps.Domain.Completion.ClientDeliverableComment> ClientDeliverableComments => db.ClientDeliverableComments;
    public DbSet<global::AuditSphereOps.Domain.Completion.ClientBundleAcknowledgement> ClientBundleAcknowledgements => db.ClientBundleAcknowledgements;
    public DbSet<global::AuditSphereOps.Domain.Audit.AuditSamplingRun> AuditSamplingRuns => db.AuditSamplingRuns;
    public DbSet<global::AuditSphereOps.Domain.Audit.ProcedureEvidenceLink> ProcedureEvidenceLinks => db.ProcedureEvidenceLinks;
    public DbSet<global::AuditSphereOps.Domain.Audit.PhysicalEvidenceItem> PhysicalEvidenceItems => db.PhysicalEvidenceItems;
    public DbSet<global::AuditSphereOps.Domain.Audit.PhysicalEvidenceMovement> PhysicalEvidenceMovements => db.PhysicalEvidenceMovements;
    public DbSet<global::AuditSphereOps.Domain.Audit.ProcedurePhysicalLink> ProcedurePhysicalLinks => db.ProcedurePhysicalLinks;
    public DbSet<global::AuditSphereOps.Domain.Audit.AdHocProcedureInsertion> AdHocProcedureInsertions => db.AdHocProcedureInsertions;
    public DbSet<global::AuditSphereOps.Domain.Audit.AdHocProcedureRevision> AdHocProcedureRevisions => db.AdHocProcedureRevisions;
    public DbSet<global::AuditSphereOps.Domain.Practice.EngagementStaffAssignment> EngagementStaffAssignments => db.EngagementStaffAssignments;
    public DbSet<global::AuditSphereOps.Domain.Practice.StaffProfile> StaffProfiles => db.StaffProfiles;
    public DbSet<global::AuditSphereOps.Domain.Practice.StaffCertification> StaffCertifications => db.StaffCertifications;
    public DbSet<global::AuditSphereOps.Domain.Practice.StaffCertificationReview> StaffCertificationReviews => db.StaffCertificationReviews;
    public DbSet<global::AuditSphereOps.Domain.Practice.StaffAvailability> StaffAvailabilities => db.StaffAvailabilities;
    public DbSet<global::AuditSphereOps.Domain.Practice.StaffAllocation> StaffAllocations => db.StaffAllocations;
    public DbSet<global::AuditSphereOps.Domain.Audit.MaterialityCalculation> MaterialityCalculations => db.MaterialityCalculations;
    public DbSet<global::AuditSphereOps.Domain.Audit.MaterialityRoundingDecision> MaterialityRoundingDecisions => db.MaterialityRoundingDecisions;
    public DbSet<global::AuditSphereOps.Domain.Audit.AuditPlanningCommandReceipt> AuditPlanningCommandReceipts => db.AuditPlanningCommandReceipts;
    public DbSet<global::AuditSphereOps.Domain.Audit.FindingAmendment> FindingAmendments => db.FindingAmendments;
    public DbSet<global::AuditSphereOps.Domain.Audit.FindingCommandReceipt> FindingCommandReceipts => db.FindingCommandReceipts;
    public DbSet<global::AuditSphereOps.Domain.Audit.RiskBandAssessment> RiskBandAssessments => db.RiskBandAssessments;
    public DbSet<global::AuditSphereOps.Domain.Audit.RiskPartnerClearance> RiskPartnerClearances => db.RiskPartnerClearances;
    public DbSet<global::AuditSphereOps.Domain.Audit.RiskOwnerAssignment> RiskOwnerAssignments => db.RiskOwnerAssignments;
    public DbSet<global::AuditSphereOps.Domain.Documents.ClientPortalFirstSignIn> ClientPortalFirstSignIns => db.ClientPortalFirstSignIns;
    public DbSet<global::AuditSphereOps.Domain.Documents.PbcRequestDelegation> PbcRequestDelegations => db.PbcRequestDelegations;
    public DbSet<global::AuditSphereOps.Domain.Documents.ClientPortalIntent> ClientPortalIntents => db.ClientPortalIntents;
    public DbSet<QuotationVersion> QuotationVersions => db.QuotationVersions;
    public DbSet<CommercialApprovalRule> CommercialApprovalRules => db.CommercialApprovalRules;
    public DbSet<QuotationApproval> QuotationApprovals => db.QuotationApprovals;
    public DbSet<QuotationApprovalRevocation> QuotationApprovalRevocations => db.QuotationApprovalRevocations;
    public DbSet<FirmPricingPolicy> FirmPricingPolicies => db.FirmPricingPolicies;
    public DbSet<FirmCommercialProfile> FirmCommercialProfiles => db.FirmCommercialProfiles;
    public DbSet<CommercialDocument> CommercialDocuments => db.CommercialDocuments;
    public DbSet<EngagementLetterAuthorizationEvidence> EngagementLetterAuthorizationEvidence => db.EngagementLetterAuthorizationEvidence;
    public DbSet<EngagementLetterAcceptanceEvidence> EngagementLetterAcceptanceEvidence => db.EngagementLetterAcceptanceEvidence;
    public DbSet<EngagementLetterSignedPdfEvidence> EngagementLetterSignedPdfEvidences => db.EngagementLetterSignedPdfEvidences;
    public DbSet<EngagementLetterSignedPdfVerification> EngagementLetterSignedPdfVerifications => db.EngagementLetterSignedPdfVerifications;
    public DbSet<EngagementFeeAgreement> EngagementFeeAgreements => db.EngagementFeeAgreements;
    public DbSet<FeeMilestone> FeeMilestones => db.FeeMilestones;
    public DbSet<CommercialNotification> CommercialNotifications => db.CommercialNotifications;
    public DbSet<PracticeClient> PracticeClients => db.PracticeClients;
    public DbSet<ClientLifecycleEvent> ClientLifecycleEvents => db.ClientLifecycleEvents;
    public DbSet<ClientContact> ClientContacts => db.ClientContacts;
    public DbSet<ClientContactCreation> ClientContactCreations => db.ClientContactCreations;
    public DbSet<ClientConversion> ClientConversions => db.ClientConversions;
    public DbSet<ClientRelationship> ClientRelationships => db.ClientRelationships;
    public DbSet<ClientContactRouting> ClientContactRoutings => db.ClientContactRoutings;
    public DbSet<CorrespondenceDispatchRecord> CorrespondenceDispatchRecords => db.CorrespondenceDispatchRecords;
    public DbSet<EngagementCommunicationNote> EngagementCommunicationNotes => db.EngagementCommunicationNotes;
    public DbSet<AssessmentCommandReceipt> AssessmentCommandReceipts => db.AssessmentCommandReceipts;
    public DbSet<AuditSphereOps.Domain.Practice.ResourcePlanningReceipt> ResourcePlanningReceipts => db.ResourcePlanningReceipts;
    public DbSet<WorkTask> WorkTasks => db.WorkTasks;
    public DbSet<WorkflowTaskBinding> WorkflowTaskBindings => db.WorkflowTaskBindings;
    public DbSet<WorkflowTaskActivity> WorkflowTaskActivities => db.WorkflowTaskActivities;
    public DbSet<WorkflowTaskDependency> WorkflowTaskDependencies => db.WorkflowTaskDependencies;
    public DbSet<WorkflowTaskEvidenceRule> WorkflowTaskEvidenceRules => db.WorkflowTaskEvidenceRules;
    public DbSet<WorkflowTaskApplicabilityProposal> WorkflowTaskApplicabilityProposals => db.WorkflowTaskApplicabilityProposals;
    public DbSet<WorkflowTaskApplicabilityDecision> WorkflowTaskApplicabilityDecisions => db.WorkflowTaskApplicabilityDecisions;
    public DbSet<WorkflowTaskDependencyRevision> WorkflowTaskDependencyRevisions => db.WorkflowTaskDependencyRevisions;
    public DbSet<WorkflowTemplate> WorkflowTemplates => db.WorkflowTemplates;
    public DbSet<WorkflowTemplateRevision> WorkflowTemplateRevisions => db.WorkflowTemplateRevisions;
    public DbSet<WorkflowTemplateStep> WorkflowTemplateSteps => db.WorkflowTemplateSteps;
    public DbSet<WorkflowTemplateEvidenceRequirement> WorkflowTemplateEvidenceRequirements => db.WorkflowTemplateEvidenceRequirements;
    public DbSet<WorkflowTemplateDependency> WorkflowTemplateDependencies => db.WorkflowTemplateDependencies;
    public DbSet<WorkflowTemplateDecision> WorkflowTemplateDecisions => db.WorkflowTemplateDecisions;
    public DbSet<WorkflowTaskPlanReceipt> WorkflowTaskPlanReceipts => db.WorkflowTaskPlanReceipts;
    public DbSet<WorkflowReminderRule> WorkflowReminderRules => db.WorkflowReminderRules;
    public DbSet<WorkflowReminderRuleRevision> WorkflowReminderRuleRevisions => db.WorkflowReminderRuleRevisions;
    public DbSet<WorkflowReminderRuleDecision> WorkflowReminderRuleDecisions => db.WorkflowReminderRuleDecisions;
    public DbSet<TimeEntry> TimeEntries => db.TimeEntries;
    public DbSet<TimeEntryChangeReceipt> TimeEntryChangeReceipts => db.TimeEntryChangeReceipts;
    public DbSet<TimeEntryReviewEvent> TimeEntryReviewEvents => db.TimeEntryReviewEvents;
    public DbSet<RateCardVersion> RateCardVersions => db.RateCardVersions;
    public DbSet<EngagementBudget> EngagementBudgets => db.EngagementBudgets;
    public DbSet<BudgetLine> BudgetLines => db.BudgetLines;
    public DbSet<BillingAccount> BillingAccounts => db.BillingAccounts;
    public DbSet<FirmFinanceProfile> FirmFinanceProfiles => db.FirmFinanceProfiles;
    public DbSet<Invoice> Invoices => db.Invoices;
    public DbSet<InvoicePaymentTermsRevision> InvoicePaymentTermsRevisions => db.InvoicePaymentTermsRevisions;
    public DbSet<InvoiceLine> InvoiceLines => db.InvoiceLines;
    public DbSet<Receipt> Receipts => db.Receipts;
    public DbSet<ReceiptAllocation> ReceiptAllocations => db.ReceiptAllocations;
    public DbSet<ReceiptAllocationReversal> ReceiptAllocationReversals => db.ReceiptAllocationReversals;
    public DbSet<CreditNote> CreditNotes => db.CreditNotes;
    public DbSet<BillingSourceAllocation> BillingSourceAllocations => db.BillingSourceAllocations;
    public DbSet<FirmAccount> FirmAccounts => db.FirmAccounts;
    public DbSet<FirmPeriod> FirmPeriods => db.FirmPeriods;
    public DbSet<FirmJournal> FirmJournals => db.FirmJournals;
    public DbSet<FirmEndOfServiceTreatment> FirmEndOfServiceTreatments => db.FirmEndOfServiceTreatments;
    public DbSet<FirmEndOfServiceAccrual> FirmEndOfServiceAccruals => db.FirmEndOfServiceAccruals;
    public DbSet<FirmJournalLine> FirmJournalLines => db.FirmJournalLines;
    public DbSet<FirmPosting> FirmPostings => db.FirmPostings;
    public DbSet<FirmPostingLine> FirmPostingLines => db.FirmPostingLines;
    public DbSet<LedgerSourceLink> LedgerSourceLinks => db.LedgerSourceLinks;
    public DbSet<LedgerPostingReceipt> LedgerPostingReceipts => db.LedgerPostingReceipts;
    public DbSet<PeriodCloseDecision> PeriodCloseDecisions => db.PeriodCloseDecisions;
    public DbSet<AppUser> Users => db.Users;
    public DbSet<RoleGrant> RoleGrants => db.RoleGrants;
    public DbSet<RoleGrantChangeEvidence> RoleGrantChangeEvidences => db.RoleGrantChangeEvidences;
    public DbSet<UserProfile> UserProfiles => db.UserProfiles;
    public DbSet<Microsoft365SetupSession> Microsoft365SetupSessions => db.Microsoft365SetupSessions;
    public DbSet<TenantConsentAttempt> TenantConsentAttempts => db.TenantConsentAttempts;
    public DbSet<TenantCapabilityVerification> TenantCapabilityVerifications => db.TenantCapabilityVerifications;
    public DbSet<ManagedDirectoryGroup> ManagedDirectoryGroups => db.ManagedDirectoryGroups;
    public DbSet<Microsoft365ExternalOperation> Microsoft365ExternalOperations => db.Microsoft365ExternalOperations;
    public DbSet<Microsoft365AdministrationEvent> Microsoft365AdministrationEvents => db.Microsoft365AdministrationEvents;
    public DbSet<Microsoft365SetupDraft> Microsoft365SetupDrafts => db.Microsoft365SetupDrafts;
    public DbSet<Microsoft365ConnectionRevision> Microsoft365ConnectionRevisions => db.Microsoft365ConnectionRevisions;
    public DbSet<DirectoryUserObservation> DirectoryUserObservations => db.DirectoryUserObservations;
    public DbSet<UserAccessInvitation> UserAccessInvitations => db.UserAccessInvitations;
    public DbSet<FirmWorkspaceConfiguration> FirmWorkspaceConfigurations => db.FirmWorkspaceConfigurations;
    public DbSet<FolderTemplateVersion> FolderTemplateVersions => db.FolderTemplateVersions;
    public DbSet<IntegrationVerificationEvidence> IntegrationVerificationEvidences => db.IntegrationVerificationEvidences;
    public DbSet<ClientSharePointSite> ClientSharePointSites => db.ClientSharePointSites;
    public DbSet<AuditSphereOps.Domain.Microsoft365.ClientSiteWorkerHeartbeat> ClientSiteWorkerHeartbeats => db.ClientSiteWorkerHeartbeats;
    public DbSet<ClientWorkspace> ClientWorkspaces => db.ClientWorkspaces;
    public Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade Database => db.Database;
    public Task<int> SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
  }
}
