using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuditSphereOps.Application.Microsoft365;
using AuditSphereOps.Domain.Microsoft365;
using AuditSphereOps.Domain.Tests;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Infrastructure.Persistence.Migrations;
using AuditSphereOps.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;

namespace AuditSphereOps.Api.Tests;

public sealed class TenantSetupMetadataApiTests
{
  [Fact]
  public async Task ExactReviewCsrfReceiptRecoveryAndRevocationAreEnforced()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-TENANT-SETUP-RECEIPT");
    var f = await PbcSeed.SeedAsync(pg);
    var tenant = Guid.NewGuid().ToString("D"); f.Admin.TenantId = tenant; var draftId = Guid.CreateVersion7(); var sessionId = Guid.CreateVersion7();
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      await db.Users.Where(x => x.Id == f.Admin.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.TenantId, tenant));
      var migrations = db.Database.GetMigrations().ToArray();
      var index = Array.FindIndex(migrations, x => x.EndsWith("_NativeTenantSetupMetadataReceipts", StringComparison.Ordinal));
      Assert.True(index > 0);
      Assert.Contains(migrations[index], await db.Database.GetAppliedMigrationsAsync());
      var now = DateTimeOffset.UtcNow;
      db.Microsoft365SetupSessions.Add(new() { Id=sessionId, FirmId=f.FirmId, InstallationId="synthetic-api-setup",
        BootstrapProofHash=new string('a',64), CapabilityHash=new string('b',64), ClaimedByUserId=f.Admin.Id,
        ClaimedAt=now, ExpiresAt=now.AddHours(1) });
      db.Microsoft365SetupDrafts.Add(new() { Id=draftId, FirmId=f.FirmId, SetupSessionId=sessionId,
        ExpectedTenantId=tenant, State=Microsoft365RevisionStates.Draft, CreatedAt=now, UpdatedAt=now });
      await db.SaveChangesAsync();
    }
    var request=new TenantSetupEditRequest(Guid.NewGuid(),draftId,"1",new("Synthetic API setup","CONFIGURED","NOT_CONFIGURED"));
    using (var factory = new StandaloneApiApplicationFactory(new Dictionary<string,string?> {
      ["ConnectionStrings:AuditSphere"]=pg.ConnectionString, ["Application:FirmId"]=f.FirmId.ToString(),
      ["DevelopmentIdentity:Enabled"]="true",
      ["DevelopmentIdentity:Subject"]=f.Admin.Subject, ["DevelopmentIdentity:TenantId"]=f.Admin.TenantId,
      ["Application:AllowSimulationAdapters"]="true", ["ExternalEffects:Enabled"]="false" }))
    using (var c=factory.CreateClient(new() { AllowAutoRedirect=false }))
    {
      const string root="/api/ui/administration/microsoft365/setup";
      Assert.Equal(HttpStatusCode.Unauthorized,await PostStatus(c,"forged",root+"/preview",request));
      using (var unauthorizedRuntime=await c.GetAsync("/api/ui/administration/runtime"))
        Assert.Equal(HttpStatusCode.Unauthorized,unauthorizedRuntime.StatusCode);
      using var signIn=await c.GetAsync("/auth/sign-in");
      using var session=await c.GetAsync("/api/ui/session");
      var csrf=Uri.UnescapeDataString(session.Headers.GetValues("Set-Cookie").Single(x=>x.StartsWith("XSRF-TOKEN=",StringComparison.Ordinal)).Split(';')[0]["XSRF-TOKEN=".Length..]);
      using var runtime=await c.GetAsync("/api/ui/administration/runtime");
      Assert.Equal(HttpStatusCode.OK,runtime.StatusCode);Assert.True(runtime.Headers.CacheControl!.NoStore);
      var runtimeStatus=await runtime.Content.ReadFromJsonAsync<AuditSphereOps.Application.Security.AdministrationRuntimeStatus>();
      Assert.Equal(f.FirmId,runtimeStatus!.FirmId);Assert.Equal("Test",runtimeStatus.Environment);Assert.False(runtimeStatus.ExternalEffectsEnabled);
      Assert.Equal(HttpStatusCode.Forbidden,await PostStatus(c,"forged",root+"/preview",request));
      using var preview=await Post(c,csrf,root+"/preview",request);
      Assert.Equal(HttpStatusCode.OK,preview.StatusCode); Assert.True(preview.Headers.CacheControl!.NoStore);
      using var previewDocument=JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
      var p=previewDocument.RootElement.GetProperty("value")
        .Deserialize<TenantSetupPreview>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
      Assert.Equal(HttpStatusCode.BadRequest,await PostStatus(c,csrf,root+"/commands",request));
      Assert.Equal(HttpStatusCode.Forbidden,await PostStatus(c,csrf,root+"/preview",request with {DraftId=Guid.NewGuid()}));
      request=request with {Reviewed=true,RequestHash=p.RequestHash,ReviewBasis=p.ReviewBasis};
      Assert.Equal(HttpStatusCode.BadRequest,await PostStatus(c,csrf,root+"/commands",request with {Fields=request.Fields with {MailState="NOT_CONFIGURED"}}));
      using var saved=await Post(c,csrf,root+"/commands",request); Assert.Equal(HttpStatusCode.OK,saved.StatusCode);
      using var replay=await Post(c,csrf,root+"/commands",request);
      Assert.Equal(await saved.Content.ReadAsStringAsync(),await replay.Content.ReadAsStringAsync());
      var lookup=root+"/receipts/"+request.RequestId+"?requestHash="+p.RequestHash;
      using var receipt=await c.GetAsync(lookup); Assert.True(receipt.Headers.CacheControl!.NoStore);
      Assert.True((await receipt.Content.ReadFromJsonAsync<TenantSetupReceiptLookup>())!.Found);
      await using (var db=new AuditSphereDbContext(pg.Options))
      {
        Assert.Single(await db.Microsoft365AdministrationEvents.Where(x=>x.SetupRequestId==request.RequestId).ToListAsync());
        await using (var connection=new NpgsqlConnection(pg.ConnectionString))
        {
          await connection.OpenAsync();
          await using var mutation=new NpgsqlCommand("UPDATE m365_administration_events SET reason='Altered' WHERE setup_request_id=@id",connection);
          mutation.Parameters.AddWithValue("id",request.RequestId);
          var refusal=await Assert.ThrowsAsync<PostgresException>(()=>mutation.ExecuteNonQueryAsync());
          Assert.Equal("55000",refusal.SqlState);
        }
        await db.Users.Where(x=>x.Id==f.Admin.Id).ExecuteUpdateAsync(x=>x.SetProperty(u=>u.SessionEpoch,u=>u.SessionEpoch+1));
      }
      using (var revokedReceipt=await c.GetAsync(lookup))
        Assert.Equal(HttpStatusCode.Unauthorized,revokedReceipt.StatusCode);
      using (var revokedRuntime=await c.GetAsync("/api/ui/administration/runtime"))
        Assert.Equal(HttpStatusCode.Unauthorized,revokedRuntime.StatusCode);
    }

  }

  [Fact]
  public async Task RetainedTenantSetupMetadataReceiptBlocksMigrationDowngrade()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-TENANT-SETUP-RETAINED-MIGRATION");
    var seed = await PbcSeed.SeedAsync(pg);
    var sessionId = Guid.CreateVersion7();
    var draftId = Guid.CreateVersion7();
    var requestId = Guid.CreateVersion7();
    var requestHash = new string('c', 64);
    var now = DateTimeOffset.UtcNow;

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.Microsoft365SetupSessions.Add(new Microsoft365SetupSession
      {
        Id = sessionId,
        FirmId = seed.FirmId,
        InstallationId = "synthetic-retained-metadata-test",
        BootstrapProofHash = new string('a', 64),
        CapabilityHash = new string('b', 64),
        ClaimedByUserId = seed.Admin.Id,
        ClaimedAt = now,
        ExpiresAt = now.AddHours(1)
      });
      db.Microsoft365SetupDrafts.Add(new Microsoft365SetupDraft
      {
        Id = draftId,
        FirmId = seed.FirmId,
        SetupSessionId = sessionId,
        ExpectedTenantId = "tenant-test",
        State = Microsoft365RevisionStates.Draft,
        CreatedAt = now,
        UpdatedAt = now
      });
      db.Microsoft365AdministrationEvents.Add(new Microsoft365AdministrationEvent
      {
        Id = Guid.CreateVersion7(),
        FirmId = seed.FirmId,
        ActorUserId = seed.Admin.Id,
        Operation = "TENANT_SETUP_METADATA_SAVED",
        SetupRequestId = requestId,
        SetupRequestHash = requestHash,
        SetupDraftId = draftId,
        SetupRevisionAfter = 2,
        TargetTenantId = "tenant-test",
        OldState = new string('d', 64),
        NewState = new string('e', 64),
        Reason = "Synthetic retained-receipt downgrade safety fixture.",
        Result = "SAVED_LOCAL_METADATA",
        CreatedAt = now
      });
      await db.SaveChangesAsync();
    }

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      // The EF migrator would roll hundreds of unrelated later migrations back to reach this
      // historical boundary, retaining their generated models in one testhost. Exercise the
      // exact first SQL operation from this migration's Down sequence instead; it is the
      // retained-receipt guard that must fail before any schema operation can run.
      var migration = new NativeTenantSetupMetadataReceipts();
      var guard = Assert.IsType<SqlOperation>(migration.DownOperations[0]);
      Assert.True(guard.Sql.Contains(
        "Retained tenant setup receipts prohibit destructive rollback", StringComparison.Ordinal));

      var appliedBefore = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
      Assert.Contains("20261003153640_NativeTenantSetupMetadataReceipts", appliedBefore);
      Assert.Contains("20261009141822_PermanentFileFreeze", appliedBefore);
      await using (var transaction = await db.Database.BeginTransactionAsync())
      {
        var refusal = await Assert.ThrowsAsync<PostgresException>(
          () => db.Database.ExecuteSqlRawAsync(guard.Sql));
        Assert.Equal("P0001", refusal.SqlState);
        Assert.Contains("retained", refusal.MessageText, StringComparison.OrdinalIgnoreCase);
        await transaction.RollbackAsync();
      }

      Assert.Equal(appliedBefore, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
      var retained = await db.Microsoft365AdministrationEvents.SingleAsync(x => x.SetupRequestId == requestId);
      Assert.Equal(requestHash, retained.SetupRequestHash);
      Assert.Equal(draftId, retained.SetupDraftId);
      Assert.Equal(2, retained.SetupRevisionAfter);
    }
  }
  private static async Task<HttpResponseMessage> Post(HttpClient client,string csrf,string path,object value)
  {
    using var request=new HttpRequestMessage(HttpMethod.Post,path) {Content=JsonContent.Create(value)};
    request.Headers.Add("X-XSRF-TOKEN",csrf);
    return await client.SendAsync(request);
  }

  private static async Task<HttpStatusCode> PostStatus(HttpClient client,string csrf,string path,object value)
  {
    using var response=await Post(client,csrf,path,value);
    return response.StatusCode;
  }
}
