using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Pdf.IO;

namespace AuditSphereOps.Application.Acceptance;

public sealed record AcceptanceQuestionEvidenceDownload(string FileName, byte[] Content, string ContentType, bool CanPreview);

/// <summary>Secure, append-only question evidence uploads and explicit deferrals for one client evaluation generation.</summary>
public static class AcceptanceQuestionEvidenceService
{
  public const int MaxFileBytes = AcceptanceEvidenceFile.MaxBytes;
  private static readonly string[] EditRoles = ["Partner", "Manager", "Senior", "Staff", "EngagementLeader", "Auditor"];
  private static readonly string[] ReadRoles = ["Administrator", "Partner", "Manager", "Senior", "Staff", "EngagementLeader", "Auditor"];

  public static async Task<CommandResult<Guid>> UploadAsync(IAuditSphereDbContext db, ActorContext actor, Guid clientId,
    string questionCode, long generation, long expectedRevision, Guid requestId, string fileName, byte[] content,
    CancellationToken ct = default, string? serviceRoute = null, Guid? opportunityId = null, Guid? engagementId = null)
  {
    questionCode = (questionCode ?? string.Empty).Trim().ToUpperInvariant();
    var safeName = Path.GetFileName(fileName ?? string.Empty).Trim();
    if (content is null || !ValidIdentity(clientId, questionCode, generation, expectedRevision, requestId) ||
        !ValidScope(serviceRoute, opportunityId, engagementId) ||
        content.Length is < 1 or > MaxFileBytes)
      return CommandResult<Guid>.Fail("acceptance.evidence.invalid", "Attach a supported, readable document or image of at most 10 MB.");

    var authorization = await AuthorizeAsync(db, actor, clientId, EditRoles, ct, engagementId);
    if (!authorization.Succeeded) return CommandResult<Guid>.Fail(authorization.ErrorCode!, authorization.Message!);
    var contentType = AcceptanceEvidenceFile.Validate(safeName, content);
    if (contentType is null)
      return CommandResult<Guid>.Fail("acceptance.evidence.invalid", "Attach a supported, readable document or image of at most 10 MB.");
    var sha = Hashing.Sha256Hex(content);
    var requestSha = RequestSha256(actor.UserId, clientId, questionCode, generation, expectedRevision,
      AcceptanceQuestionEvidenceActions.Attached, safeName, sha, null, serviceRoute, opportunityId, engagementId);
    return await RecordAsync(db, actor, clientId, questionCode.Trim(), generation, expectedRevision, requestId,
      requestSha, AcceptanceQuestionEvidenceActions.Attached, safeName, content.ToArray(), sha, null, EditRoles, ct,
      serviceRoute, opportunityId, engagementId, contentType);
  }

  public static async Task<CommandResult<Guid>> SkipAsync(IAuditSphereDbContext db, ActorContext actor, Guid clientId,
    string questionCode, long generation, long expectedRevision, Guid requestId, string reason,
    CancellationToken ct = default, string? serviceRoute = null, Guid? opportunityId = null, Guid? engagementId = null)
  {
    questionCode = (questionCode ?? string.Empty).Trim().ToUpperInvariant();
    var normalizedReason = (reason ?? string.Empty).Trim();
    if (!ValidIdentity(clientId, questionCode, generation, expectedRevision, requestId) ||
        !ValidScope(serviceRoute, opportunityId, engagementId) ||
        normalizedReason.Length is < 3 or > 2000 || normalizedReason.Any(char.IsControl))
      return CommandResult<Guid>.Fail("acceptance.evidence.invalid", "State why the required evidence is being deferred.");

    var authorization = await AuthorizeAsync(db, actor, clientId, EditRoles, ct, engagementId);
    if (!authorization.Succeeded) return CommandResult<Guid>.Fail(authorization.ErrorCode!, authorization.Message!);
    var requestSha = RequestSha256(actor.UserId, clientId, questionCode, generation, expectedRevision,
      AcceptanceQuestionEvidenceActions.Skipped, null, null, normalizedReason, serviceRoute, opportunityId, engagementId);
    return await RecordAsync(db, actor, clientId, questionCode.Trim(), generation, expectedRevision, requestId,
      requestSha, AcceptanceQuestionEvidenceActions.Skipped, null, null, null, normalizedReason, EditRoles, ct,
      serviceRoute, opportunityId, engagementId);
  }

