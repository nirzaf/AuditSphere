using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Tests;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AuditSphereOps.Api.Tests;

public sealed class EngagementActivityApiTests
{
  [Fact]
  public async Task ActivityRouteEnforcesSessionScopeValidationPagingNoStoreAndReadOnlyBehavior()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-ENGAGEMENT-ACTIVITY");
    var seed = await PbcSeed.SeedAsync(pg);
    var manager = PbcSeed.User(seed.FirmId, "Staff");
    var siblingEngagementId = Guid.NewGuid();
    var requestId = Guid.NewGuid();
    var olderId = Guid.NewGuid();
    var newerId = Guid.NewGuid();
    var now = DateTimeOffset.UtcNow;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.Users.Add(manager);
      db.RoleGrants.Add(PbcSeed.Grant(seed.FirmId, manager, "Manager", seed.ClientId, seed.EngagementId));
      db.Engagements.Add(new AuditSphereOps.Domain.Engagements.Engagement
      {
        Id = siblingEngagementId, FirmId = seed.FirmId, PracticeClientId = seed.ClientId,
        Status = "Active", ProfessionalWorkBlocked = false, CreatedAt = now
      });
      db.PbcRequests.Add(new PbcRequest
      {
        Id = requestId, FirmId = seed.FirmId, ClientId = seed.ClientId, EngagementId = seed.EngagementId,
        Objective = "API activity fixture", EntityScope = "Test entity", PeriodStart = "2026-01-01",
        PeriodEnd = "2026-12-31", Area = "Cash", RequestedFormat = "PDF", ControlTotals = "12 months",
        ClientOwnerUserId = seed.Client.Id, FirmOwnerUserId = manager.Id, ReviewerUserId = seed.Reviewer.Id,
        DueDate = "2026-12-31", Confidentiality = "Confidential", AcceptanceCriteria = "Readable source evidence.",
        State = PbcStates.Sent, Revision = 1, CreatedAt = now.AddMinutes(-5),
        CreatedByUserId = manager.Id, UpdatedAt = now.AddMinutes(-5)
      });
      PbcCommunication Communication(Guid id, DateTimeOffset createdAt, string subject) => new()
      {
        Id = id, FirmId = seed.FirmId, ClientId = seed.ClientId, EngagementId = seed.EngagementId,
        PbcRequestId = requestId, AuthorUserId = manager.Id, Kind = PbcCommunicationKinds.Email,
        Body = "Private request body", RecipientEmail = "client@example.test", Subject = subject,
        PortalUrl = "private-capability", DeliveryState = PbcDeliveryStates.Sent, CreatedAt = createdAt
      };
      db.PbcCommunications.AddRange(
        Communication(olderId, now.AddMinutes(-2), "Older recorded request"),
        Communication(newerId, now.AddMinutes(-1), "Newer recorded request"));
      await db.SaveChangesAsync();
    }

    var path = $"/api/ui/engagements/{seed.EngagementId:D}/activity";
    var registerPath = $"/api/ui/engagements/{seed.EngagementId:D}/communication-register";
    using var managerFactory = Factory(pg, manager);
    using var managerClient = managerFactory.CreateClient(new() { AllowAutoRedirect = false });
    Assert.Equal(HttpStatusCode.Unauthorized, (await managerClient.GetAsync(path)).StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized, (await managerClient.GetAsync(registerPath)).StatusCode);
    await SignIn(managerClient);
    using var register = await managerClient.GetAsync(registerPath);
    Assert.Equal(HttpStatusCode.OK, register.StatusCode);
    Assert.True(register.Headers.CacheControl?.NoStore == true);
    Assert.Empty((await register.Content.ReadFromJsonAsync<EngagementCommunicationRegisterPage>())!.Entries);
    Assert.Equal(HttpStatusCode.NotFound, (await managerClient.GetAsync(registerPath + $"/receipts/{Guid.NewGuid():D}")).StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden, (await managerClient.PostAsJsonAsync(registerPath,
      new RecordEngagementCommunication(Guid.NewGuid(), "MEETING", DateOnly.FromDateTime(now.UtcDateTime), "Synthetic", "No antiforgery token"))).StatusCode);

    var before = await ReadStateAsync(pg, seed.EngagementId);
    using (var defaultResponse = await managerClient.GetAsync(path))
    {
      Assert.Equal(HttpStatusCode.OK, defaultResponse.StatusCode);
      Assert.True(defaultResponse.Headers.CacheControl?.NoStore == true);
      var defaultPage = (await defaultResponse.Content.ReadFromJsonAsync<EngagementActivityPage>())!;
      Assert.Equal(2, defaultPage.Items.Count);
      Assert.False(defaultPage.HasMore);
    }
    using var firstResponse = await managerClient.GetAsync(path + "?pageSize=1");
    Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
    Assert.True(firstResponse.Headers.CacheControl?.NoStore == true);
    var first = (await firstResponse.Content.ReadFromJsonAsync<EngagementActivityPage>())!;
    Assert.Equal(newerId, Assert.Single(first.Items).Id);
    Assert.True(first.HasMore);
    Assert.NotNull(first.NextCursor);

    var cursor = first.NextCursor!;
    var nextPath = path + "?" + string.Join("&", new[]
    {
      "from=" + Uri.EscapeDataString(first.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
      "to=" + Uri.EscapeDataString(first.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
      "snapshotAtUtc=" + Uri.EscapeDataString(first.SnapshotAtUtc.ToString("O", CultureInfo.InvariantCulture)),
      "afterAtUtc=" + Uri.EscapeDataString(cursor.AtUtc.ToString("O", CultureInfo.InvariantCulture)),
      "afterSource=" + cursor.Source.ToString(CultureInfo.InvariantCulture),
      "afterId=" + cursor.Id.ToString("D"),
      "pageSize=1"
    });
    using var secondResponse = await managerClient.GetAsync(nextPath);
    Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
    var second = (await secondResponse.Content.ReadFromJsonAsync<EngagementActivityPage>())!;
    Assert.Equal(first.SnapshotAtUtc, second.SnapshotAtUtc);
    Assert.Equal(olderId, Assert.Single(second.Items).Id);
    Assert.False(second.HasMore);
    Assert.Null(second.NextCursor);

    var partial = await managerClient.GetAsync(path + "?afterAtUtc=" + Uri.EscapeDataString(now.ToString("O", CultureInfo.InvariantCulture)));
    Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);
    Assert.Equal("activity.cursor-invalid", await ErrorCodeAsync(partial));
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var longWindow = await managerClient.GetAsync(path + $"?from={today.AddDays(-90):yyyy-MM-dd}&to={today:yyyy-MM-dd}");
    Assert.Equal(HttpStatusCode.BadRequest, longWindow.StatusCode);
    Assert.Equal("activity.range-invalid", await ErrorCodeAsync(longWindow));

    using var sibling = await managerClient.GetAsync($"/api/ui/engagements/{siblingEngagementId:D}/activity");
    using var unknown = await managerClient.GetAsync($"/api/ui/engagements/{Guid.NewGuid():D}/activity");
    Assert.Equal(HttpStatusCode.Forbidden, sibling.StatusCode);
    Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
    Assert.Equal(await sibling.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());

    using (var staffFactory = Factory(pg, seed.Staff))
    using (var staff = staffFactory.CreateClient())
    {
      await SignIn(staff);
      Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(path)).StatusCode);
    }
    using (var clientFactory = Factory(pg, seed.Client))
    using (var client = clientFactory.CreateClient())
    {
      await SignIn(client);
      Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
      Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(registerPath)).StatusCode);
    }

    using (var post = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { value = "unsupported" }) })
    using (var response = await managerClient.SendAsync(post))
      Assert.False(response.IsSuccessStatusCode);
    Assert.Equal(before, await ReadStateAsync(pg, seed.EngagementId));

    await using (var db = new AuditSphereDbContext(pg.Options))
      await db.Users.Where(x => x.Id == manager.Id)
        .ExecuteUpdateAsync(update => update.SetProperty(x => x.SessionEpoch, x => x.SessionEpoch + 1));
    Assert.Equal(HttpStatusCode.Unauthorized, (await managerClient.GetAsync(path)).StatusCode);
    Assert.Equal(before, await ReadStateAsync(pg, seed.EngagementId));
  }

  [Fact]
  public async Task ActivityPageRefusesRowsWhenGrantIsRevokedAfterSourcePageIsRead()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("API-ENGAGEMENT-ACTIVITY-READ-FENCE");
    var seed = await PbcSeed.SeedAsync(pg);
    var manager = PbcSeed.User(seed.FirmId, "Staff");
    var requestId = Guid.NewGuid();
    var communicationId = Guid.NewGuid();
    var now = DateTimeOffset.UtcNow;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.Users.Add(manager);
      db.RoleGrants.Add(PbcSeed.Grant(seed.FirmId, manager, "Manager", seed.ClientId, seed.EngagementId));
      db.PbcRequests.Add(new PbcRequest
      {
        Id = requestId, FirmId = seed.FirmId, ClientId = seed.ClientId, EngagementId = seed.EngagementId,
        Objective = "Activity revocation fixture", EntityScope = "Synthetic", PeriodStart = "2026-01-01",
        PeriodEnd = "2026-12-31", Area = "Cash", RequestedFormat = "PDF", ControlTotals = "12 months",
        ClientOwnerUserId = seed.Client.Id, FirmOwnerUserId = manager.Id, ReviewerUserId = seed.Reviewer.Id,
        DueDate = "2026-12-31", Confidentiality = "Confidential", AcceptanceCriteria = "Synthetic fixture only.",
        State = PbcStates.Sent, Revision = 1, CreatedAt = now.AddMinutes(-2),
        CreatedByUserId = manager.Id, UpdatedAt = now.AddMinutes(-2)
      });
      db.PbcCommunications.Add(new PbcCommunication
      {
        Id = communicationId, FirmId = seed.FirmId, ClientId = seed.ClientId, EngagementId = seed.EngagementId,
        PbcRequestId = requestId, AuthorUserId = manager.Id, Kind = PbcCommunicationKinds.Email,
        Body = "Private synthetic body", RecipientEmail = "client@example.test", Subject = "Race fixture",
        PortalUrl = "synthetic-capability", DeliveryState = PbcDeliveryStates.Sent, CreatedAt = now.AddMinutes(-1)
      });
      await db.SaveChangesAsync();
    }

    var interceptor = new RevokeManagerGrantAfterActivityRowsRead(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == seed.FirmId && x.UserId == manager.Id &&
        x.Role == "Manager" && x.ClientId == seed.ClientId && x.EngagementId == seed.EngagementId && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    using var factory = Factory(pg, manager, interceptor);
    using var client = factory.CreateClient();
    await SignIn(client);
    var path = $"/api/ui/engagements/{seed.EngagementId:D}/activity";

    using (var allowed = await client.GetAsync(path))
    {
      Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
      var page = (await allowed.Content.ReadFromJsonAsync<EngagementActivityPage>())!;
      Assert.Equal(communicationId, Assert.Single(page.Items).Id);
    }

    interceptor.Arm();
    using var revoked = await client.GetAsync(path);
    var body = await revoked.Content.ReadAsStringAsync();
    Assert.True(interceptor.SourceRowsRead, "The source page must be read before the Manager grant is revoked.");
    Assert.True(interceptor.Fired, "The scoped Manager grant must be revoked after the source read.");
    Assert.Equal(1, interceptor.RevokedGrantCount);
    Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    Assert.DoesNotContain(communicationId.ToString("D"), body, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("PBC email recorded", body, StringComparison.Ordinal);
  }

  private static StandaloneApiApplicationFactory Factory(OwnedPostgresDatabase pg, AppUser user,
    DbCommandInterceptor? interceptor = null)
  {
    var settings = new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = pg.ConnectionString,
      ["DevelopmentIdentity:Enabled"] = "true",
      ["DevelopmentIdentity:Subject"] = user.Subject,
      ["DevelopmentIdentity:TenantId"] = user.TenantId,
      ["ExternalEffects:Enabled"] = "false",
      ["Application:AllowSimulationAdapters"] = "true"
    };
    if (interceptor is null) return new(settings);
    return new(settings, services =>
    {
      services.RemoveAll<IDbContextFactory<AuditSphereDbContext>>();
      services.AddSingleton<IDbContextFactory<AuditSphereDbContext>>(
        new InterceptingContextFactory(new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options)
          .AddInterceptors(interceptor).Options));
    });
  }

  private sealed class RevokeManagerGrantAfterActivityRowsRead(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed;
    private int sourceRowsRead;
    private int fired;
    private int revokedGrantCount;

    public bool SourceRowsRead => Volatile.Read(ref sourceRowsRead) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref sourceRowsRead, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      var sql = command.CommandText;
      if (Volatile.Read(ref armed) == 1 && sql.Contains("pbc_communications", StringComparison.OrdinalIgnoreCase) &&
          sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase) && sql.Contains("LIMIT", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
      {
        Interlocked.Exchange(ref sourceRowsRead, 1);
        Volatile.Write(ref revokedGrantCount, await revoke());
      }
      return result;
    }
  }

  private sealed class InterceptingContextFactory(DbContextOptions<AuditSphereDbContext> options)
    : IDbContextFactory<AuditSphereDbContext>
  {
    public AuditSphereDbContext CreateDbContext() => new(options);
  }

  private static async Task SignIn(HttpClient client)
  {
    await client.GetAsync("/auth/sign-in");
    using var session = await client.GetAsync("/api/ui/session");
    Assert.Equal(HttpStatusCode.OK, session.StatusCode);
  }

  private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
  {
    using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    return body.RootElement.GetProperty("code").GetString()!;
  }

  private static async Task<string> ReadStateAsync(OwnedPostgresDatabase pg, Guid engagementId)
  {
    await using var db = new AuditSphereDbContext(pg.Options);
    var state = new
    {
      Communications = await db.PbcCommunications.Where(x => x.EngagementId == engagementId).CountAsync(),
      Uploads = await db.PbcUploadIntents.Where(x => x.EngagementId == engagementId).CountAsync(),
      Notes = await db.ProcedureReviewNotes.Where(x => x.EngagementId == engagementId).CountAsync(),
      DurableOperations = await db.DurableOperations.CountAsync(x => x.EngagementId == engagementId),
      Decisions = await db.AuditProcedureReviews.Where(x => x.EngagementId == engagementId).CountAsync(),
      Approvals = await db.MaterialityApprovals.Where(x => x.EngagementId == engagementId).CountAsync(),
      Tasks = await db.WorkTasks.Where(x => x.EngagementId == engagementId)
        .OrderBy(x => x.Id).Select(x => new { x.Id, x.Status, x.CompletedAt }).ToArrayAsync()
    };
    return JsonSerializer.Serialize(state);
  }
}
