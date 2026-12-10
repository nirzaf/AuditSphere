using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Data.Common;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Application.Documents;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Domain.Tests;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace AuditSphereOps.Api.Tests;

[Trait("Category", "ClientDocuments")]
public sealed class PbcHttpTests
{
  [Fact]
  public async Task InboxRefusesProjectionWhenStaffGrantIsRevokedAfterCommunicationRowsAreRead()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PBC-INBOX-READ-REVOCATION");
    var fixture = await PbcSeed.SeedAsync(pg);
    var requestId = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, fixture,
      PbcSeed.Actor(fixture.Staff, "Staff"), PbcSeed.Actor(fixture.Client, "ClientUser"));
    using var ownedRoot = new OwnedApiRoot();
    var interceptor = new RevokePbcInboxStaffAfterCommunicationsRead(async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      return await revoke.RoleGrants.Where(x => x.FirmId == fixture.FirmId && x.UserId == fixture.Staff.Id &&
        x.Role == "Staff" && x.ClientId == fixture.ClientId && x.EngagementId == fixture.EngagementId && x.RevokedAt == null)
        .ExecuteUpdateAsync(x => x.SetProperty(g => g.RevokedAt, DateTimeOffset.UtcNow));
    });
    using var factory = CreateFactory(pg.ConnectionString, fixture.Staff, ownedRoot.Path, configureServices: services =>
    {
      services.RemoveAll<IDbContextFactory<AuditSphereDbContext>>();
      services.RemoveAll<DbContextOptions<AuditSphereDbContext>>();
      services.AddDbContextFactory<AuditSphereDbContext>(options =>
        options.UseNpgsql(pg.ConnectionString).AddInterceptors(interceptor));
    });
    using var client = await SignInAsync(factory, fixture.Staff);
    var path = $"/api/ui/engagements/{fixture.EngagementId:D}/pbc";

    using (var allowed = await client.GetAsync(path))
    {
      Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
      Assert.Contains(requestId.ToString("D"), await allowed.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    interceptor.Arm();
    using var revoked = await client.GetAsync(path);
    var body = await revoked.Content.ReadAsStringAsync();
    Assert.True(interceptor.CommunicationsRead, "The communication rows must be read before revoking the exact staff grant.");
    Assert.True(interceptor.Fired, "The grant must be revoked after the inbox projection read.");
    Assert.Equal(1, interceptor.RevokedGrantCount);
    Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    Assert.DoesNotContain(requestId.ToString("D"), body, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("Bank statements", body, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData("revoke")]
  [InlineData("source")]
  public async Task LocalDownloadRechecksAuthorityAndExactSourceBeforeReleasingContent(string change)
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PBC-LOCAL-RELEASE-FENCE");
    var fixture = await PbcSeed.SeedAsync(pg);
    using var ownedRoot = new OwnedApiRoot();
    var bytes = "%PDF-1.7 local release-boundary fixture"u8.ToArray();
    var (uploadId, _) = await ArrangeRegisteredUploadAsync(pg, fixture, ownedRoot.Path, bytes);
    var barrier = new LocalDownloadReadBarrier(async () =>
    {
      await using var writer = new AuditSphereDbContext(pg.Options);
      if (change == "revoke")
      {
        var grantId = await writer.RoleGrants.Where(x => x.FirmId == fixture.FirmId &&
          x.UserId == fixture.Staff.Id && x.Role == "Staff" && x.RevokedAt == null).Select(x => x.Id).SingleAsync();
        var revoked = await RoleAdministrationService.RevokeRoleGrantAsync(writer,
          PbcSeed.Actor(fixture.Admin, "Administrator"), new(grantId));
        Assert.True(revoked.Succeeded, revoked.Message);
      }
      else
      {
        var registration = await writer.PbcDocumentRegistrations.AsNoTracking().SingleAsync(x => x.PbcUploadIntentId == uploadId);
        var activated = await PbcService.ActivateRemoteReadAsync(writer, PbcSeed.Actor(fixture.Admin, "Administrator"),
          new(uploadId, registration.Id, 0, "Synthetic release-boundary source change"));
        Assert.True(activated.Succeeded, activated.Message);
      }
    });
    using var factory = CreateFactory(pg.ConnectionString, fixture.Staff, ownedRoot.Path, configureServices: services =>
    {
      services.RemoveAll<IDbContextFactory<AuditSphereDbContext>>();
      services.RemoveAll<DbContextOptions<AuditSphereDbContext>>();
      services.AddDbContextFactory<AuditSphereDbContext>(options => options.UseNpgsql(pg.ConnectionString).AddInterceptors(barrier));
    });
    using var client = await SignInAsync(factory, fixture.Staff);
    var url = $"/api/pbc/uploads/{uploadId:D}/download";
    using (var unchanged = await client.GetAsync(url))
    {
      Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
      Assert.Equal(bytes, await unchanged.Content.ReadAsByteArrayAsync());
    }
    barrier.Enabled = true;
    using var refused = await client.GetAsync(url);
    Assert.True(barrier.Invoked);
    Assert.Equal(change == "revoke" ? HttpStatusCode.Unauthorized : HttpStatusCode.Conflict, refused.StatusCode);
    Assert.Null(refused.Content.Headers.ContentDisposition);
    Assert.DoesNotContain("local release-boundary fixture", await refused.Content.ReadAsStringAsync());
  }

  [Fact]
  [Trait("CaseId", "PBC-REVISION-EXACT-01")]
  public async Task InboxAndReviewerCommandsPreserveInt64RevisionsBeyondJavaScriptSafeInteger()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PBC-REVISION-EXACT-01");
    var transfer = await PbcSeed.CreateTransferHarnessAsync(pg);
    try
    {
      Assert.True(await transfer.Worker.ProcessNextAsync());

      const long requestRevision = 9_007_199_254_740_993;
      const long sourceRequestRevision = 9_007_199_254_740_992;
      long uploadRevision;
      await using (var seed = new AuditSphereDbContext(pg.Options))
      {
        var request = await seed.PbcRequests.SingleAsync(x => x.Id == transfer.RequestId);
        var upload = await seed.PbcUploadIntents.SingleAsync(x => x.Id == transfer.Staged.UploadIntentId);
        request.Revision = requestRevision;
        upload.RequestRevision = sourceRequestRevision;
        uploadRevision = upload.Revision;
        await seed.SaveChangesAsync();
      }

      using var ownedRoot = new OwnedApiRoot();
      using var factory = CreateFactory(pg.ConnectionString, transfer.Fixture.Reviewer, ownedRoot.Path);
      using var client = await SignInAsync(factory, transfer.Fixture.Reviewer);
      using (var inbox = await client.GetAsync($"/api/ui/engagements/{transfer.Fixture.EngagementId:D}/pbc"))
      {
        Assert.Equal(HttpStatusCode.OK, inbox.StatusCode);
        using var payload = JsonDocument.Parse(await inbox.Content.ReadAsStringAsync());
        var request = payload.RootElement.GetProperty("requests").EnumerateArray()
          .Single(x => x.GetProperty("id").GetGuid() == transfer.RequestId);
        Assert.Equal(PbcStates.Received, request.GetProperty("state").GetString());
        Assert.Equal(requestRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
          request.GetProperty("revision").GetString());
        var upload = request.GetProperty("intents").EnumerateArray()
          .Single(x => x.GetProperty("id").GetGuid() == transfer.Staged.UploadIntentId);
        Assert.Equal("COMPLETED", upload.GetProperty("transferState").GetString());
        Assert.Equal(sourceRequestRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
          upload.GetProperty("requestRevision").GetString());
        Assert.Equal(uploadRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
          upload.GetProperty("revision").GetString());
      }

      var stateUrl = $"/api/ui/pbc-requests/{transfer.RequestId:D}/state";
      using (var numericRevision = await client.PostAsJsonAsync(stateUrl, new
      {
        state = PbcStates.UnderReview,
        expectedRevision = requestRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        clarificationReason = (string?)null,
        reviewedUploadIntentId = (Guid?)null,
        reviewedUploadRevision = uploadRevision,
        reviewedContentSha256Hex = (string?)null
      }))
        Assert.Equal(HttpStatusCode.BadRequest, numericRevision.StatusCode);

      using (var beginReview = await client.PostAsJsonAsync(stateUrl, new
      {
        state = PbcStates.UnderReview,
        expectedRevision = requestRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        clarificationReason = (string?)null,
        reviewedUploadIntentId = (Guid?)null,
        reviewedUploadRevision = (string?)null,
        reviewedContentSha256Hex = (string?)null
      }))
        Assert.True(beginReview.StatusCode == HttpStatusCode.OK,
          $"Begin review returned {(int)beginReview.StatusCode}: {await beginReview.Content.ReadAsStringAsync()}");

      using (var largeButDifferentUploadRevision = await client.PostAsJsonAsync(stateUrl, new
      {
        state = PbcStates.Accepted,
        expectedRevision = (requestRevision + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        clarificationReason = (string?)null,
        reviewedUploadIntentId = transfer.Staged.UploadIntentId,
        reviewedUploadRevision = "9007199254740995",
        reviewedContentSha256Hex = transfer.Staged.DeclaredSha256Hex
      }))
        Assert.Contains("pbc.acceptance-source-changed", await largeButDifferentUploadRevision.Content.ReadAsStringAsync());

      using (var accept = await client.PostAsJsonAsync(stateUrl, new
      {
        state = PbcStates.Accepted,
        expectedRevision = (requestRevision + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        clarificationReason = (string?)null,
        reviewedUploadIntentId = transfer.Staged.UploadIntentId,
        reviewedUploadRevision = uploadRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        reviewedContentSha256Hex = transfer.Staged.DeclaredSha256Hex
      }))
        Assert.True(accept.StatusCode == HttpStatusCode.OK,
          $"Accept returned {(int)accept.StatusCode}: {await accept.Content.ReadAsStringAsync()}");

      using (var inbox = await client.GetAsync($"/api/ui/engagements/{transfer.Fixture.EngagementId:D}/pbc"))
      {
        Assert.Equal(HttpStatusCode.OK, inbox.StatusCode);
        using var payload = JsonDocument.Parse(await inbox.Content.ReadAsStringAsync());
        var request = payload.RootElement.GetProperty("requests").EnumerateArray()
          .Single(x => x.GetProperty("id").GetGuid() == transfer.RequestId);
        Assert.Equal((requestRevision + 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
          request.GetProperty("revision").GetString());
        var acceptance = request.GetProperty("acceptance");
        Assert.Equal(sourceRequestRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
          acceptance.GetProperty("sourceRequestRevision").GetString());
        Assert.Equal(uploadRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
          acceptance.GetProperty("uploadIntentRevision").GetString());
      }
    }
    finally
    {
      PbcSeed.DeleteDirectory(transfer.Staged.StagingRoot);
    }
  }

  private sealed class LocalDownloadReadBarrier(Func<Task> change) : DbCommandInterceptor
  {
    public bool Enabled { get; set; }
    private int invoked;
    public bool Invoked => Volatile.Read(ref invoked) != 0;
    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Enabled && command.CommandText.Contains("pbc_upload_chunks", StringComparison.Ordinal) &&
          Interlocked.CompareExchange(ref invoked, 1, 0) == 0) await change();
      return result;
    }
  }

  private sealed class RevokePbcInboxStaffAfterCommunicationsRead(Func<Task<int>> revoke) : DbCommandInterceptor
  {
    private int armed;
    private int communicationsRead;
    private int fired;
    private int revokedGrantCount;

    public bool CommunicationsRead => Volatile.Read(ref communicationsRead) == 1;
    public bool Fired => Volatile.Read(ref fired) == 1;
    public int RevokedGrantCount => Volatile.Read(ref revokedGrantCount);

    public void Arm()
    {
      Interlocked.Exchange(ref communicationsRead, 0);
      Interlocked.Exchange(ref fired, 0);
      Interlocked.Exchange(ref revokedGrantCount, 0);
      Volatile.Write(ref armed, 1);
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
      CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
      if (Volatile.Read(ref armed) == 1 && command.CommandText.Contains("pbc_communications", StringComparison.OrdinalIgnoreCase) &&
          Interlocked.CompareExchange(ref fired, 1, 0) == 0)
      {
        Interlocked.Exchange(ref communicationsRead, 1);
        Volatile.Write(ref revokedGrantCount, await revoke());
      }
      return result;
    }
  }

  [Fact]
  [Trait("CaseId", "PROP-API-01")]
  public async Task UnauthenticatedAndForgedOriginRequestsHaveNoTransferEffect()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PROP-API-01");
    var fixture = await PbcSeed.SeedAsync(pg);
    var clientActor = PbcSeed.Actor(fixture.Client, "ClientUser");
    var requestId = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, fixture,
      PbcSeed.Actor(fixture.Staff, "Staff"), clientActor);
    using var ownedRoot = new OwnedApiRoot();
    var root = ownedRoot.Path;
    using var factory = CreateFactory(pg.ConnectionString, fixture.Client, root);
    using var anonymous = factory.CreateClient(new() { AllowAutoRedirect = false });
    var uploadId = Guid.NewGuid();
    using var anonymousChunk = await anonymous.PostAsync(
      $"/api/pbc/uploads/{uploadId:D}/chunks/0", new ByteArrayContent("fixture"u8.ToArray()));
    using var anonymousDownload = await anonymous.GetAsync($"/api/pbc/uploads/{uploadId:D}/download");
    Assert.Equal(HttpStatusCode.Unauthorized, anonymousChunk.StatusCode);
    Assert.Equal(HttpStatusCode.Unauthorized, anonymousDownload.StatusCode);
    Assert.DoesNotContain("text/html", anonymousChunk.Content.Headers.ContentType?.MediaType ?? "");

    var started = await StartUploadAsync(pg, fixture, clientActor, requestId, "origin.txt"u8.ToArray());
    using var signedIn = await SignInAsync(factory, fixture.Client, includeXsrf: false);
    using var missing = ChunkRequest(started.UploadIntentId, 0, "origin.txt"u8.ToArray(), started.Capability,
      origin: null);
    using var missingResponse = await signedIn.SendAsync(missing);
    Assert.Equal(HttpStatusCode.Forbidden, missingResponse.StatusCode);

    using var missingCsrf = ChunkRequest(started.UploadIntentId, 0, "origin.txt"u8.ToArray(), started.Capability);
    using var missingCsrfResponse = await signedIn.SendAsync(missingCsrf);
    Assert.Equal(HttpStatusCode.Forbidden, missingCsrfResponse.StatusCode);

    using var forged = ChunkRequest(started.UploadIntentId, 0, "origin.txt"u8.ToArray(), started.Capability,
      origin: "https://attacker.invalid");
    using var forgedResponse = await signedIn.SendAsync(forged);
    Assert.Equal(HttpStatusCode.Forbidden, forgedResponse.StatusCode);
    await using var verify = new AuditSphereDbContext(pg.Options);
    Assert.Empty(await verify.PbcUploadChunks.AsNoTracking().ToListAsync());
    Assert.False(Directory.Exists(root));
  }

  [Fact]
  [Trait("CaseId", "PROP-API-02")]
  public async Task InvalidAndOverLimitChunksFailWithoutAcceptedReceipts()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PROP-API-02");
    var fixture = await PbcSeed.SeedAsync(pg);
    var actor = PbcSeed.Actor(fixture.Client, "ClientUser");
    var requestId = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, fixture,
      PbcSeed.Actor(fixture.Staff, "Staff"), actor);
    using var ownedRoot = new OwnedApiRoot();
    var root = ownedRoot.Path;
    using var factory = CreateFactory(pg.ConnectionString, fixture.Client, root);
    using var client = await SignInAsync(factory, fixture.Client);
    var bytes = "bounded upload test"u8.ToArray();
    var upload = await StartUploadAsync(pg, fixture, actor, requestId, bytes);

    using var invalidIndex = ChunkRequest(upload.UploadIntentId, -1, bytes, upload.Capability);
    using var invalidIndexResponse = await client.SendAsync(invalidIndex);
    Assert.Equal(HttpStatusCode.BadRequest, invalidIndexResponse.StatusCode);

    using var invalidOffset = ChunkRequest(upload.UploadIntentId, 0, bytes, upload.Capability, offset: 1);
    using var invalidOffsetResponse = await client.SendAsync(invalidOffset);
    Assert.Equal(HttpStatusCode.Conflict, invalidOffsetResponse.StatusCode);

    using var invalidHash = ChunkRequest(upload.UploadIntentId, 0, bytes, upload.Capability,
      hash: new string('0', 64));
    using var invalidHashResponse = await client.SendAsync(invalidHash);
    Assert.Equal(HttpStatusCode.BadRequest, invalidHashResponse.StatusCode);

    using var invalidCapability = ChunkRequest(upload.UploadIntentId, 0, bytes, "expired-capability");
    using var invalidCapabilityResponse = await client.SendAsync(invalidCapability);
    Assert.Equal(HttpStatusCode.Forbidden, invalidCapabilityResponse.StatusCode);

    var declaredOversize = new byte[PbcService.MaxChunkBytes + 1];
    using var declared = ChunkRequest(upload.UploadIntentId, 0, declaredOversize, upload.Capability);
    using var declaredResponse = await client.SendAsync(declared);
    Assert.Equal(HttpStatusCode.RequestEntityTooLarge, declaredResponse.StatusCode);

    using var streamed = new HttpRequestMessage(HttpMethod.Post,
      $"/api/pbc/uploads/{upload.UploadIntentId:D}/chunks/0");
    streamed.Headers.TryAddWithoutValidation("Origin", "http://localhost");
    streamed.Headers.TryAddWithoutValidation("X-Upload-Offset", "0");
    streamed.Headers.TryAddWithoutValidation("X-Content-SHA256", Convert.ToHexString(SHA256.HashData(declaredOversize)).ToLowerInvariant());
    streamed.Headers.TryAddWithoutValidation("X-Pbc-Upload-Capability", upload.Capability);
    streamed.Content = new UnknownLengthContent(declaredOversize);
    using var streamedResponse = await client.SendAsync(streamed);
    Assert.Equal(HttpStatusCode.RequestEntityTooLarge, streamedResponse.StatusCode);

    using var cancelled = new HttpRequestMessage(HttpMethod.Post,
      $"/api/pbc/uploads/{upload.UploadIntentId:D}/chunks/0");
    cancelled.Headers.TryAddWithoutValidation("Origin", "http://localhost");
    cancelled.Headers.TryAddWithoutValidation("X-Upload-Offset", "0");
    cancelled.Headers.TryAddWithoutValidation("X-Content-SHA256", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    cancelled.Headers.TryAddWithoutValidation("X-Pbc-Upload-Capability", upload.Capability);
    cancelled.Content = new CancellationContent(bytes);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(cancelled, cancellation.Token));

    await using var verify = new AuditSphereDbContext(pg.Options);
    Assert.Empty(await verify.PbcUploadChunks.AsNoTracking().ToListAsync());
    Assert.Empty(Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) : []);
  }

  [Fact]
  [Trait("CaseId", "PROP-API-03")]
  public async Task DuplicateChunkIsIdempotentChangedBytesConflictAndUnusedStagingIsRemoved()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PROP-API-03");
    var fixture = await PbcSeed.SeedAsync(pg);
    var actor = PbcSeed.Actor(fixture.Client, "ClientUser");
    var requestId = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, fixture,
      PbcSeed.Actor(fixture.Staff, "Staff"), actor);
    using var ownedRoot = new OwnedApiRoot();
    var root = ownedRoot.Path;
    using var factory = CreateFactory(pg.ConnectionString, fixture.Client, root);
    using var client = await SignInAsync(factory, fixture.Client);
    var bytes = "synthetic duplicate chunk"u8.ToArray();
    var upload = await StartUploadAsync(pg, fixture, actor, requestId, bytes);

    using var first = await client.SendAsync(ChunkRequest(upload.UploadIntentId, 0, bytes, upload.Capability));
    using var duplicate = await client.SendAsync(ChunkRequest(upload.UploadIntentId, 0, bytes, upload.Capability));
    using var changed = await client.SendAsync(ChunkRequest(upload.UploadIntentId, 0,
      "changed chunk"u8.ToArray(), upload.Capability));
    Assert.Equal(HttpStatusCode.OK, first.StatusCode);
    Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
    Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

    await using var verify = new AuditSphereDbContext(pg.Options);
    Assert.Single(await verify.PbcUploadChunks.AsNoTracking().ToListAsync());
    Assert.Single(Directory.EnumerateFiles(Path.Combine(root, fixture.FirmId.ToString("N"),
      upload.UploadIntentId.ToString("N"))));
  }

  [Fact]
  [Trait("CaseId", "PROP-API-04")]
  public async Task DownloadIsScopedAndReturnsExactBytesWithSafeHeaders()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PROP-API-04");
    var fixture = await PbcSeed.SeedAsync(pg);
    var staff = PbcSeed.Actor(fixture.Staff, "Staff");
    var clientActor = PbcSeed.Actor(fixture.Client, "ClientUser");
    var requestId = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, fixture, staff, clientActor);
    using var ownedRoot = new OwnedApiRoot();
    var root = ownedRoot.Path;
    using var clientFactory = CreateFactory(pg.ConnectionString, fixture.Client, root);
    using var uploadClient = await SignInAsync(clientFactory, fixture.Client);
    var expiredBytes = "synthetic expired upload"u8.ToArray();
    var expired = await StartUploadAsync(pg, fixture, clientActor, requestId, expiredBytes);
    await using (var expire = new AuditSphereDbContext(pg.Options))
      await expire.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE pbc_upload_intents
        SET created_at = statement_timestamp() - interval '2 days',
            expires_at = statement_timestamp() - interval '1 day'
        WHERE firm_id = {fixture.FirmId} AND id = {expired.UploadIntentId}
        """);
    using (var expiredRequest = ChunkRequest(expired.UploadIntentId, 0, expiredBytes, expired.Capability))
    using (var expiredResponse = await uploadClient.SendAsync(expiredRequest))
      Assert.Equal(HttpStatusCode.BadRequest, expiredResponse.StatusCode);
    await using (var verifyExpired = new AuditSphereDbContext(pg.Options))
    {
      Assert.Empty(await verifyExpired.PbcUploadChunks.AsNoTracking()
        .Where(x => x.PbcUploadIntentId == expired.UploadIntentId).ToListAsync());
      Assert.Empty(Directory.Exists(root) ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories) : []);
    }
    var bytes = "%PDF-1.7 exact API download"u8.ToArray();
    var upload = await StartUploadAsync(pg, fixture, clientActor, requestId, bytes);
    using var chunk = await uploadClient.SendAsync(ChunkRequest(upload.UploadIntentId, 0, bytes, upload.Capability));
    Assert.Equal(HttpStatusCode.OK, chunk.StatusCode);
    var contextFactory = new OperationContextFactory(new PbcSeed.OptionsDbContextFactory(pg.Options));
    var transferHandler = new PbcDocumentTransferHandler(contextFactory,
      new SimulationPbcProviderSink(Path.Combine(root, "provider")));
    var operationStore = new PostgresOperationStore(contextFactory);
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var completed = await PbcService.CompleteUploadAsync(db, staff,
        new CompletePbcUploadRequest(upload.UploadIntentId,
          Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()), operationStore, transferHandler);
      Assert.True(completed.Succeeded, completed.ErrorCode);
    }
    var options = new WorkerOptions(fixture.FirmId, "Test", AllowSimulationAdapters: true);
    var discovery = new PbcTransferDiscovery(contextFactory, operationStore,
      transferHandler, options);
    var workerHost = new AuditSphereOps.Worker.Worker(
      new OperationDispatcher(operationStore, new DurableOperationRegistry([transferHandler], options), options),
      [discovery], NullLogger<AuditSphereOps.Worker.Worker>.Instance);
    Assert.True(await workerHost.ProcessNextAsync());

    using var factory = CreateFactory(pg.ConnectionString, fixture.Staff, root);
    using var client = await SignInAsync(factory, fixture.Staff);
    using var response = await client.GetAsync($"/api/pbc/uploads/{upload.UploadIntentId:D}/download");
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    Assert.Contains("attachment", response.Content.Headers.ContentDisposition?.ToString() ?? "");
    Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());

    using var clientDownload = await uploadClient.GetAsync($"/api/pbc/uploads/{upload.UploadIntentId:D}/download");
    Assert.Equal(HttpStatusCode.Forbidden, clientDownload.StatusCode);

    var unrelatedClient = PbcSeed.User(fixture.FirmId, "Client");
    var unrelatedClientId = Guid.NewGuid();
    var unrelatedEngagementId = Guid.NewGuid();
    await using (var seedOther = new AuditSphereDbContext(pg.Options))
    {
      seedOther.PracticeClients.Add(new PracticeClient
      {
        Id = unrelatedClientId, FirmId = fixture.FirmId, LegalName = "UNRELATED SYNTHETIC CLIENT",
        CreatedAt = DateTimeOffset.UtcNow
      });
      seedOther.Engagements.Add(new Engagement
      {
        Id = unrelatedEngagementId, FirmId = fixture.FirmId, PracticeClientId = unrelatedClientId,
        Status = "Active", ProfessionalWorkBlocked = false, CreatedAt = DateTimeOffset.UtcNow
      });
      seedOther.ClientSafetyStates.Add(new ClientSafetyState { Id = unrelatedClientId, FirmId = fixture.FirmId });
      seedOther.Users.Add(unrelatedClient);
      seedOther.RoleGrants.Add(PbcSeed.Grant(fixture.FirmId, unrelatedClient, "ClientUser",
        unrelatedClientId, unrelatedEngagementId));
      await seedOther.SaveChangesAsync();
    }
    using var wrongScopeFactory = CreateFactory(pg.ConnectionString, unrelatedClient, root);
    using var wrongScope = await SignInAsync(wrongScopeFactory, unrelatedClient);
    using var sibling = await wrongScope.GetAsync($"/api/pbc/uploads/{upload.UploadIntentId:D}/download");
    Assert.Equal(HttpStatusCode.Forbidden, sibling.StatusCode);

    var outsidePath = Path.Combine(Path.GetTempPath(), "AuditSphereOps-api-escape-" + Guid.NewGuid().ToString("N"));
    try
    {
      var traversalBytes = "synthetic traversal boundary"u8.ToArray();
      var traversalRequestId = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, fixture, staff, clientActor);
      var traversalStart = await StartUploadAsync(pg, fixture, clientActor, traversalRequestId, traversalBytes);
      await File.WriteAllBytesAsync(outsidePath, traversalBytes);
      await using (var maliciousBoundary = new AuditSphereDbContext(pg.Options))
      {
        var staged = await PbcService.RecordChunkAsync(maliciousBoundary, clientActor,
          new RecordPbcUploadChunkRequest(traversalStart.UploadIntentId, 0, 0, traversalBytes.Length,
            Convert.ToHexString(SHA256.HashData(traversalBytes)).ToLowerInvariant(),
            traversalStart.Capability, outsidePath));
        Assert.True(staged.Succeeded, staged.ErrorCode);
      }
      await using (var complete = new AuditSphereDbContext(pg.Options))
      {
        var staged = await PbcService.CompleteUploadAsync(complete, staff,
          new CompletePbcUploadRequest(traversalStart.UploadIntentId,
            Convert.ToHexString(SHA256.HashData(traversalBytes)).ToLowerInvariant()), operationStore, transferHandler);
        Assert.True(staged.Succeeded, staged.ErrorCode);
      }
      Assert.True(await workerHost.ProcessNextAsync());
      using var traversal = await client.GetAsync($"/api/pbc/uploads/{traversalStart.UploadIntentId:D}/download");
      Assert.Equal(HttpStatusCode.Forbidden, traversal.StatusCode);
    }
    finally
    {
      try { File.Delete(outsidePath); } catch (IOException) { }
    }
  }

  [Fact]
  public async Task RemoteDownloadKeepsTheContractAndReleasesNothingWithoutVerifiedCurrentAuthority()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PBC-REMOTE-DOWNLOAD");
    var fixture = await PbcSeed.SeedAsync(pg);
    using var ownedRoot = new OwnedApiRoot();
    var root = ownedRoot.Path;
    var bytes = "%PDF-1.7 remote primary API download"u8.ToArray();
    var (uploadId, sha) = await ArrangeRegisteredUploadAsync(pg, fixture, root, bytes);
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var registration = await db.PbcDocumentRegistrations.AsNoTracking().SingleAsync(x => x.PbcUploadIntentId == uploadId);
      var activated = await PbcService.ActivateRemoteReadAsync(db, PbcSeed.Actor(fixture.Admin, "Administrator"),
        new PbcReadDispositionRequest(uploadId, registration.Id, 0, "Synthetic remote-read pilot"));
      Assert.True(activated.Succeeded, activated.ErrorCode);
    }
    // Remote-only: the response must not depend on the retained staged chunks.
    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.Delete(file);

    var reader = new StubRemoteReader(bytes);
    using var factory = CreateFactory(pg.ConnectionString, fixture.Staff, root,
      configureServices: services => services.AddTransient<IPbcRemoteContentReader>(_ => reader));
    using var client = await SignInAsync(factory, fixture.Staff);
    var url = $"/api/pbc/uploads/{uploadId:D}/download";
    using (var response = await client.GetAsync(url))
    {
      Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
      Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
      Assert.Contains("attachment", response.Content.Headers.ContentDisposition?.ToString() ?? "");
      Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
      Assert.Equal((uploadId, sha, (long)bytes.Length), (reader.Last!.UploadIntentId, reader.Last.Sha256Hex, reader.Last.ByteCount));
    }

    reader.Fail = true;
    using (var mismatch = await client.GetAsync(url))
    {
      Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
      Assert.DoesNotContain("remote primary", await mismatch.Content.ReadAsStringAsync());
    }

    // Authority lost during the remote read releases nothing.
    reader.Fail = false;
    reader.DuringRead = async () =>
    {
      await using var revoke = new AuditSphereDbContext(pg.Options);
      await revoke.Users.Where(u => u.Id == fixture.Staff.Id)
        .ExecuteUpdateAsync(x => x.SetProperty(u => u.SessionEpoch, u => u.SessionEpoch + 1));
    };
    using (var revoked = await client.GetAsync(url))
    {
      Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
      Assert.DoesNotContain("remote primary", await revoked.Content.ReadAsStringAsync());
    }
  }

  [Fact]
  public async Task StorageAdministrationRoutesKeepTheReviewedCommandContractAndStayAdministratorOnly()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("PBC-STORAGE-ADMIN");
    var fixture = await PbcSeed.SeedAsync(pg);
    using var ownedRoot = new OwnedApiRoot();
    var root = ownedRoot.Path;
    var bytes = "%PDF-1.7 storage administration routes"u8.ToArray();
    var (uploadId, _) = await ArrangeRegisteredUploadAsync(pg, fixture, root, bytes);
    var reader = new StubRemoteReader(bytes);
    void Services(IServiceCollection services)
    {
      services.AddTransient<IPbcRemoteContentReader>(_ => reader);
      services.AddTransient<IPbcRegistrationVerifier>(_ => new StubRegistrationVerifier());
    }
    const string api = "/api/ui/administration/pbc-storage";

    // Staff cannot reach any storage administration route.
    using (var staffFactory = CreateFactory(pg.ConnectionString, fixture.Staff, root, configureServices: Services))
    using (var staff = await SignInAsync(staffFactory, fixture.Staff))
    {
      var staffToken = await XsrfAsync(staff);
      foreach (var url in new[] { $"{api}/commands/state?uploadIntentId={uploadId:D}", $"{api}/cleanup/plan?uploadIntentId={uploadId:D}",
        $"{api}/backfill/plan?limit=10" })
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(url)).StatusCode);
      using var denied = await PostAsync(staff, staffToken, $"{api}/commands/preview", new
      {
        requestId = Guid.NewGuid(), input = new { action = "ACTIVATE_REMOTE_READ", uploadIntentId = uploadId, reason = "Not allowed" },
        reviewBasis = new string('a', 64)
      });
      Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    using var factory = CreateFactory(pg.ConnectionString, fixture.Admin, root, configureServices: Services);
    using var admin = await SignInAsync(factory, fixture.Admin);
    var token = await XsrfAsync(admin);
    var cleanup = await ReadJsonAsync(admin, $"{api}/cleanup/plan?uploadIntentId={uploadId:D}");
    Assert.Equal("pbc.cleanup-remote-read-inactive", cleanup[0].GetProperty("disposition").GetString());
    Assert.Equal(0, (await ReadJsonAsync(admin, $"{api}/backfill/plan?limit=10")).GetArrayLength());

    var state = await ReadJsonAsync(admin, $"{api}/commands/state?uploadIntentId={uploadId:D}");
    Assert.True(state.GetProperty("canActivateRemoteRead").GetBoolean());
    Assert.False(state.GetProperty("canReleaseLocalCopy").GetBoolean());
    var requestId = Guid.NewGuid();
    var input = new { action = "ACTIVATE_REMOTE_READ", uploadIntentId = uploadId, reason = "Synthetic route pilot" };
    var reviewBasis = state.GetProperty("reviewBasis").GetString();
    JsonElement preview;
    using (var previewed = await PostAsync(admin, token, $"{api}/commands/preview", new { requestId, input, reviewBasis }))
    {
      Assert.Equal(HttpStatusCode.OK, previewed.StatusCode);
      preview = JsonDocument.Parse(await previewed.Content.ReadAsStringAsync()).RootElement.GetProperty("value").Clone();
    }
    Assert.True(preview.GetProperty("canProceed").GetBoolean());
    var requestHash = preview.GetProperty("requestHash").GetString();
    using (var unconfirmed = await PostAsync(admin, token, $"{api}/commands/actions", new { requestId, input, reviewBasis, expectedRequestHash = requestHash }))
      Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
    string receiptId;
    using (var executed = await PostAsync(admin, token, $"{api}/commands/actions",
      new { requestId, input, reviewBasis, expectedRequestHash = requestHash, reviewed = true }))
    {
      Assert.Equal(HttpStatusCode.OK, executed.StatusCode);
      var receipt = JsonDocument.Parse(await executed.Content.ReadAsStringAsync()).RootElement.GetProperty("value");
      Assert.Equal("SELECTED_SITE", receipt.GetProperty("outcome").GetProperty("readSource").GetString());
      receiptId = receipt.GetProperty("id").GetString()!;
    }
    var lookup = await ReadJsonAsync(admin, $"{api}/commands/receipts/{requestId:D}?requestHash={requestHash}");
    Assert.True(lookup.GetProperty("found").GetBoolean());
    Assert.Equal(receiptId, lookup.GetProperty("receipt").GetProperty("id").GetString());
    await using var verify = new AuditSphereDbContext(pg.Options);
    Assert.Equal(PbcReadSources.SelectedSite,
      (await verify.PbcStorageDispositions.AsNoTracking().SingleAsync(x => x.PbcUploadIntentId == uploadId)).ReadSource);
  }

  private static async Task<string> XsrfAsync(HttpClient client)
  {
    using var session = await client.GetAsync("/api/ui/session");
    Assert.Equal(HttpStatusCode.OK, session.StatusCode);
    return Uri.UnescapeDataString(session.Headers.GetValues("Set-Cookie")
      .Single(x => x.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal)).Split(';')[0]["XSRF-TOKEN=".Length..]);
  }

  private static Task<HttpResponseMessage> PostAsync(HttpClient client, string token, string url, object body)
  {
    var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
    request.Headers.Add("X-XSRF-TOKEN", token);
    return client.SendAsync(request);
  }

  private static async Task<JsonElement> ReadJsonAsync(HttpClient client, string url)
  {
    using var response = await client.GetAsync(url);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
  }

  private sealed class StubRegistrationVerifier : IPbcRegistrationVerifier
  {
    public Task<CommandResult> VerifyUnregisteredAsync(PbcRemoteSource candidate, CancellationToken ct) =>
      Task.FromResult(CommandResult.Ok());
  }

  /// <summary>Uploads through the API, then registers the selected-site version through the real publication path.</summary>
  private static async Task<(Guid UploadId, string Sha)> ArrangeRegisteredUploadAsync(OwnedPostgresDatabase pg,
    PbcSeed.Fixture fixture, string root, byte[] bytes)
  {
    var staff = PbcSeed.Actor(fixture.Staff, "Staff");
    var clientActor = PbcSeed.Actor(fixture.Client, "ClientUser");
    var requestId = await PbcSeed.CreateSentAcknowledgedRequestAsync(pg, fixture, staff, clientActor);
    var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    using (var clientFactory = CreateFactory(pg.ConnectionString, fixture.Client, root))
    using (var uploadClient = await SignInAsync(clientFactory, fixture.Client))
    {
      var start = await StartUploadAsync(pg, fixture, clientActor, requestId, bytes);
      using var chunk = await uploadClient.SendAsync(ChunkRequest(start.UploadIntentId, 0, bytes, start.Capability));
      Assert.Equal(HttpStatusCode.OK, chunk.StatusCode);
    }
    const string driveId = "b!api-remote-drive";
    await using (var seed = new AuditSphereDbContext(pg.Options))
    {
      seed.RepositoryBindings.Add(new RepositoryBinding
      {
        Id = Guid.NewGuid(), FirmId = fixture.FirmId, ClientId = fixture.ClientId, EngagementId = fixture.EngagementId,
        TenantId = "tenant", SiteId = "site", DriveId = driveId, RootFolderId = "root", Classification = "working",
        DesiredAccess = "read-write", ObservedAccess = "read-write", CapabilityProfile = "selected-site",
        CreatedAt = DateTimeOffset.UtcNow
      });
      await seed.SaveChangesAsync();
    }
    // The real publication path registers the provider-verified selected-site version.
    var contextFactory = new OperationContextFactory(new PbcSeed.OptionsDbContextFactory(pg.Options));
    var transferHandler = new PbcDocumentTransferHandler(contextFactory,
      new FixedReceiptSink(new PbcProviderReceipt(PbcSelectedSiteIdentity.Format(driveId, "item-remote", "1.0"), sha, bytes.Length)));
    var operationStore = new PostgresOperationStore(contextFactory);
    Guid uploadId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      uploadId = (await db.PbcUploadIntents.AsNoTracking().SingleAsync(x => x.PbcRequestId == requestId)).Id;
      var completed = await PbcService.CompleteUploadAsync(db, staff, new CompletePbcUploadRequest(uploadId, sha),
        operationStore, transferHandler);
      Assert.True(completed.Succeeded, completed.ErrorCode);
    }
    var options = new WorkerOptions(fixture.FirmId, "Test", AllowSimulationAdapters: true);
    var workerHost = new AuditSphereOps.Worker.Worker(
      new OperationDispatcher(operationStore, new DurableOperationRegistry([transferHandler], options), options),
      [new PbcTransferDiscovery(contextFactory, operationStore, transferHandler, options)],
      NullLogger<AuditSphereOps.Worker.Worker>.Instance);
    Assert.True(await workerHost.ProcessNextAsync());
    return (uploadId, sha);
  }

  private sealed class FixedReceiptSink(PbcProviderReceipt receipt) : IPbcProviderSink
  {
    public Task<PbcProviderReceipt> UploadAsync(PbcTransferPlan plan, CancellationToken ct) => Task.FromResult(receipt);
    public Task<PbcProviderReceipt?> VerifyAsync(PbcTransferScope scope, string identity, CancellationToken ct) =>
      Task.FromResult<PbcProviderReceipt?>(identity == receipt.Identity ? receipt : null);
    public Task<PbcProviderReceipt?> ProbeAsync(PbcTransferScope scope, CancellationToken ct) =>
      Task.FromResult<PbcProviderReceipt?>(null);
  }

  private sealed class StubRemoteReader(byte[] content) : IPbcRemoteContentReader
  {
    public bool Fail { get; set; }
    public Func<Task>? DuringRead { get; set; }
    public PbcRemoteSource? Last { get; private set; }

    public async Task<CommandResult<PbcVerifiedContent>> ReadVerifiedAsync(PbcRemoteSource source, CancellationToken ct)
    {
      Last = source;
      if (DuringRead is { } during) { DuringRead = null; await during(); }
      return Fail
        ? CommandResult<PbcVerifiedContent>.Fail("pbc.source-integrity", "The SharePoint version does not match its registered hash and size; no content was released.")
        : CommandResult<PbcVerifiedContent>.Ok(new PbcVerifiedContent(new MemoryStream(content, writable: false), content.Length));
    }
  }

  [Fact]
  [Trait("Category", "HealthAndConfiguration")]
  [Trait("CaseId", "PROP-API-05")]
  public async Task LivenessStaysHealthyWhenDatabaseIsAbsentAndStartupDoesNotCreateIt()
  {
    var missingDatabase = "auditsphere_api_missing_" + Guid.NewGuid().ToString("N")[..12];
    var admin = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_CONNECTION") ??
      "Host=127.0.0.1;Port=5433;Database=auditsphere_tests;Username=postgres")
    {
      Database = "postgres",
      Pooling = false
    };
    var settings = new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = new NpgsqlConnectionStringBuilder(admin.ConnectionString)
      {
        Database = missingDatabase,
        Pooling = false
      }.ConnectionString,
      ["DevelopmentIdentity:Enabled"] = "false",
      ["Application:AllowSimulationAdapters"] = "false",
      ["ExternalEffects:Enabled"] = "false"
    };
    using var factory = new StandaloneApiApplicationFactory(settings);
    using var client = factory.CreateClient();
    using var live = await client.GetAsync("/health/live");
    using var ready = await client.GetAsync("/health/ready");
    Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    await using var connection = new NpgsqlConnection(admin.ConnectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", connection);
    command.Parameters.AddWithValue("name", missingDatabase);
    Assert.False((bool)(await command.ExecuteScalarAsync())!);

    await using var oldSchema = await OwnedPostgresDatabase.CreateAsync("PROP-API-05", "20260917073959_InitialCreate");
    using var pendingFactory = new StandaloneApiApplicationFactory(new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = oldSchema.ConnectionString,
      ["Application:AllowSimulationAdapters"] = "false",
      ["ExternalEffects:Enabled"] = "false",
      ["DevelopmentIdentity:Enabled"] = "false"
    });
    using var pendingClient = pendingFactory.CreateClient();
    using var pendingLive = await pendingClient.GetAsync("/health/live");
    using var pendingReady = await pendingClient.GetAsync("/health/ready");
    Assert.Equal(HttpStatusCode.OK, pendingLive.StatusCode);
    Assert.Equal(HttpStatusCode.ServiceUnavailable, pendingReady.StatusCode);
    await using var verifyPending = new AuditSphereDbContext(oldSchema.Options);
    Assert.Equal(["20260917073959_InitialCreate"], await verifyPending.Database.GetAppliedMigrationsAsync());
    Assert.NotEmpty(await verifyPending.Database.GetPendingMigrationsAsync());
  }

  [Fact]
  [Trait("Category", "HealthAndConfiguration")]
  [Trait("CaseId", "P1-SESSION-EPOCH-01")]
  public async Task ExistingSignInCannotAcquireNewSessionEpochAfterRevocation()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("P1-SESSION-EPOCH-01");
    var fixture = await PbcSeed.SeedAsync(pg);
    using var factory = CreateFactory(pg.ConnectionString, fixture.Client,
      Path.Combine(Path.GetTempPath(), "AuditSphereOps-api-tests", Guid.NewGuid().ToString("N")));
    using var client = await SignInAsync(factory, fixture.Client);

    using (var before = await client.GetAsync("/auth/landing"))
    {
      Assert.Equal(HttpStatusCode.Redirect, before.StatusCode);
      Assert.Equal("/ui/portal", before.Headers.Location?.OriginalString);
    }

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var user = await db.Users.SingleAsync(x => x.Id == fixture.Client.Id);
      user.SessionEpoch++;
      await db.SaveChangesAsync();
    }

    using (var stale = await client.GetAsync("/auth/landing"))
    {
      Assert.Equal(HttpStatusCode.Redirect, stale.StatusCode);
      Assert.Equal("/auth/access-not-assigned", stale.Headers.Location?.OriginalString);
    }

    using var freshClient = await SignInAsync(factory, fixture.Client);
    using var fresh = await freshClient.GetAsync("/auth/landing");
    Assert.Equal(HttpStatusCode.Redirect, fresh.StatusCode);
    Assert.Equal("/ui/portal", fresh.Headers.Location?.OriginalString);
  }

  [Fact]
  [Trait("Category", "HealthAndConfiguration")]
  [Trait("CaseId", "PROP-API-06")]
  public async Task UnsafeTestIdentityProfilesAndReturnUrlsFailClosed()
  {
    var identity = PbcSeed.User(Guid.NewGuid(), "Staff");
    var noDatabase = "Host=127.0.0.1;Port=5433;Database=auditsphere_tests;Username=postgres";

    var productionSettings = new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = noDatabase,
      ["DevelopmentIdentity:Enabled"] = "true",
      ["DevelopmentIdentity:Subject"] = identity.Subject,
      ["DevelopmentIdentity:TenantId"] = identity.TenantId,
      ["Application:AllowSimulationAdapters"] = "false",
      ["ExternalEffects:Enabled"] = "false"
    };
    using (var production = new StandaloneApiApplicationFactory(productionSettings, environmentName: "Production"))
    {
      var error = Assert.ThrowsAny<Exception>(() => production.CreateClient());
      Assert.Contains("Development identity is allowed only", error.ToString());
    }

    productionSettings["DevelopmentIdentity:Enabled"] = "false";
    using (var missingOidc = new StandaloneApiApplicationFactory(productionSettings, environmentName: "Production"))
    {
      var error = Assert.ThrowsAny<Exception>(() => missingOidc.CreateClient());
      Assert.Contains("Production identity requires configured OIDC", error.ToString());
    }

    var oidcSettings = new Dictionary<string, string?>(productionSettings)
    {
      ["DevelopmentIdentity:Enabled"] = "true",
      ["Identity:TenantId"] = "tenant-test",
      ["Identity:ClientId"] = Guid.NewGuid().ToString("D"),
      ["Identity:ClientSecret"] = "synthetic-test-secret",
      ["Application:AllowSimulationAdapters"] = "true"
    };
    using (var mixed = new StandaloneApiApplicationFactory(oidcSettings))
    {
      var error = Assert.ThrowsAny<Exception>(() => mixed.CreateClient());
      Assert.Contains("Development identity cannot be enabled with OIDC", error.ToString());
    }

    foreach (var partialIdentity in new[]
    {
      new Dictionary<string, string?> { ["Identity:TenantId"] = "synthetic-tenant" },
      new Dictionary<string, string?> { ["Identity:ClientId"] = Guid.NewGuid().ToString("D") },
      new Dictionary<string, string?> { ["Identity:ClientSecret"] = "synthetic-test-secret" }
    })
    {
      partialIdentity["ConnectionStrings:AuditSphere"] = noDatabase;
      using var incomplete = new StandaloneApiApplicationFactory(partialIdentity);
      var error = Assert.ThrowsAny<Exception>(() => incomplete.CreateClient());
      Assert.Contains("Identity configuration requires TenantId, ClientId and ClientSecret together", error.ToString());
    }

    await using var pg = await OwnedPostgresDatabase.CreateAsync("PROP-API-06");
    var seeded = await PbcSeed.SeedAsync(pg);
    var missingIdentity = PbcSeed.User(seeded.FirmId, "Staff");
    using var unavailableFactory = CreateFactory(pg.ConnectionString, missingIdentity,
      Path.Combine(Path.GetTempPath(), "AuditSphereOps-api-tests", Guid.NewGuid().ToString("N")));
    using var unavailableClient = unavailableFactory.CreateClient(new() { AllowAutoRedirect = false });
    using var unavailable = await unavailableClient.GetAsync("/auth/sign-in?returnUrl=%2Fapp");
    Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);

    using var safeFactory = CreateFactory(pg.ConnectionString, seeded.Staff,
      Path.Combine(Path.GetTempPath(), "AuditSphereOps-api-tests", Guid.NewGuid().ToString("N")));
    using var safeClient = safeFactory.CreateClient(new() { AllowAutoRedirect = false });
    using var unsafeReturn = await safeClient.GetAsync("/auth/sign-in?returnUrl=%2F%2Fattacker.invalid");
    Assert.Equal(HttpStatusCode.Redirect, unsafeReturn.StatusCode);
    Assert.Equal("/ui/app", unsafeReturn.Headers.Location?.OriginalString);
  }

  private static StandaloneApiApplicationFactory CreateFactory(string connectionString,
    AuditSphereOps.Domain.Security.AppUser identity, string root, string? environment = null,
    bool developmentIdentity = true, bool oidc = false, Action<IServiceCollection>? configureServices = null)
  {
    var settings = new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = connectionString,
      ["DevelopmentIdentity:Enabled"] = developmentIdentity.ToString(),
      ["DevelopmentIdentity:Subject"] = identity.Subject,
      ["DevelopmentIdentity:TenantId"] = identity.TenantId,
      ["Application:AllowSimulationAdapters"] = "true",
      ["ExternalEffects:Enabled"] = "false",
      ["Storage:PbcStagingRoot"] = root,
      ["Storage:PbcProviderSimulationRoot"] = Path.Combine(root, "provider")
    };
    if (oidc)
    {
      settings["Identity:TenantId"] = "tenant-test";
      settings["Identity:ClientId"] = Guid.NewGuid().ToString("D");
      settings["Identity:ClientSecret"] = "synthetic-test-secret";
    }
    if (environment is not null) settings["ASPNETCORE_ENVIRONMENT"] = environment;
    return new(settings, configureServices, environment ?? "Test");
  }

  private static async Task<HttpClient> SignInAsync(StandaloneApiApplicationFactory factory,
    AuditSphereOps.Domain.Security.AppUser user, bool includeXsrf = true)
  {
    var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    var response = await client.GetAsync($"/auth/sign-in?returnUrl=%2Fportal&subject={Uri.EscapeDataString(user.Subject)}");
    Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    Assert.NotNull(response.Headers.Location);
    response.Dispose();
    if (includeXsrf)
      client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", await XsrfAsync(client));
    return client;
  }

  private static async Task<(Guid UploadIntentId, string Capability)> StartUploadAsync(ITestPostgresDatabase pg,
    PbcSeed.Fixture fixture, AuditSphereOps.Application.Abstractions.ActorContext actor,
    Guid requestId, byte[] bytes)
  {
    var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    await using var db = new AuditSphereDbContext(pg.Options);
    var started = await PbcService.StartUploadAsync(db, actor,
      new StartPbcUploadRequest(requestId, "synthetic.txt", "text/plain", bytes.Length, hash));
    Assert.True(started.Succeeded, started.ErrorCode);
    return (started.Value!.UploadIntentId, started.Value.Capability!);
  }

  private static HttpRequestMessage ChunkRequest(Guid uploadId, int index, byte[] bytes, string capability,
    long offset = 0, string? hash = null, string? origin = "http://localhost")
  {
    var request = new HttpRequestMessage(HttpMethod.Post, $"/api/pbc/uploads/{uploadId:D}/chunks/{index}");
    request.Headers.TryAddWithoutValidation("X-Upload-Offset", offset.ToString(System.Globalization.CultureInfo.InvariantCulture));
    request.Headers.TryAddWithoutValidation("X-Content-SHA256", hash ??
      Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    request.Headers.TryAddWithoutValidation("X-Pbc-Upload-Capability", capability);
    if (origin is not null) request.Headers.TryAddWithoutValidation("Origin", origin);
    request.Content = new ByteArrayContent(bytes);
    return request;
  }

  private sealed class UnknownLengthContent(byte[] bytes) : HttpContent
  {
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
      stream.WriteAsync(bytes.AsMemory()).AsTask();
    protected override bool TryComputeLength(out long length) { length = 0; return false; }
  }

  private sealed class CancellationContent(byte[] bytes) : HttpContent
  {
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
      SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context,
      CancellationToken cancellationToken)
    {
      await stream.WriteAsync(bytes.AsMemory(), cancellationToken);
      await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    protected override bool TryComputeLength(out long length) { length = 0; return false; }
  }

  private sealed class OwnedApiRoot : IDisposable
  {
    public string Path { get; } = System.IO.Path.Combine(
      System.IO.Path.GetTempPath(), "AuditSphereOps-api-tests", Guid.NewGuid().ToString("N"));

    public void Dispose() => PbcSeed.DeleteDirectory(Path);
  }
}
