using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;

namespace AuditSphereOps.Application.Documents;

public sealed record CreatePbcRequestRequest(
  Guid EngagementId,
  string Objective,
  string EntityScope,
  string PeriodStart,
  string PeriodEnd,
  string Area,
  string RequestedFormat,
  string ControlTotals,
  Guid ClientOwnerUserId,
  Guid FirmOwnerUserId,
  Guid ReviewerUserId,
  string DueDate,
  string Confidentiality,
  string AcceptanceCriteria);

public sealed record PbcStateChangeRequest(
  Guid PbcRequestId,
  string State,
  long ExpectedRevision,
  string? ClarificationReason = null,
  Guid? ReviewedUploadIntentId = null,
  long? ReviewedUploadRevision = null,
  string? ReviewedContentSha256Hex = null);

public sealed record StartPbcUploadRequest(
  Guid PbcRequestId,
  string FileName,
  string ContentType,
  long DeclaredByteCount,
  string DeclaredSha256Hex);

public sealed record ResumePbcUploadRequest(
  Guid PbcRequestId,
  Guid UploadIntentId,
  string FileName,
  long DeclaredByteCount,
  string DeclaredSha256Hex);

public sealed record RecordPbcUploadChunkRequest(
  Guid UploadIntentId,
  int ChunkIndex,
  long Offset,
  int ByteCount,
  string Sha256Hex,
  string Capability,
  string? StagedPath = null);

public sealed record CompletePbcUploadRequest(Guid UploadIntentId, string FinalSha256Hex);

public sealed record PbcUploadReceipt(Guid UploadIntentId, Guid PbcRequestId, string State,
  long ReceivedByteCount, long Revision, string? Capability = null);

public sealed record PbcUploadResumeReceipt(Guid UploadIntentId, Guid PbcRequestId, string State,
  long ReceivedByteCount, int NextChunkIndex, long Revision, string Capability);

public sealed record PbcMessageRequest(Guid PbcRequestId, string Body, string PublicBaseUrl);
/// <summary>A prepared download: the exact registered remote version once remote reads are activated, otherwise
/// the verified pre-cutover staged chunks. Exactly one of <see cref="ChunkPaths"/> or <see cref="Remote"/> is used.</summary>
public sealed record PbcDownload(string FileName, string ContentType, long ByteCount,
  IReadOnlyList<string> ChunkPaths, PbcRemoteSource? Remote = null)
{
  // Opaque prepared-source identity, never part of the public download response.
  internal string? VerifiedSourceIdentity { get; init; }
}

/// <summary>
/// Local PBC and upload boundary. It records bounded transfer intent/chunk receipts
/// and never marks evidence received until a trusted completion boundary verifies it.
/// </summary>
public static partial class PbcService
{
  private sealed record VerifiedPbcSubmission(PbcUploadIntent Upload, DurableOperation Operation,
    DateTimeOffset ProviderRegisteredAt);

  public const long MaxUploadBytes = 250L * 1024 * 1024;
  public const int MaxChunkBytes = 8 * 1024 * 1024;
  private static readonly string[] StaffRoles =
    ["Administrator", "Partner", "Manager", "Reviewer", "Senior", "Staff", "Auditor", "Accountant", "AccountingPreparer", "AccountingReviewer"];
  internal static readonly string[] ReviewerRoles = ["Reviewer", "Manager", "Partner", "AccountingReviewer"];

  public static async Task<CommandResult<Guid>> CreateRequestAsync(
    IAuditSphereDbContext db, ActorContext actor, CreatePbcRequestRequest input,
    CancellationToken ct = default)
  {
    var validation = ValidateRequest(input);
    if (validation is not null)
      return CommandResult<Guid>.Fail("pbc.invalid", validation);

    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == input.EngagementId && x.FirmId == actor.FirmId, ct);
    if (engagement is null)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (!engagement.Status.Equals("Active", StringComparison.OrdinalIgnoreCase))
      return CommandResult<Guid>.Fail("pbc.engagement-inactive", "File requests are available only for active engagements.");