  public static async Task<CommandResult<AcceptanceQuestionEvidenceDownload>> DownloadAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, Guid evidenceId, CancellationToken ct = default)
  {
    if (clientId == Guid.Empty || evidenceId == Guid.Empty)
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    var authorization = await AuthorizeAsync(db, actor, clientId, ReadRoles, ct);
    if (!authorization.Succeeded)
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(authorization.ErrorCode!, authorization.Message!);
    var row = await db.AcceptanceQuestionEvidenceActions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.PracticeClientId == clientId && x.Id == evidenceId &&
      x.Action == AcceptanceQuestionEvidenceActions.Attached, ct);
    if (row?.Content is null || row.ByteCount != row.Content.LongLength ||
        row.ContentSha256 is null || Hashing.Sha256Hex(row.Content) != row.ContentSha256 || row.ContentType is null)
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    var validatedType = AcceptanceEvidenceFile.Validate(row.FileName ?? string.Empty, row.Content);
    // Historical PDFs were accepted under the original readable-PDF policy. Retain download
    // access to those exact hashed bytes, while allowing inline preview only after current validation.
    if (validatedType != row.ContentType && !(row.ContentType == AcceptanceEvidenceFile.Pdf && ReadableHistoricalPdf(row.Content)))
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    var safeName = Path.GetFileName(row.FileName ?? string.Empty);
    if (await AuthorizeAsync(db, actor, clientId, ReadRoles, ct) is { Succeeded: false } recheck)
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(recheck.ErrorCode!, recheck.Message!);
    return CommandResult<AcceptanceQuestionEvidenceDownload>.Ok(new(safeName, row.Content.ToArray(), row.ContentType, validatedType == row.ContentType &&
      row.ContentType is AcceptanceEvidenceFile.Pdf or AcceptanceEvidenceFile.Jpeg or AcceptanceEvidenceFile.Png));
  }

  private static async Task<CommandResult<Guid>> RecordAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid clientId, string questionCode, long generation, long expectedRevision, Guid requestId, string requestSha,
    string action, string? fileName, byte[]? content, string? contentSha, string? skipReason,
    string[] roles, CancellationToken ct, string? serviceRoute, Guid? opportunityId, Guid? engagementId, string? contentType = null)
  {
    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (!await AcceptanceCommandAuthority.LockFirmAsync(db, actor, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");
    var replay = await db.AcceptanceQuestionEvidenceActions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.ActorUserId == actor.UserId && x.RequestId == requestId, ct);
    if (replay is not null)
    {
      if (replay.RequestSha256 != requestSha)
        return CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "This evidence request identity was already used with different content.");
      if (tx is not null) await tx.CommitAsync(ct);
      return CommandResult<Guid>.Ok(replay.Id);
    }

    var clientState = await db.ClientSafetyStates.FromSql(
      $"SELECT * FROM client_safety_states WHERE id = {clientId} AND firm_id = {actor.FirmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);
    if (clientState is null)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    var auth = await AcceptanceCommandAuthority.CheckAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, clientId, engagementId, RequiredRoles: roles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (engagementId.HasValue && !await db.Engagements.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId &&
        x.PracticeClientId == clientId && x.Id == engagementId.Value && x.ServiceRoute == serviceRoute, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    if (opportunityId.HasValue && !await db.Opportunities.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId &&
        x.Id == opportunityId.Value && x.AcceptanceClientId == clientId && x.ServiceRoute == serviceRoute &&
        x.EntityScopeConfirmedByUserId != null && x.EntityScopeConfirmedAt != null, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    if (clientState.InputGeneration != generation)
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale, "Reload the current evaluation before changing question evidence.");

    var checklist = await AcceptanceChecklistService.LoadAsync(db, actor.FirmId, clientId, engagementId, generation, ct,
      serviceRoute, opportunityId);
    var item = checklist.Items.SingleOrDefault(x => string.Equals(x.Question.Code, questionCode, StringComparison.OrdinalIgnoreCase));
    if (item is null)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    if (action == AcceptanceQuestionEvidenceActions.Skipped &&
        item.Question.AttachmentRequirement != AcceptanceAttachmentRequirements.Required)
      return CommandResult<Guid>.Fail("acceptance.evidence.invalid", "Only required evidence can be explicitly deferred.");
    if (action == AcceptanceQuestionEvidenceActions.Skipped &&
        item.Evidence?.Action == AcceptanceQuestionEvidenceActions.Attached)
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "An attached document cannot be replaced by a deferral; upload a new evidence revision if it needs correction.");
    if (checklist.Path == AcceptancePaths.Continuance &&
        !await AcceptanceChecklistService.HasCurrentContinuanceAsync(db, actor.FirmId, clientId, generation,
          serviceRoute, opportunityId, engagementId, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Start the current continuance review before recording evidence.");
    var decisions = db.AcceptanceDecisions.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.PracticeClientId == clientId && x.Generation == generation && x.Decision != "Pending");
    if (opportunityId.HasValue)
      decisions = decisions.Where(x => x.OpportunityId == opportunityId && x.EngagementId == null);
    else if (engagementId.HasValue)
      decisions = decisions.Where(x => x.EngagementId == engagementId && x.OpportunityId == null);
    else if (!string.IsNullOrWhiteSpace(serviceRoute))
      decisions = decisions.Where(x => x.ServiceRoute == serviceRoute && x.EngagementId == null && x.OpportunityId == null);
    else
      decisions = decisions.Where(x => x.EngagementId == null && x.OpportunityId == null);
    if (await decisions.AnyAsync(ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "A professional decision is already recorded; its evidence is immutable.");
    if ((item.Evidence?.Revision ?? 0) != expectedRevision)
      return CommandResult<Guid>.Fail(ErrorCodes.StaleRevision, "Question evidence changed. Reload it before saving.");

    var revision = (await db.AcceptanceQuestionEvidenceActions.Where(x => x.FirmId == actor.FirmId &&
      x.PracticeClientId == clientId && x.Bank == item.Question.Bank && x.QuestionId == item.Question.Code &&
      x.Generation == generation).MaxAsync(x => (long?)x.Revision, ct) ?? 0) + 1;
    var row = new AcceptanceQuestionEvidenceAction
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, PracticeClientId = clientId,
      Bank = item.Question.Bank, QuestionId = item.Question.Code, Generation = generation, Revision = revision,
      Action = action, SkipReason = skipReason, FileName = fileName,
      ContentType = contentType, Content = content,
      ByteCount = content?.LongLength, ContentSha256 = contentSha, ActorUserId = actor.UserId,
      CreatedAt = DateTimeOffset.UtcNow, RequestId = requestId, RequestSha256 = requestSha
    };
    db.AcceptanceQuestionEvidenceActions.Add(row);
    await db.SaveChangesAsync(ct);
    auth = await AcceptanceCommandAuthority.CheckAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, clientId, engagementId, RequiredRoles: roles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(row.Id);
  }

  private static async Task<CommandResult> AuthorizeAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid clientId, string[] roles, CancellationToken ct, Guid? engagementId = null) =>
    await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, clientId, engagementId, RequiredRoles: roles, InternalOnly: true), ct);

  private static bool ValidIdentity(Guid clientId, string? questionCode, long generation, long expectedRevision, Guid requestId) =>
    clientId != Guid.Empty && questionCode is { Length: 6 } &&
    (questionCode.StartsWith("CE-", StringComparison.Ordinal) || questionCode.StartsWith("RV-", StringComparison.Ordinal)) &&
    questionCode.AsSpan(3).IndexOfAnyExceptInRange('0', '9') < 0 &&
    generation >= 1 && expectedRevision >= 0 && requestId != Guid.Empty;

  private static bool ValidScope(string? serviceRoute, Guid? opportunityId, Guid? engagementId) =>
    opportunityId != Guid.Empty && engagementId != Guid.Empty && !(opportunityId.HasValue && engagementId.HasValue) &&
    (!(opportunityId.HasValue || engagementId.HasValue) || !string.IsNullOrWhiteSpace(serviceRoute)) &&
    (string.IsNullOrWhiteSpace(serviceRoute) || serviceRoute.Trim().Length <= 100);

  private static string RequestSha256(Guid actorId, Guid clientId, string questionCode, long generation, long expectedRevision,
    string action, string? fileName, string? fileSha, string? reason, string? serviceRoute, Guid? opportunityId, Guid? engagementId) =>
    Hashing.Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(new
    {
      actorId, clientId, questionCode, generation, expectedRevision, action, fileName, fileSha, reason,
      serviceRoute, opportunityId, engagementId
    }));

  private static bool ReadableHistoricalPdf(byte[] bytes)
  {
    if (!bytes.AsSpan().StartsWith("%PDF-"u8)) return false;
    try
    {
      using var stream = new MemoryStream(bytes);
      using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
      return pdf.PageCount > 0 && !pdf.SecuritySettings.IsEncrypted;
    }
    catch (Exception) { return false; }
  }
}