    var auth = await AuthorizeStaffAsync(db, actor, engagement.PracticeClientId, engagement.Id, ct);
    if (!auth.Succeeded)
      return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);

    var users = await db.Users.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      (x.Id == input.ClientOwnerUserId || x.Id == input.FirmOwnerUserId || x.Id == input.ReviewerUserId))
      .ToListAsync(ct);
    var clientOwner = users.SingleOrDefault(x => x.Id == input.ClientOwnerUserId);
    var firmOwner = users.SingleOrDefault(x => x.Id == input.FirmOwnerUserId);
    var reviewer = users.SingleOrDefault(x => x.Id == input.ReviewerUserId);
    if (users.Count != new[] { input.ClientOwnerUserId, input.FirmOwnerUserId, input.ReviewerUserId }.Distinct().Count() ||
        clientOwner?.UserKind != "Client" || firmOwner?.UserKind != "Staff" || reviewer?.UserKind != "Staff")
      return CommandResult<Guid>.Fail("pbc.users.invalid", "PBC owners and reviewer must be active firm users with one client upload owner.");
    if (users.Any(x => x.Disabled))
      return CommandResult<Guid>.Fail("pbc.users.disabled", "PBC cannot assign a disabled user.");
    if (input.ReviewerUserId == actor.UserId || input.ReviewerUserId == input.FirmOwnerUserId)
      return CommandResult<Guid>.Fail("pbc.reviewer-separation", "The request owner and request creator cannot also be its reviewer.");
    var now = DateTimeOffset.UtcNow;
    if (!await ClientPortalService.ScopedClientUsers(db, actor.FirmId, engagement.PracticeClientId, engagement.Id, now)
        .AnyAsync(u => u.Id == input.ClientOwnerUserId, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Choose a client user with current access to this engagement.");
    var hasScopedReviewerGrant = await db.RoleGrants.AsNoTracking().AnyAsync(g =>
      g.FirmId == actor.FirmId && g.UserId == input.ReviewerUserId && g.RevokedAt == null &&
      (g.ExpiresAt == null || g.ExpiresAt > now) && ReviewerRoles.Contains(g.Role) &&
      ((g.ClientId == null && g.EngagementId == null) ||
       (g.ClientId == engagement.PracticeClientId && g.EngagementId == engagement.Id) ||
       (g.ClientId == engagement.PracticeClientId && g.EngagementId == null)), ct);
    if (!hasScopedReviewerGrant)
      return CommandResult<Guid>.Fail("pbc.reviewer-required", "The assigned reviewer needs a current reviewer, manager, partner or accounting-reviewer grant covering this engagement.");

    var request = new PbcRequest
    {
      Id = Guid.CreateVersion7(),
      FirmId = actor.FirmId,
      ClientId = engagement.PracticeClientId,
      EngagementId = engagement.Id,
      Objective = input.Objective.Trim(),
      EntityScope = input.EntityScope.Trim(),
      PeriodStart = input.PeriodStart,
      PeriodEnd = input.PeriodEnd,
      Area = input.Area.Trim(),
      RequestedFormat = input.RequestedFormat.Trim(),
      ControlTotals = input.ControlTotals.Trim(),
      ClientOwnerUserId = input.ClientOwnerUserId,
      FirmOwnerUserId = input.FirmOwnerUserId,
      ReviewerUserId = input.ReviewerUserId,
      DueDate = input.DueDate,
      Confidentiality = input.Confidentiality.Trim(),
      AcceptanceCriteria = input.AcceptanceCriteria.Trim(),
      CreatedByUserId = actor.UserId,
      CreatedAt = now,
      UpdatedAt = now
    };
    db.PbcRequests.Add(request);
    db.PbcCommunications.Add(new PbcCommunication
    {
      Id = Guid.CreateVersion7(), FirmId = request.FirmId, ClientId = request.ClientId,
      EngagementId = request.EngagementId, PbcRequestId = request.Id, AuthorUserId = actor.UserId,
      Kind = PbcCommunicationKinds.Request, Body = request.Objective, CreatedAt = now
    });
    try
    {
      await db.SaveChangesAsync(ct);
    }
    catch (DbUpdateException)
    {
      return CommandResult<Guid>.Fail("pbc.conflict", "The PBC request could not be created in the current scope.");
    }
    return CommandResult<Guid>.Ok(request.Id);
  }

  public static Task<CommandResult> SendRequestAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid requestId, long expectedRevision,
    string publicBaseUrl, CancellationToken ct = default, bool createWorkflowTask = false) =>
    QueueRequestAsync(db, actor, requestId, expectedRevision, publicBaseUrl, createWorkflowTask, reviewedRecipient: null, ct);

  internal static Task<CommandResult> QueueReviewedPackRequestAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid requestId, string publicBaseUrl, string reviewedRecipient, CancellationToken ct) =>
    QueueRequestAsync(db, actor, requestId, 1, publicBaseUrl, createWorkflowTask: false, reviewedRecipient, ct);

  private static async Task<CommandResult> QueueRequestAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid requestId, long expectedRevision, string publicBaseUrl, bool createWorkflowTask, string? reviewedRecipient,
    CancellationToken ct)
  {
    if (requestId == Guid.Empty || expectedRevision < 1 || !TryPortalUrl(publicBaseUrl, requestId, out var portalUrl))
      return CommandResult.Fail("pbc.invalid", "A request, current revision and valid public application URL are required.");
    if (reviewedRecipient is not null && db.Database.CurrentTransaction is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "PBC pack delivery requires the reviewed plan transaction.");

    var current = await db.PbcRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == requestId && x.FirmId == actor.FirmId, ct);
    if (current is null)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeStaffAsync(db, actor, current.ClientId, current.EngagementId, ct);
    if (!auth.Succeeded) return auth;

    await using var tx = reviewedRecipient is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (createWorkflowTask)
    {
      var firm = await db.FirmSafetyStates.FromSqlInterpolated(
        $"SELECT * FROM firm_safety_states WHERE id = {actor.FirmId} FOR UPDATE").SingleOrDefaultAsync(ct);
      if (firm is null)
        return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
      var clientGuard = await db.ClientSafetyStates.FromSqlInterpolated($"""
        SELECT * FROM client_safety_states WHERE id = {current.ClientId} AND firm_id = {actor.FirmId} FOR UPDATE
        """).SingleOrDefaultAsync(ct);
      if (clientGuard is null)
        return CommandResult.Fail(ErrorCodes.GateBlocked, "Client safety state is unavailable.");
      var lockedEngagement = await db.Engagements.FromSqlInterpolated($"""
        SELECT * FROM engagements WHERE firm_id = {actor.FirmId} AND practice_client_id = {current.ClientId}
          AND id = {current.EngagementId} FOR UPDATE
        """).SingleOrDefaultAsync(ct);
      if (lockedEngagement is null)
        return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
      auth = await AuthorizeStaffAsync(db, actor, current.ClientId, current.EngagementId, ct);
      if (!auth.Succeeded) return auth;
    }
    var request = await db.PbcRequests.FromSqlInterpolated($"""
      SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND id = {requestId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (request is null)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (request.ClientId != current.ClientId || request.EngagementId != current.EngagementId)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (request.Revision != expectedRevision)
      return CommandResult.Fail(ErrorCodes.StaleRevision, "The PBC request changed; reload before sending it.");
    if (request.State != PbcStates.Draft)
      return CommandResult.Fail("pbc.transition", "Only a draft request can be sent.");
    var client = await ClientPortalService.ScopedClientUsers(db, request.FirmId, request.ClientId, request.EngagementId, DateTimeOffset.UtcNow)
      .SingleOrDefaultAsync(u => u.Id == request.ClientOwnerUserId, ct);
    if (client is null)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "The assigned client user needs current access to this engagement.");
    if (string.IsNullOrWhiteSpace(client.Email))
      return CommandResult.Fail("pbc.client-email", "The assigned client user does not have a valid email destination.");
    if (reviewedRecipient is not null && !string.Equals(reviewedRecipient, client.Email, StringComparison.Ordinal))
      return CommandResult.Fail(ErrorCodes.GenerationStale, "The assigned client email changed. Review the request pack again.");

    if (createWorkflowTask)
    {
      if (!DateOnly.TryParseExact(request.DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
          DateTimeStyles.None, out var dueDate))
        return CommandResult.Fail("pbc.due-date", "The PBC due date must be a valid ISO date before it can be scheduled.");

      var sourceKey = $"PBC-FOLLOW-UP:{request.Id:N}";
      var digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
      {
        version = 1,
        request.FirmId,
        request.ClientId,
        request.EngagementId,
        request.Id,
        request.Area,
        request.DueDate
      });
      var digest = Convert.ToHexString(SHA256.HashData(digestBytes)).ToLowerInvariant();
      var existing = await db.WorkflowTaskBindings.AsNoTracking().SingleOrDefaultAsync(x =>
        x.FirmId == actor.FirmId && x.PbcRequestId == request.Id, ct);
      if (existing is not null && !string.Equals(existing.CreationRequestDigest, digest, StringComparison.Ordinal))
        return CommandResult.Fail(ErrorCodes.IdempotencyConflict,
          "This PBC request already has a follow-up task with different content.");
      if (existing is null)
      {
        var ordinal = (await db.WorkflowTaskBindings.AsNoTracking().Where(x =>
          x.FirmId == actor.FirmId && x.EngagementId == request.EngagementId &&
          x.Phase == WorkflowTaskPhases.AuditFieldwork).MaxAsync(x => (int?)x.Ordinal, ct) ?? 0) + 1;
        if (ordinal > 100000)
          return CommandResult.Fail(ErrorCodes.ProtectedState, "The fieldwork task ordering limit has been reached.");

        var binding = new WorkflowTaskBinding
        {
          PbcRequestId = request.Id,
          Phase = WorkflowTaskPhases.AuditFieldwork,
          Ordinal = ordinal,
          SourceKey = sourceKey,
          CreationRequestDigest = digest,
          Generation = 1,
          DueDatePolicy = "FIXED",
          AssigneeUserIdSnapshot = request.FirmOwnerUserId,
          AssignmentSource = "AUTOMATION"
        };
        var task = await PracticeTimeService.CreateWorkflowTaskAsync(db, actor,
          new CreateTaskRequest($"PBC follow-up: {request.Area}", request.ClientId, request.EngagementId,
            request.FirmOwnerUserId, DueDate: dueDate), binding, ct, StaffRoles, allowUnassignedAssignee: true);
        if (!task.Succeeded)
          return CommandResult.Fail(task.ErrorCode!, task.Message!);
      }
    }

    var now = DateTimeOffset.UtcNow;
    request.State = PbcStates.Sent;
    request.Revision++;
    request.UpdatedAt = now;
    db.PbcCommunications.Add(Email(request, actor.UserId, client.Email, request.Objective, portalUrl!, now));
    await db.SaveChangesAsync(ct);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult> RequestMoreFilesAsync(
    IAuditSphereDbContext db, ActorContext actor, PbcMessageRequest input,
    CancellationToken ct = default)
  {
    var body = input.Body.Trim();
    if (input.PbcRequestId == Guid.Empty || body.Length is 0 or > 3000 ||
        !TryPortalUrl(input.PublicBaseUrl, input.PbcRequestId, out var portalUrl))
      return CommandResult.Fail("pbc.message.invalid", "A message of up to 3,000 characters is required.");
    var current = await db.PbcRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == input.PbcRequestId && x.FirmId == actor.FirmId, ct);
    if (current is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeStaffAsync(db, actor, current.ClientId, current.EngagementId, ct);
    if (!auth.Succeeded) return auth;

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var request = await db.PbcRequests.FromSqlInterpolated($"""
      SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND id = {input.PbcRequestId} FOR UPDATE
      """).SingleAsync(ct);
    if (request.State is PbcStates.Draft or PbcStates.Accepted or PbcStates.Closed)
      return CommandResult.Fail("pbc.message-state", "This request is not open for additional files.");
    var client = await ClientPortalService.ScopedClientUsers(db, request.FirmId, request.ClientId, request.EngagementId, DateTimeOffset.UtcNow)
      .SingleOrDefaultAsync(u => u.Id == request.ClientOwnerUserId, ct);
    if (client is null)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "The assigned client user needs current access to this engagement.");
    if (string.IsNullOrWhiteSpace(client.Email))
      return CommandResult.Fail("pbc.client-email", "The assigned client user does not have a valid email destination.");

    var now = DateTimeOffset.UtcNow;
    db.PbcCommunications.Add(Message(request, actor.UserId, PbcCommunicationKinds.StaffMessage, body, now));
    db.PbcCommunications.Add(Email(request, actor.UserId, client.Email, body, portalUrl!, now));
    if (request.State is PbcStates.Received or PbcStates.UnderReview)
    {
      request.State = PbcStates.ClarificationRequired;
      request.ClarificationReason = body;
      request.Revision++;
      request.UpdatedAt = now;
    }
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult<PbcDownload>> PrepareDownloadAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid uploadIntentId, CancellationToken ct = default)
  {
    var intent = await db.PbcUploadIntents.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == uploadIntentId && x.FirmId == actor.FirmId, ct);
    if (intent is null) return CommandResult<PbcDownload>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeStaffAsync(db, actor, intent.ClientId, intent.EngagementId, ct);
    if (!auth.Succeeded) return CommandResult<PbcDownload>.Fail(auth.ErrorCode!, auth.Message!);
    if (intent.State is not (PbcUploadStates.Staged or PbcUploadStates.Received))
      return CommandResult<PbcDownload>.Fail("pbc.download-state", "The upload has not passed trusted completion.");
    var remote = await ResolveReadSourceAsync(db, intent, ct);
    if (remote.Error is not null)
      return CommandResult<PbcDownload>.Fail(remote.Error, "The registered SharePoint source no longer matches this upload.");
    var sourceIdentity = await DownloadSourceIdentityAsync(db, intent, remote.Source, ct);
    if (remote.Source is not null)
      return CommandResult<PbcDownload>.Ok(new(intent.FileName, intent.ContentType, intent.DeclaredByteCount, [], remote.Source)
        { VerifiedSourceIdentity = sourceIdentity });
    var verified = await VerifyStagedChunksAsync(db, actor.FirmId, intent, ct);
    if (verified.Error is not null)
      return CommandResult<PbcDownload>.Fail(verified.Error, verified.Message);
    var paths = await db.PbcUploadChunks.AsNoTracking().Where(x =>
      x.FirmId == actor.FirmId && x.PbcUploadIntentId == intent.Id)
      .OrderBy(x => x.ChunkIndex).Select(x => x.StagedPath!).ToListAsync(ct);
    return CommandResult<PbcDownload>.Ok(new(intent.FileName, intent.ContentType, intent.DeclaredByteCount, paths)
      { VerifiedSourceIdentity = sourceIdentity });
  }

  /// <summary>Final response-release check; validates current authority and the exact already-verified source without rehashing content.</summary>
  public static async Task<CommandResult> RevalidateDownloadAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid uploadId, PbcDownload prepared, CancellationToken ct = default)
  {
    var intent = await db.PbcUploadIntents.AsNoTracking().SingleOrDefaultAsync(x => x.Id == uploadId && x.FirmId == actor.FirmId, ct);
    if (intent is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeStaffAsync(db, actor, intent.ClientId, intent.EngagementId, ct);
    if (!auth.Succeeded) return auth;
    if (intent.State is not (PbcUploadStates.Staged or PbcUploadStates.Received))
      return CommandResult.Fail("pbc.download-state", "The upload has not passed trusted completion.");
    var source = await ResolveReadSourceAsync(db, intent, ct);
    if (source.Error is not null || prepared.VerifiedSourceIdentity is null ||
        prepared.VerifiedSourceIdentity != await DownloadSourceIdentityAsync(db, intent, source.Source, ct))
      return CommandResult.Fail("pbc.download-source-changed", "The verified source changed while it was being prepared; retry.");
    return CommandResult.Ok();
  }

  private static async Task<string> DownloadSourceIdentityAsync(IAuditSphereDbContext db, PbcUploadIntent intent,
    PbcRemoteSource? remote, CancellationToken ct)
  {
    var chunks = remote is not null ? [] : await db.PbcUploadChunks.AsNoTracking().Where(x =>
      x.FirmId == intent.FirmId && x.PbcUploadIntentId == intent.Id).OrderBy(x => x.ChunkIndex)
      .Select(x => new { x.Id, x.ChunkIndex, x.Offset, x.ByteCount, x.Sha256Hex, x.StagedPath }).ToArrayAsync(ct);
    return Hashing.Sha256Hex(JsonSerializer.Serialize(new
    {
      intent.Id, intent.FirmId, intent.ClientId, intent.EngagementId, intent.PbcRequestId,
      intent.FileName, intent.ContentType, intent.DeclaredByteCount, intent.DeclaredSha256Hex, intent.FinalSha256Hex,
      Remote = remote, Chunks = chunks
    }));
  }

  /// <summary>Verifies the accepted source bytes for an already-authorized scoped source consumer: the immutable
  /// registered snapshot once remote reads are activated (no provider I/O here), otherwise the staged chunks.
  /// It exposes no path or content and must not be used as a public authorization boundary.</summary>
  internal static async Task<CommandResult> VerifyAcceptedSourceContentForAuthorizedScopeAsync(
    IAuditSphereDbContext db, Guid firmId, Guid clientId, Guid engagementId, Guid uploadIntentId,
    string expectedFileName, string expectedSha256, long expectedByteCount, CancellationToken ct)
  {
    var intent = await db.PbcUploadIntents.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == uploadIntentId && x.FirmId == firmId && x.ClientId == clientId && x.EngagementId == engagementId, ct);
    if (intent is null || intent.State != PbcUploadStates.Received ||
        intent.FileName != expectedFileName || intent.DeclaredByteCount != expectedByteCount ||
        intent.ReceivedByteCount != expectedByteCount ||
        !string.Equals(intent.FinalSha256Hex, expectedSha256, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(intent.DeclaredSha256Hex, expectedSha256, StringComparison.OrdinalIgnoreCase))
      return CommandResult.Fail(ErrorCodes.GenerationStale, "The accepted schedule content identity changed.");
    var remote = await ResolveReadSourceAsync(db, intent, ct);
    if (remote.Error is not null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "The registered SharePoint source no longer matches this upload.");
    if (remote.Source is not null) return CommandResult.Ok();
    var verified = await VerifyStagedChunksAsync(db, firmId, intent, ct);
    return verified.Error is null ? CommandResult.Ok() : CommandResult.Fail(verified.Error, verified.Message);
  }

  private static PbcCommunication Message(PbcRequest request, Guid authorUserId, string kind,
    string body, DateTimeOffset now) => new()
    {
      Id = Guid.CreateVersion7(), FirmId = request.FirmId, ClientId = request.ClientId,
      EngagementId = request.EngagementId, PbcRequestId = request.Id, AuthorUserId = authorUserId,
      Kind = kind, Body = body, CreatedAt = now
    };

  private static PbcCommunication Email(PbcRequest request, Guid authorUserId, string recipient,
    string description, string portalUrl, DateTimeOffset now) => new()
    {
      Id = Guid.CreateVersion7(), FirmId = request.FirmId, ClientId = request.ClientId,
      EngagementId = request.EngagementId, PbcRequestId = request.Id, AuthorUserId = authorUserId,
      Kind = PbcCommunicationKinds.Email, RecipientEmail = recipient.Trim(),
      Subject = $"Files requested: {request.Area}", PortalUrl = portalUrl,
      Body = $"{description}\n\nUpload the requested files securely: {portalUrl}",
      DeliveryState = PbcDeliveryStates.Queued, CreatedAt = now
    };

  private static bool TryPortalUrl(string publicBaseUrl, Guid requestId, out string? portalUrl)
  {
    portalUrl = null;
    if (!Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var baseUri) ||
        baseUri.Scheme is not ("http" or "https")) return false;
    portalUrl = new Uri(baseUri, $"portal/requests/{requestId:D}").AbsoluteUri;
    return portalUrl.Length <= 900;
  }

  public static async Task<CommandResult> ChangeStateAsync(
    IAuditSphereDbContext db, ActorContext actor, PbcStateChangeRequest input,
    CancellationToken ct = default)
  {
    if (input.PbcRequestId == Guid.Empty || input.ExpectedRevision < 1)
      return CommandResult.Fail("pbc.invalid", "A request and current revision are required.");

    var current = await db.PbcRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == input.PbcRequestId && x.FirmId == actor.FirmId, ct);
    if (current is null)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var clientAction = input.State is PbcStates.Acknowledged or PbcStates.Resubmitted;
    var reviewerAction = input.State is PbcStates.UnderReview or PbcStates.ClarificationRequired or
      PbcStates.Accepted or PbcStates.Closed;
    var auth = clientAction
      ? await AuthorizeClientAsync(db, actor, current, ct)
      : reviewerAction
        ? await AuthorizeAssignedReviewerAsync(db, actor, current, ct)
        : await AuthorizeStaffAsync(db, actor, current.ClientId, current.EngagementId, ct);
    if (!auth.Succeeded)
      return auth;
    if (input.State == PbcStates.Accepted &&
        (input.ReviewedUploadIntentId is null || input.ReviewedUploadIntentId == Guid.Empty ||
         input.ReviewedUploadRevision is null or <= 0 || !IsSha256(input.ReviewedContentSha256Hex)))
      return CommandResult.Fail("pbc.acceptance-review-required", "Review and submit the exact source upload ID, revision and content hash before accepting it.");
    if (input.State == PbcStates.ClarificationRequired && string.IsNullOrWhiteSpace(input.ClarificationReason))
      return CommandResult.Fail("pbc.clarification-required", "A specific clarification reason is required.");

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (clientAction)
    {
      // Keep client request acknowledgements/resubmissions inside the same release window as replies and uploads.
      _ = await db.FirmSafetyStates.FromSqlInterpolated($"SELECT * FROM firm_safety_states WHERE id = {actor.FirmId} FOR UPDATE").AsNoTracking().SingleAsync(ct);
      _ = await db.ClientSafetyStates.FromSqlInterpolated($"SELECT * FROM client_safety_states WHERE id = {current.ClientId} AND firm_id = {actor.FirmId} FOR UPDATE").AsNoTracking().SingleAsync(ct);
      _ = await db.Engagements.FromSqlInterpolated($"SELECT * FROM engagements WHERE id = {current.EngagementId} AND firm_id = {actor.FirmId} FOR UPDATE").AsNoTracking().SingleAsync(ct);
    }
    var request = await db.PbcRequests.FromSqlInterpolated($"""
      SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND id = {input.PbcRequestId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (request is null)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    await db.PbcRequests.Attach(request).ReloadAsync(ct);
    if (request.ClientId != current.ClientId || request.EngagementId != current.EngagementId)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    auth = clientAction
      ? await AuthorizeClientAsync(db, actor, request, ct)
      : reviewerAction
        ? await AuthorizeAssignedReviewerAsync(db, actor, request, ct)
        : await AuthorizeStaffAsync(db, actor, request.ClientId, request.EngagementId, ct);
    if (!auth.Succeeded)
      return auth;
    if (clientAction)
    {
      var writeWindow = await ClientPortalService.RequireUploadWindowAsync(db, actor, request.EngagementId, ct);
      if (!writeWindow.Succeeded) return writeWindow;
    }
    if (request.Revision != input.ExpectedRevision)
      return CommandResult.Fail(ErrorCodes.StaleRevision, "The PBC request changed; reload before changing its state.");
    if (!AllowedTransition(request.State, input.State))
      return CommandResult.Fail("pbc.transition", $"Cannot change a {request.State} request to {input.State}.");

    VerifiedPbcSubmission? verifiedSubmission = null;
    if (input.State is PbcStates.UnderReview or PbcStates.Accepted)
    {
      verifiedSubmission = await LoadLatestVerifiedSubmissionAsync(db, request, ct);
      if (verifiedSubmission is null)
        return CommandResult.Fail(input.State == PbcStates.Accepted ? "pbc.acceptance-evidence" : "pbc.review-evidence",
          "The latest submission must finish provider verification before reviewer action.");
    }
    if (input.State == PbcStates.Accepted &&
        (input.ReviewedUploadIntentId != verifiedSubmission!.Upload.Id ||
         input.ReviewedUploadRevision != verifiedSubmission.Upload.Revision ||
         !string.Equals(input.ReviewedContentSha256Hex, verifiedSubmission.Upload.FinalSha256Hex,
           StringComparison.OrdinalIgnoreCase)))
      return CommandResult.Fail("pbc.acceptance-source-changed", "The submitted source version changed after review; reload and review the current provider-verified upload.");

    PbcAcceptanceReceipt? acceptanceReceipt = null;
    if (input.State == PbcStates.Accepted)
    {
      var latestUpload = verifiedSubmission!.Upload;
      if (latestUpload.UploaderUserId == actor.UserId)
        return CommandResult.Fail("pbc.acceptance-separation", "The assigned reviewer cannot accept a version they uploaded.");
      var operation = verifiedSubmission.Operation;
      var transferId = operation.Id;
      var finalHash = latestUpload.FinalSha256Hex!;
      var providerDigest = latestUpload.ProviderReceiptDigest!;
      var registeredAt = verifiedSubmission.ProviderRegisteredAt;
      // Hash the same instant PostgreSQL will retain; 100 ns clock precision must not make
      // a newly accepted source digest impossible to reconstruct from its immutable receipt.
      var acceptedTicks = DateTimeOffset.UtcNow.UtcTicks;
      var acceptedAt = new DateTimeOffset(acceptedTicks - acceptedTicks % 10, TimeSpan.Zero);
      var sourceDigest = Hashing.Sha256Hex(JsonSerializer.Serialize(new
      {
        Version = "pbc-accepted-source-v1", request.FirmId, request.ClientId, request.EngagementId,
        RequestId = request.Id, AcceptedRequestRevision = request.Revision + 1,
        SourceRequestRevision = latestUpload.RequestRevision,
        UploadIntentId = latestUpload.Id, UploadIntentRevision = latestUpload.Revision,
        latestUpload.UploaderUserId, latestUpload.FileName, ByteCount = latestUpload.DeclaredByteCount,
        ContentSha256Hex = finalHash.ToLowerInvariant(), TransferOperationId = transferId,
        ProviderIdentity = operation.ResultIdentity!, ProviderReceiptDigest = providerDigest.ToLowerInvariant(),
        ProviderRegisteredAt = registeredAt, ReviewerUserId = actor.UserId, AcceptedAt = acceptedAt
      }));
      acceptanceReceipt = new PbcAcceptanceReceipt
      {
        Id = Guid.CreateVersion7(), FirmId = request.FirmId, ClientId = request.ClientId,
        EngagementId = request.EngagementId, PbcRequestId = request.Id,
        AcceptedRequestRevision = request.Revision + 1,
        SourceRequestRevision = latestUpload.RequestRevision,
        ReviewerUserId = actor.UserId,
        AcceptedAt = acceptedAt, PbcUploadIntentId = latestUpload.Id,
        UploadIntentRevision = latestUpload.Revision, UploaderUserId = latestUpload.UploaderUserId,
        FileName = latestUpload.FileName, ByteCount = latestUpload.DeclaredByteCount,
        ContentSha256Hex = finalHash.ToLowerInvariant(), TransferOperationId = transferId,
        ProviderIdentity = operation.ResultIdentity!, ProviderReceiptDigest = providerDigest.ToLowerInvariant(),
        ProviderRegisteredAt = registeredAt, SourceDigest = sourceDigest
      };
    }

    request.State = input.State;
    request.Revision++;
    request.UpdatedAt = acceptanceReceipt?.AcceptedAt ?? DateTimeOffset.UtcNow;
    request.ClarificationReason = input.State == PbcStates.ClarificationRequired
      ? input.ClarificationReason!.Trim() : request.ClarificationReason;
    if (input.State is PbcStates.Acknowledged or PbcStates.Resubmitted)
      db.PbcCommunications.Add(new PbcCommunication
      {
        Id = Guid.CreateVersion7(), FirmId = request.FirmId, ClientId = request.ClientId,
        EngagementId = request.EngagementId, PbcRequestId = request.Id, AuthorUserId = actor.UserId,
        Kind = PbcCommunicationKinds.ClientAction,
        Body = input.State == PbcStates.Acknowledged ? "The client acknowledged this request." : "The client resubmitted this request.",
        CreatedAt = request.UpdatedAt
      });
    if (input.State == PbcStates.Accepted)
    {
      request.AcceptedByUserId = actor.UserId;
      request.AcceptedAt = request.UpdatedAt;
      if (acceptanceReceipt is null)
        return CommandResult.Fail("pbc.acceptance-evidence", "The accepted source version was not captured.");
      db.PbcAcceptanceReceipts.Add(acceptanceReceipt);
    }
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  private static async Task<VerifiedPbcSubmission?> LoadLatestVerifiedSubmissionAsync(
    IAuditSphereDbContext db, PbcRequest request, CancellationToken ct)
  {
    var upload = await db.PbcUploadIntents.AsNoTracking().Where(x =>
        x.FirmId == request.FirmId && x.ClientId == request.ClientId &&
        x.EngagementId == request.EngagementId && x.PbcRequestId == request.Id)
      .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
      .FirstOrDefaultAsync(ct);
    var revisionOffset = request.State switch
    {
      PbcStates.Received => 1,
      PbcStates.UnderReview => 2,
      _ => 0
    };
    if (upload is null || revisionOffset == 0 || request.Revision <= revisionOffset ||
        upload.RequestRevision < 1 || upload.RequestRevision != request.Revision - revisionOffset ||
        upload.State != PbcUploadStates.Received ||
        await db.PbcUploadIntents.AsNoTracking().AnyAsync(x =>
          x.FirmId == request.FirmId && x.PbcRequestId == request.Id &&
          (x.State == PbcUploadStates.Started || x.State == PbcUploadStates.Chunking || x.State == PbcUploadStates.Staged), ct) ||
        upload.TransferOperationId is not { } transferId || upload.CompletedAt is null ||
        upload.ProviderRegisteredAt is not { } registeredAt ||
        upload.FinalSha256Hex is not { Length: 64 } finalHash ||
        upload.ProviderReceiptDigest is not { Length: 64 } providerDigest ||
        !string.Equals(finalHash, upload.DeclaredSha256Hex, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(providerDigest, finalHash, StringComparison.OrdinalIgnoreCase))
      return null;

    var operation = await db.DurableOperations.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == request.FirmId && x.Id == transferId &&
      x.OperationKind == PbcDocumentTransferHandler.Kind && x.TargetId == upload.Id &&
      x.ClientId == request.ClientId && x.EngagementId == request.EngagementId &&
      x.ExpectedRevision == upload.Revision - 1, ct);
    if (operation is null || operation.Status != OperationState.COMPLETED ||
        string.IsNullOrWhiteSpace(operation.ResultIdentity) || operation.ResultIdentity.Length > 1000 ||
        !string.Equals(operation.ResultDigest, finalHash, StringComparison.OrdinalIgnoreCase))
      return null;
    return new(upload, operation, registeredAt);
  }

  private static Task<CommandResult> AuthorizeAssignedReviewerAsync(
    IAuditSphereDbContext db, ActorContext actor, PbcRequest request, CancellationToken ct) =>
    actor.UserId != request.ReviewerUserId
      ? Task.FromResult(CommandResult.Fail(ErrorCodes.ScopeDenied, "Only the assigned reviewer can make this review decision."))
      : AuthorizationDecision.AuthorizeAsync(db, actor,
        new AuthorizationRequest(actor.FirmId, request.ClientId, request.EngagementId, ReviewerRoles, InternalOnly: true), ct);

  public static async Task<CommandResult<PbcUploadReceipt>> StartUploadAsync(
    IAuditSphereDbContext db, ActorContext actor, StartPbcUploadRequest input,
    CancellationToken ct = default)
  {
    var validation = ValidateUpload(input);
    if (validation is not null)
      return CommandResult<PbcUploadReceipt>.Fail("pbc.upload.invalid", validation);

    var request = await db.PbcRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == input.PbcRequestId && x.FirmId == actor.FirmId, ct);
    if (request is null)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeUploadActorAsync(db, actor, request, ct);
    if (!auth.Succeeded)
      return CommandResult<PbcUploadReceipt>.Fail(auth.ErrorCode!, auth.Message!);
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, request.EngagementId, $"upload {input.FileName.Trim()}", ct);
    if (!writable.Succeeded)
      return CommandResult<PbcUploadReceipt>.Fail(writable.ErrorCode!, writable.Message!);
    if (request.State is not (PbcStates.Sent or PbcStates.Acknowledged or PbcStates.Resubmitted or PbcStates.PartiallyReceived))
      return CommandResult<PbcUploadReceipt>.Fail("pbc.upload-state", "The request is not accepting an upload.");

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (!await LockUploadScopeAsync(db, actor, request.ClientId, request.EngagementId, ct))
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var lockedRequest = await db.PbcRequests.FromSqlInterpolated($"""
      SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND id = {input.PbcRequestId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (lockedRequest is null)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    await db.PbcRequests.Attach(lockedRequest).ReloadAsync(ct);
    if (lockedRequest.ClientId != request.ClientId || lockedRequest.EngagementId != request.EngagementId)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    auth = await AuthorizeUploadActorAsync(db, actor, lockedRequest, ct);
    if (!auth.Succeeded) return CommandResult<PbcUploadReceipt>.Fail(auth.ErrorCode!, auth.Message!);
    writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, lockedRequest.EngagementId,
      $"upload {input.FileName.Trim()}", ct);
    if (!writable.Succeeded)
    {
      // Only the refused-access audit record has been saved; no upload mutation has begun.
      await tx.CommitAsync(ct);
      return CommandResult<PbcUploadReceipt>.Fail(writable.ErrorCode!, writable.Message!);
    }
    if (lockedRequest.State is not (PbcStates.Sent or PbcStates.Acknowledged or PbcStates.Resubmitted or PbcStates.PartiallyReceived))
      return CommandResult<PbcUploadReceipt>.Fail("pbc.upload-state", "The request is not accepting an upload.");
    if (await db.PbcUploadIntents.AnyAsync(x => x.FirmId == actor.FirmId &&
        x.PbcRequestId == lockedRequest.Id &&
        (x.State == PbcUploadStates.Started || x.State == PbcUploadStates.Chunking || x.State == PbcUploadStates.Staged), ct))
      return CommandResult<PbcUploadReceipt>.Fail("pbc.upload-active", "Finish or reconcile the current upload before starting another version.");

    var now = DateTimeOffset.UtcNow;
    var capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    var intent = new PbcUploadIntent
    {
      Id = Guid.CreateVersion7(),
      FirmId = lockedRequest.FirmId,
      ClientId = lockedRequest.ClientId,
      EngagementId = lockedRequest.EngagementId,
      PbcRequestId = lockedRequest.Id,
      RequestRevision = lockedRequest.Revision + 1,
      UploaderUserId = actor.UserId,
      FileName = input.FileName.Trim(),
      ContentType = input.ContentType.Trim(),
      DeclaredByteCount = input.DeclaredByteCount,
      DeclaredSha256Hex = input.DeclaredSha256Hex.ToLowerInvariant(),
      CapabilityHash = Hashing.Sha256Hex(capability),
      ExpiresAt = now.AddHours(24),
      CreatedAt = now
    };
    lockedRequest.State = PbcStates.PartiallyReceived;
    lockedRequest.Revision++;
    lockedRequest.UpdatedAt = now;
    db.PbcUploadIntents.Add(intent);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<PbcUploadReceipt>.Ok(new PbcUploadReceipt(
      intent.Id, intent.PbcRequestId, intent.State, intent.ReceivedByteCount, intent.Revision, capability));
  }

  /// <summary>Reissues a short-lived, one-transfer capability after rechecking the current client
  /// participant, request window and exact original file fingerprint. Only its hash is retained.</summary>
  public static async Task<CommandResult<PbcUploadResumeReceipt>> ResumeUploadAsync(
    IAuditSphereDbContext db, ActorContext actor, ResumePbcUploadRequest input,
    CancellationToken ct = default)
  {
    if (input.PbcRequestId == Guid.Empty || input.UploadIntentId == Guid.Empty ||
        string.IsNullOrWhiteSpace(input.FileName) || input.FileName.Trim() != input.FileName || input.FileName.Length > 255 ||
        input.FileName.Contains('/') || input.FileName.Contains('\\') || input.FileName.Contains("..") ||
        input.DeclaredByteCount <= 0 || input.DeclaredByteCount > MaxUploadBytes || !IsSha256(input.DeclaredSha256Hex))
      return CommandResult<PbcUploadResumeReceipt>.Fail("pbc.upload.invalid", "Upload metadata is invalid or exceeds the bounded transfer policy.");

    // This is a client portal operation. Staff already have a separate reviewed completion workflow.
    if (!actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase))
      return CommandResult<PbcUploadResumeReceipt>.Fail(ErrorCodes.ScopeDenied, "Upload unavailable.");
    var current = await db.PbcRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == input.PbcRequestId && x.FirmId == actor.FirmId, ct);
    if (current is null)
      return CommandResult<PbcUploadResumeReceipt>.Fail(ErrorCodes.ScopeDenied, "Upload unavailable.");
    var auth = await AuthorizeClientAsync(db, actor, current, ct);
    if (!auth.Succeeded)
      return CommandResult<PbcUploadResumeReceipt>.Fail(auth.ErrorCode!, "Upload unavailable.");
    var uploadWindow = await ClientPortalService.RequireUploadWindowAsync(db, actor, current.EngagementId, ct);
    if (!uploadWindow.Succeeded)
      return CommandResult<PbcUploadResumeReceipt>.Fail(uploadWindow.ErrorCode!, "Upload unavailable.");
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, current.EngagementId,
      $"resume upload {input.FileName}", ct);
    if (!writable.Succeeded)
      return CommandResult<PbcUploadResumeReceipt>.Fail(writable.ErrorCode!, "Upload unavailable.");

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (!await LockUploadScopeAsync(db, actor, current.ClientId, current.EngagementId, ct))
      return CommandResult<PbcUploadResumeReceipt>.Fail(ErrorCodes.ScopeDenied, "Upload unavailable.");

    var request = await db.PbcRequests.FromSqlInterpolated($"""
      SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND id = {input.PbcRequestId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (request is not null) await db.PbcRequests.Attach(request).ReloadAsync(ct);
    if (request is null || request.ClientId != current.ClientId || request.EngagementId != current.EngagementId ||
        request.State is not (PbcStates.Sent or PbcStates.Acknowledged or PbcStates.Resubmitted or PbcStates.PartiallyReceived))
      return CommandResult<PbcUploadResumeReceipt>.Fail(ErrorCodes.ScopeDenied, "Upload unavailable.");

    auth = await AuthorizeClientAsync(db, actor, request, ct);
    if (!auth.Succeeded) return CommandResult<PbcUploadResumeReceipt>.Fail(auth.ErrorCode!, "Upload unavailable.");
    uploadWindow = await ClientPortalService.RequireUploadWindowAsync(db, actor, request.EngagementId, ct);
    if (!uploadWindow.Succeeded) return CommandResult<PbcUploadResumeReceipt>.Fail(uploadWindow.ErrorCode!, "Upload unavailable.");
    writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, request.EngagementId,
      $"resume upload {input.FileName}", ct);
    if (!writable.Succeeded)
    {
      // Preserve the refusal evidence without creating or changing an upload intent.
      await tx.CommitAsync(ct);
      return CommandResult<PbcUploadResumeReceipt>.Fail(writable.ErrorCode!, "Upload unavailable.");
    }

    var intent = await db.PbcUploadIntents.FromSqlInterpolated($"""
      SELECT * FROM pbc_upload_intents WHERE firm_id = {actor.FirmId} AND id = {input.UploadIntentId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    // A locking tracking query can reuse an earlier command's cached values; refresh under the row lock.
    if (intent is not null) await db.PbcUploadIntents.Attach(intent).ReloadAsync(ct);
    if (intent is null || intent.PbcRequestId != request.Id || intent.ClientId != request.ClientId ||
        intent.EngagementId != request.EngagementId || intent.FileName != input.FileName ||
        intent.DeclaredByteCount != input.DeclaredByteCount ||
        !string.Equals(intent.DeclaredSha256Hex, input.DeclaredSha256Hex, StringComparison.OrdinalIgnoreCase))
      return CommandResult<PbcUploadResumeReceipt>.Fail("pbc.upload.resume-mismatch", "Select the exact file originally chosen for this upload.");
    if (intent.State is not (PbcUploadStates.Started or PbcUploadStates.Chunking) || intent.ExpiresAt <= DateTimeOffset.UtcNow ||
        intent.ReceivedByteCount >= intent.DeclaredByteCount)
      return CommandResult<PbcUploadResumeReceipt>.Fail("pbc.upload.resume-unavailable", "This upload cannot be resumed. Start a new upload if the request is still open.");

    var chunks = await db.PbcUploadChunks.AsNoTracking().Where(x =>
      x.FirmId == actor.FirmId && x.PbcUploadIntentId == intent.Id).OrderBy(x => x.ChunkIndex)
      .Select(x => new { x.ChunkIndex, x.Offset, x.ByteCount }).ToListAsync(ct);
    long expectedOffset = 0;
    for (var index = 0; index < chunks.Count; index++)
    {
      var chunk = chunks[index];
      if (chunk.ChunkIndex != index || chunk.Offset != expectedOffset || chunk.ByteCount <= 0 || chunk.ByteCount > MaxChunkBytes)
        return CommandResult<PbcUploadResumeReceipt>.Fail(ErrorCodes.GateBlocked, "The staged upload needs review by your audit team.");
      expectedOffset += chunk.ByteCount;
    }
    if (expectedOffset != intent.ReceivedByteCount)
      return CommandResult<PbcUploadResumeReceipt>.Fail(ErrorCodes.GateBlocked, "The staged upload needs review by your audit team.");

    var capability = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    intent.CapabilityHash = Hashing.Sha256Hex(capability);
    intent.ExpiresAt = DateTimeOffset.UtcNow.AddHours(24);
    intent.Revision++;
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<PbcUploadResumeReceipt>.Ok(new(intent.Id, intent.PbcRequestId, intent.State,
      intent.ReceivedByteCount, chunks.Count, intent.Revision, capability));
  }

  public static async Task<CommandResult<PbcUploadReceipt>> RecordChunkAsync(
    IAuditSphereDbContext db, ActorContext actor, RecordPbcUploadChunkRequest input,
    CancellationToken ct = default)
  {
    var validation = ValidateChunk(input);
    if (validation is not null)
      return CommandResult<PbcUploadReceipt>.Fail("pbc.chunk.invalid", validation);

    var intent = await db.PbcUploadIntents.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == input.UploadIntentId && x.FirmId == actor.FirmId, ct);
    if (intent is null)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (!IsCapability(input.Capability) || Hashing.Sha256Hex(input.Capability) != intent.CapabilityHash)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var request = await db.PbcRequests.AsNoTracking().SingleAsync(x =>
      x.Id == intent.PbcRequestId && x.FirmId == actor.FirmId, ct);
    var auth = await AuthorizeUploadActorAsync(db, actor, request, ct);
    if (!auth.Succeeded)
      return CommandResult<PbcUploadReceipt>.Fail(auth.ErrorCode!, auth.Message!);

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (!await LockUploadScopeAsync(db, actor, request.ClientId, request.EngagementId, ct))
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var lockedRequest = await db.PbcRequests.FromSqlInterpolated($"""
      SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND id = {request.Id} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (lockedRequest is null) return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    await db.PbcRequests.Attach(lockedRequest).ReloadAsync(ct);
    if (lockedRequest.ClientId != request.ClientId || lockedRequest.EngagementId != request.EngagementId)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    auth = await AuthorizeUploadActorAsync(db, actor, lockedRequest, ct);
    if (!auth.Succeeded) return CommandResult<PbcUploadReceipt>.Fail(auth.ErrorCode!, auth.Message!);
    intent = await db.PbcUploadIntents.FromSqlInterpolated($"""
      SELECT * FROM pbc_upload_intents WHERE firm_id = {actor.FirmId} AND id = {input.UploadIntentId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (intent is null)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    await db.PbcUploadIntents.Attach(intent).ReloadAsync(ct);
    if (intent.PbcRequestId != lockedRequest.Id || intent.ClientId != lockedRequest.ClientId || intent.EngagementId != lockedRequest.EngagementId)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    // Recheck after acquiring the row lock so a capability rotated by ResumeUploadAsync cannot
    // authorize a chunk that passed the initial check just before rotation.
    if (!IsCapability(input.Capability) || Hashing.Sha256Hex(input.Capability) != intent.CapabilityHash)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var existing = await db.PbcUploadChunks.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.PbcUploadIntentId == intent.Id && x.ChunkIndex == input.ChunkIndex, ct);
    var hash = input.Sha256Hex.ToLowerInvariant();
    if (existing is not null)
    {
      if (existing.Offset != input.Offset || existing.ByteCount != input.ByteCount || existing.Sha256Hex != hash)
        return CommandResult<PbcUploadReceipt>.Fail("pbc.chunk.conflict", "A replayed chunk index has different content.");
      await tx.CommitAsync(ct);
      return CommandResult<PbcUploadReceipt>.Ok(new PbcUploadReceipt(intent.Id, intent.PbcRequestId,
        intent.State, intent.ReceivedByteCount, intent.Revision));
    }
    if (intent.ExpiresAt <= DateTimeOffset.UtcNow)
    {
      intent.State = PbcUploadStates.Expired;
      intent.FailureReason = "Upload capability expired.";
      intent.Revision++;
      await db.SaveChangesAsync(ct);
      await tx.CommitAsync(ct);
      return CommandResult<PbcUploadReceipt>.Fail("pbc.upload-expired", "The upload capability expired.");
    }
    if (intent.State is not (PbcUploadStates.Started or PbcUploadStates.Chunking))
      return CommandResult<PbcUploadReceipt>.Fail("pbc.chunk-state",
        "The upload intent no longer accepts new chunks.");
    var expectedIndex = await db.PbcUploadChunks.CountAsync(x =>
      x.FirmId == actor.FirmId && x.PbcUploadIntentId == intent.Id, ct);
    if (input.ChunkIndex != expectedIndex || input.Offset != intent.ReceivedByteCount)
      return CommandResult<PbcUploadReceipt>.Fail("pbc.chunk-offset", "Chunks must be sequential and contiguous.");
    if (input.ByteCount > intent.DeclaredByteCount - intent.ReceivedByteCount)
      return CommandResult<PbcUploadReceipt>.Fail("pbc.quota", "The chunk exceeds the declared upload size.");

    db.PbcUploadChunks.Add(new PbcUploadChunk
    {
      Id = Guid.CreateVersion7(), FirmId = intent.FirmId, ClientId = intent.ClientId,
      EngagementId = intent.EngagementId, PbcUploadIntentId = intent.Id,
      ChunkIndex = input.ChunkIndex, Offset = input.Offset, ByteCount = input.ByteCount,
      Sha256Hex = hash, StagedPath = input.StagedPath, ReceivedAt = DateTimeOffset.UtcNow
    });
    intent.ReceivedByteCount += input.ByteCount;
    intent.State = PbcUploadStates.Chunking;
    intent.Revision++;
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<PbcUploadReceipt>.Ok(new PbcUploadReceipt(intent.Id, intent.PbcRequestId,
      intent.State, intent.ReceivedByteCount, intent.Revision));
  }

  /// <summary>
  /// Trusted final-completion boundary (spec 43.5 item 5). Staff-gated: every staged chunk is
  /// re-read, its receipt digest re-verified, the combined SHA-256 checked against the declared
  /// hash and an executable-content signature is rejected independently of extension/MIME.
  /// On success the intent becomes STAGED and a durable TransferPbcDocument.v1 operation is
  /// queued in the same transaction. The PBC request is never RECEIVED from this command.
  /// </summary>
  public static async Task<CommandResult<PbcUploadReceipt>> CompleteUploadAsync(
    IAuditSphereDbContext db, ActorContext actor, CompletePbcUploadRequest input,
    IOperationStore operationStore, PbcDocumentTransferHandler transferHandler,
    CancellationToken ct = default)
  {
    if (input.UploadIntentId == Guid.Empty || !IsSha256(input.FinalSha256Hex))
      return CommandResult<PbcUploadReceipt>.Fail("pbc.upload.invalid", "A final content hash is required.");

    var intent = await db.PbcUploadIntents.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == input.UploadIntentId && x.FirmId == actor.FirmId, ct);
    if (intent is null)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeStaffAsync(db, actor, intent.ClientId, intent.EngagementId, ct);
    if (!auth.Succeeded)
      return CommandResult<PbcUploadReceipt>.Fail(auth.ErrorCode!, auth.Message!);

    var current = intent;
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (!await LockUploadScopeAsync(db, actor, current.ClientId, current.EngagementId, ct))
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    intent = await db.PbcUploadIntents.FromSqlInterpolated($"""
      SELECT * FROM pbc_upload_intents WHERE firm_id = {actor.FirmId} AND id = {input.UploadIntentId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (intent is null)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    await db.PbcUploadIntents.Attach(intent).ReloadAsync(ct);
    if (intent.ClientId != current.ClientId || intent.EngagementId != current.EngagementId || intent.PbcRequestId != current.PbcRequestId)
      return CommandResult<PbcUploadReceipt>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    auth = await AuthorizeStaffAsync(db, actor, intent.ClientId, intent.EngagementId, ct);
    if (!auth.Succeeded) return CommandResult<PbcUploadReceipt>.Fail(auth.ErrorCode!, auth.Message!);
    if (intent.State is PbcUploadStates.Staged or PbcUploadStates.Received)
    {
      return string.Equals(intent.FinalSha256Hex, input.FinalSha256Hex, StringComparison.OrdinalIgnoreCase)
        ? CommandResult<PbcUploadReceipt>.Ok(new PbcUploadReceipt(intent.Id, intent.PbcRequestId,
          intent.State, intent.ReceivedByteCount, intent.Revision))
        : CommandResult<PbcUploadReceipt>.Fail("pbc.upload.conflict", "The upload was already completed with a different hash.");
    }
    if (intent.State != PbcUploadStates.Chunking || intent.ReceivedByteCount != intent.DeclaredByteCount)
      return CommandResult<PbcUploadReceipt>.Fail("pbc.upload-incomplete", "The trusted transfer boundary has not received every declared byte.");
    if (!string.Equals(intent.DeclaredSha256Hex, input.FinalSha256Hex, StringComparison.OrdinalIgnoreCase))
      return CommandResult<PbcUploadReceipt>.Fail("pbc.hash-mismatch", "The completed content hash does not match the declared content.");

    var staged = await VerifyStagedChunksAsync(db, actor.FirmId, intent, ct);
    if (staged.Error is not null)
      return CommandResult<PbcUploadReceipt>.Fail(staged.Error, staged.Message);

    var nextRevision = intent.Revision + 1;
    var requestPayload = JsonSerializer.Serialize(new
    {
      uploadIntentId = intent.Id.ToString("D"),
      intentRevision = nextRevision,
      finalSha256Hex = intent.DeclaredSha256Hex.ToLowerInvariant(),
      declaredByteCount = intent.DeclaredByteCount,
      originatorSessionEpoch = actor.SessionEpoch
    });
    CommandResult<Guid> enqueued;
    try
    {
      enqueued = await operationStore.EnqueueAsync(db, new OperationRequest(
        actor.FirmId, intent.ClientId, intent.EngagementId, PbcDocumentTransferHandler.Kind,
        intent.Id, nextRevision, "pbc-transfer:" + intent.Id.ToString("D") + ":" + nextRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        requestPayload, actor.UserId), transferHandler, ct);
    }
    catch (OperationBlockedException)
    {
      enqueued = CommandResult<Guid>.Fail("pbc.transfer-request", "The transfer operation request was refused.");
    }
    if (!enqueued.Succeeded)
      return CommandResult<PbcUploadReceipt>.Fail(enqueued.ErrorCode!, enqueued.Message!);

    intent.State = PbcUploadStates.Staged;
    intent.TransferOperationId = enqueued.Value;
    intent.CompletedAt = DateTimeOffset.UtcNow;
    intent.FinalSha256Hex = input.FinalSha256Hex.ToLowerInvariant();
    intent.Revision = nextRevision;
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<PbcUploadReceipt>.Ok(new PbcUploadReceipt(intent.Id, intent.PbcRequestId,
      intent.State, intent.ReceivedByteCount, intent.Revision));
  }

  private sealed record StagedVerification(string? Error = null, string Message = "")
  {
    public static StagedVerification Ok() => new();
    public static StagedVerification Fail(string error, string message) => new(error, message);
  }

  /// <summary>Streams every staged chunk in receipt order, re-verifying its digest, the
  /// contiguous offsets, the total byte count and the combined declared SHA-256. Returns the
  /// first failure, including a non-executable content-signature verdict.</summary>
  private static async Task<StagedVerification> VerifyStagedChunksAsync(
    IAuditSphereDbContext db, Guid firmId, PbcUploadIntent intent, CancellationToken ct)
  {
    var chunks = await db.PbcUploadChunks.AsNoTracking()
      .Where(x => x.FirmId == firmId && x.PbcUploadIntentId == intent.Id)
      .OrderBy(x => x.ChunkIndex).ToListAsync(ct);
    if (chunks.Count == 0 || chunks[0].ChunkIndex != 0)
      return StagedVerification.Fail("pbc.staging-unverifiable", "No staged chunk receipts are available.");
    using var combined = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var buffer = new byte[64 * 1024];
    var head = new byte[8];
    var headLength = 0;
    long total = 0;
    foreach (var chunk in chunks)
    {
      if (chunk.Offset != total || string.IsNullOrWhiteSpace(chunk.StagedPath) || !File.Exists(chunk.StagedPath))
        return StagedVerification.Fail("pbc.staging-unverifiable", "A staged chunk is missing from the bounded staging volume.");
      using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
      await using var stream = new FileStream(chunk.StagedPath, FileMode.Open, FileAccess.Read,
        FileShare.Read, buffer.Length, options: FileOptions.Asynchronous | FileOptions.SequentialScan);
      long count = 0;
      int read;
      while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
      {
        count += read;
        if (count > chunk.ByteCount)
          return StagedVerification.Fail("pbc.staging-unverifiable", "A staged chunk is longer than its recorded receipt.");
        digest.AppendData(buffer, 0, read);
        combined.AppendData(buffer, 0, read);
        if (headLength < 8)
        {
          var take = Math.Min(8 - headLength, read);
          buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLength));
          headLength += take;
        }
      }
      if (count != chunk.ByteCount ||
          !string.Equals(Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant(),
            chunk.Sha256Hex, StringComparison.OrdinalIgnoreCase))
        return StagedVerification.Fail("pbc.staging-unverifiable", "A staged chunk does not match its recorded digest.");
      total += count;
    }
    if (total != intent.ReceivedByteCount || total != intent.DeclaredByteCount ||
        !string.Equals(Convert.ToHexString(combined.GetHashAndReset()).ToLowerInvariant(),
          intent.DeclaredSha256Hex, StringComparison.OrdinalIgnoreCase))
      return StagedVerification.Fail("pbc.staging-unverifiable", "The staged bytes do not match the declared content identity.");
    if (IsExecutableSignature(head.AsSpan(0, headLength)))
      return StagedVerification.Fail("pbc.content-rejected",
        "Executable content is rejected independently of the declared extension or content type.");
    return StagedVerification.Ok();
  }

  /// <summary>Conservative magic-number screen: known executable formats are refused before any
  /// provider transfer. Unknown or document signatures remain subject to the separate,
  /// sandboxed parsing boundary; no malware-free claim is ever made (spec 43.5 item 5).</summary>
  private static bool IsExecutableSignature(ReadOnlySpan<byte> head) =>
    head.Length >= 2 && head[0] == 0x4D && head[1] == 0x5A ||                    // PE/MZ
    head.Length >= 4 && head[0] == 0x7F && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F' || // ELF
    head.Length >= 4 && head[0] == 0xCA && head[1] == 0xFE && head[2] == 0xBA && head[3] == 0xBE || // Java class
    head.Length >= 2 && head[0] == (byte)'#' && head[1] == (byte)'!'; // Shebang script

  internal static async Task<CommandResult> AuthorizeStaffAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, Guid engagementId, CancellationToken ct) =>
    await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, clientId, engagementId, StaffRoles, InternalOnly: true), ct);

  internal static async Task<CommandResult> AuthorizeClientUploadTransferAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, Guid engagementId, Guid pbcRequestId,
    CancellationToken ct)
  {
    var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.Id == actor.UserId, ct);
    if (user is null || user.Disabled || user.UserKind != "Client" || user.SessionEpoch != actor.SessionEpoch)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var request = await db.PbcRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.ClientId == clientId && x.EngagementId == engagementId && x.Id == pbcRequestId, ct);
    if (request is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var participant = await ClientPortalService.IsRequestParticipantAsync(db, actor, request, ct);
    if (!participant) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var authorization = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, clientId, engagementId, ["ClientUser"]), ct);
    if (!authorization.Succeeded) return authorization;
    return await ClientPortalService.RequireUploadWindowAsync(db, actor, engagementId, ct);
  }

  private static async Task<CommandResult> AuthorizeClientAsync(
    IAuditSphereDbContext db, ActorContext actor, PbcRequest request, CancellationToken ct)
  {
    if (!await ClientPortalService.IsRequestParticipantAsync(db, actor, request, ct))
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    return await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, request.ClientId, request.EngagementId,
        ["ClientUser"]), ct);
  }

  // Share the durable operation fence order before locking a request or intent. In particular,
  // trusted completion must not hold an intent while waiting for the enqueue client fence.
  private static async Task<bool> LockUploadScopeAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid clientId, Guid engagementId, CancellationToken ct)
  {
    if (await db.FirmSafetyStates.FromSqlInterpolated($"SELECT * FROM firm_safety_states WHERE id = {actor.FirmId} FOR SHARE")
        .AsNoTracking().SingleOrDefaultAsync(ct) is null) return false;
    if (await db.ClientSafetyStates.FromSqlInterpolated($"SELECT * FROM client_safety_states WHERE id = {clientId} AND firm_id = {actor.FirmId} FOR UPDATE")
        .AsNoTracking().SingleOrDefaultAsync(ct) is null) return false;
    return await db.Engagements.FromSqlInterpolated($"SELECT * FROM engagements WHERE id = {engagementId} AND firm_id = {actor.FirmId} AND practice_client_id = {clientId} FOR SHARE")
      .AsNoTracking().SingleOrDefaultAsync(ct) is not null;
  }

  private static async Task<CommandResult> AuthorizeUploadActorAsync(
    IAuditSphereDbContext db, ActorContext actor, PbcRequest request, CancellationToken ct)
  {
    if (!actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase) ||
        !await ClientPortalService.IsRequestParticipantAsync(db, actor, request, ct))
      return await AuthorizeStaffAsync(db, actor, request.ClientId, request.EngagementId, ct);
    var auth = await AuthorizeClientAsync(db, actor, request, ct);
    if (!auth.Succeeded) return auth;
    return await ClientPortalService.RequireUploadWindowAsync(db, actor, request.EngagementId, ct);
  }

  private static bool AllowedTransition(string current, string next) =>
    (current, next) switch
    {
      (PbcStates.Draft, PbcStates.Sent) => true,
      (PbcStates.Sent, PbcStates.Acknowledged) => true,
      (PbcStates.Received, PbcStates.UnderReview) => true,
      (PbcStates.UnderReview, PbcStates.Accepted) => true,
      (PbcStates.UnderReview, PbcStates.ClarificationRequired) => true,
      (PbcStates.ClarificationRequired, PbcStates.Resubmitted) => true,
      (PbcStates.Accepted, PbcStates.Closed) => true,
      _ => false
    };

  private static string? ValidateRequest(CreatePbcRequestRequest input)
  {
    if (input.EngagementId == Guid.Empty || input.ClientOwnerUserId == Guid.Empty ||
        input.FirmOwnerUserId == Guid.Empty || input.ReviewerUserId == Guid.Empty)
      return "The engagement and assigned users are required.";
    if (string.IsNullOrWhiteSpace(input.Objective) || input.Objective.Length > 2000 ||
        string.IsNullOrWhiteSpace(input.EntityScope) || input.EntityScope.Length > 500 ||
        string.IsNullOrWhiteSpace(input.Area) || input.Area.Length > 200 ||
        string.IsNullOrWhiteSpace(input.RequestedFormat) || input.RequestedFormat.Length > 200 ||
        input.ControlTotals.Length > 2000 || string.IsNullOrWhiteSpace(input.Confidentiality) ||
        input.Confidentiality.Length > 100 || string.IsNullOrWhiteSpace(input.AcceptanceCriteria) ||
        input.AcceptanceCriteria.Length > 4000)
      return "PBC fields are missing or exceed their bounded lengths.";
    if (!ValidDate(input.PeriodStart) || !ValidDate(input.PeriodEnd) || !ValidDate(input.DueDate) ||
        string.CompareOrdinal(input.PeriodStart, input.PeriodEnd) > 0)
      return "PBC period and due date must be ISO dates with an ordered period.";
    return null;
  }

  private static string? ValidateUpload(StartPbcUploadRequest input)
  {
    if (input.PbcRequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.FileName) ||
        input.FileName.Trim() != input.FileName || input.FileName.Length > 255 ||
        input.FileName.Contains('/') || input.FileName.Contains('\\') || input.FileName.Contains("..") ||
        string.IsNullOrWhiteSpace(input.ContentType) || input.ContentType.Length > 200 ||
        input.DeclaredByteCount <= 0 || input.DeclaredByteCount > MaxUploadBytes ||
        !IsSha256(input.DeclaredSha256Hex))
      return "Upload metadata is invalid or exceeds the bounded transfer policy.";
    return null;
  }

  private static string? ValidateChunk(RecordPbcUploadChunkRequest input) =>
    input.UploadIntentId == Guid.Empty || input.ChunkIndex < 0 || input.Offset < 0 ||
    input.ByteCount is <= 0 or > MaxChunkBytes || !IsSha256(input.Sha256Hex)
      ? "Chunk metadata is invalid or exceeds the bounded transfer policy." : null;

  private static bool IsSha256(string? value) => value is { Length: 64 } &&
    value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

  private static bool IsCapability(string? value) => IsSha256(value);

  private static bool ValidDate(string value) =>
    DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
      System.Globalization.DateTimeStyles.None, out _);
}
