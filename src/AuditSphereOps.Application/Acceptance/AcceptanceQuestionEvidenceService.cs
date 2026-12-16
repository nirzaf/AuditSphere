using System.Text.Json;
using System.IO.Compression;
using System.Xml;
using System.Buffers.Binary;
using PdfSharp.Drawing;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Pdf.IO;

namespace AuditSphereOps.Application.Acceptance;

public sealed record AcceptanceQuestionEvidenceDownload(string FileName, byte[] Content, string ContentType);

/// <summary>Secure, append-only question evidence uploads and explicit deferrals for one client evaluation generation.</summary>
public static class AcceptanceQuestionEvidenceService
{
  public const int MaxEvidenceBytes = 10 * 1024 * 1024;
  private static readonly string[] EditRoles = ["Partner", "Manager", "Senior", "Staff", "EngagementLeader", "Auditor"];
  private static readonly string[] ReadRoles = ["Administrator", "Partner", "Manager", "Senior", "Staff", "EngagementLeader", "Auditor"];

  public static async Task<CommandResult<Guid>> UploadAsync(IAuditSphereDbContext db, ActorContext actor, Guid clientId,
    string questionCode, long generation, long expectedRevision, Guid requestId, string fileName, byte[] content,
    CancellationToken ct = default, string? serviceRoute = null, Guid? opportunityId = null, Guid? engagementId = null)
  {
    questionCode = (questionCode ?? string.Empty).Trim().ToUpperInvariant();
    var safeName = (fileName ?? string.Empty).Trim();
    if (!ValidIdentity(clientId, questionCode, generation, expectedRevision, requestId) ||
        !ValidScope(serviceRoute, opportunityId, engagementId) ||
        content is null || ValidatedType(safeName, content) is null)
      return CommandResult<Guid>.Fail("acceptance.evidence.invalid", "Attach a readable PDF, Word (.docx), JPEG or PNG file of at most 10 MB.");

    var authorization = await AuthorizeAsync(db, actor, clientId, EditRoles, ct, engagementId);
    if (!authorization.Succeeded) return CommandResult<Guid>.Fail(authorization.ErrorCode!, authorization.Message!);
    var sha = Hashing.Sha256Hex(content);
    var requestSha = RequestSha256(actor.UserId, clientId, questionCode, generation, expectedRevision,
      AcceptanceQuestionEvidenceActions.Attached, safeName, sha, null, serviceRoute, opportunityId, engagementId);
    return await RecordAsync(db, actor, clientId, questionCode.Trim(), generation, expectedRevision, requestId,
      requestSha, AcceptanceQuestionEvidenceActions.Attached, safeName, content.ToArray(), sha, null, EditRoles, ct,
      serviceRoute, opportunityId, engagementId);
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
        row.ContentSha256 is null || Hashing.Sha256Hex(row.Content) != row.ContentSha256)
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    var safeName = row.FileName ?? string.Empty;
    var contentType = ValidatedType(safeName, row.Content);
    if (contentType is null || contentType != row.ContentType)
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(ErrorCodes.ScopeDenied, "Evidence unavailable.");
    if (await AuthorizeAsync(db, actor, clientId, ReadRoles, ct) is { Succeeded: false } recheck)
      return CommandResult<AcceptanceQuestionEvidenceDownload>.Fail(recheck.ErrorCode!, recheck.Message!);
    return CommandResult<AcceptanceQuestionEvidenceDownload>.Ok(new(safeName, row.Content.ToArray(), contentType));
  }

  private static async Task<CommandResult<Guid>> RecordAsync(IAuditSphereDbContext db, ActorContext actor,
    Guid clientId, string questionCode, long generation, long expectedRevision, Guid requestId, string requestSha,
    string action, string? fileName, byte[]? content, string? contentSha, string? skipReason,
    string[] roles, CancellationToken ct, string? serviceRoute, Guid? opportunityId, Guid? engagementId)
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
    if (item is null || !string.Equals(item.Question.AttachmentRequirement,
          AcceptanceAttachmentRequirements.Required, StringComparison.Ordinal) &&
        !string.Equals(item.Question.AttachmentRequirement, AcceptanceAttachmentRequirements.Optional, StringComparison.Ordinal))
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
      ContentType = content is null ? null : EvidenceType(fileName!), Content = content,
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


  private static string? EvidenceType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
  {
    ".pdf" => "application/pdf",
    ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
    ".jpeg" or ".jpg" => "image/jpeg",
    ".png" => "image/png",
    _ => null
  };

  private static string? ValidatedType(string fileName, byte[] bytes)
  {
    if (bytes.Length is < 1 or > MaxEvidenceBytes || fileName.Length is < 5 or > 255 ||
        fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains("..", StringComparison.Ordinal) ||
        fileName.Any(char.IsControl)) return null;
    var type = EvidenceType(fileName);
    var valid = type switch
    {
      "application/pdf" => ValidPdf(bytes),
      "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ValidWord(bytes),
      "image/png" => ValidImage(bytes, false),
      "image/jpeg" => ValidImage(bytes, true),
      _ => false
    };
    return valid ? type : null;
  }

  private static bool ValidWord(byte[] bytes)
  {
    if (bytes.Length < 4 || !bytes.AsSpan(0, 4).SequenceEqual("PK\x03\x04"u8)) return false;
    try
    {
      using var stream = new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
      using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
      if (zip.Entries.Count is < 3 or > 2048 || zip.Entries.Any(e => e.Length > 32 * 1024 * 1024) ||
          zip.Entries.Sum(e => e.Length) > 64 * 1024 * 1024 ||
          zip.Entries.Select(e => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != zip.Entries.Count)
        return false;
      var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
        MaxCharactersInDocument = 8 * 1024 * 1024 };
      bool HasRoot(string path, string name, string ns, Func<XmlReader, bool>? child = null)
      {
        if (zip.GetEntry(path) is not { } entry) return false;
        using var reader = XmlReader.Create(entry.Open(), options);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != name || reader.NamespaceURI != ns)
          return false;
        var found = child is null;
        while (reader.Read())
          if (child is not null && reader.NodeType == XmlNodeType.Element && reader.Depth == 1 &&
              child(reader)) found = true;
        return found;
      }
      const string types = "http://schemas.openxmlformats.org/package/2006/content-types";
      const string rels = "http://schemas.openxmlformats.org/package/2006/relationships";
      return HasRoot("[Content_Types].xml", "Types", types, r => r.LocalName == "Override" &&
             r.NamespaceURI == types && r.GetAttribute("PartName") == "/word/document.xml" &&
             r.GetAttribute("ContentType") == "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml") &&
             HasRoot("_rels/.rels", "Relationships", rels, r => r.LocalName == "Relationship" &&
             r.NamespaceURI == rels && r.GetAttribute("Target") is "word/document.xml" or "/word/document.xml" &&
             r.GetAttribute("Type") == "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" &&
             r.GetAttribute("TargetMode") is null or "Internal") &&
             HasRoot("word/document.xml", "document",
               "http://schemas.openxmlformats.org/wordprocessingml/2006/main");
    }
    catch (Exception e) when (e is IOException or XmlException or InvalidDataException or ArgumentException)
    { return false; }
  }

  private static bool ValidImage(byte[] bytes, bool jpeg)
  {
    // Refuse oversized decoded rasters before PDFsharp parses the image.
    var b = bytes.AsSpan();
    uint w = 0, h = 0;
    if (!jpeg)
    {
      if (b.Length < 45 || !b[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
          !b.Slice(12, 4).SequenceEqual("IHDR"u8) || !b.Slice(b.Length - 8, 4).SequenceEqual("IEND"u8))
        return false;
      w = BinaryPrimitives.ReadUInt32BigEndian(b[16..]);
      h = BinaryPrimitives.ReadUInt32BigEndian(b[20..]);
    }
    else
    {
      if (b.Length < 8 || b[0] != 255 || b[1] != 216 || b[^2] != 255 || b[^1] != 217) return false;
      for (var i = 2; i + 4 <= b.Length;)
      {
        if (b[i++] != 255) return false;
        while (i < b.Length && b[i] == 255) i++;
        if (i + 2 >= b.Length) return false;
        var marker = b[i++];
        var segment = BinaryPrimitives.ReadUInt16BigEndian(b[i..]);
        if (segment < 2 || i + segment > b.Length) return false;
        if (marker is 0xc0 or 0xc1 or 0xc2)
        {
          if (segment < 8) return false;
          h = BinaryPrimitives.ReadUInt16BigEndian(b[(i + 3)..]);
          w = BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]);
          break;
        }
        if (marker is 0xda or 0xd9) return false;
        i += segment;
      }
    }
    if (w == 0 || h == 0 || (ulong)w * h > 16_000_000) return false;
    try
    {
      using var stream = new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
      using var image = XImage.FromStream(stream);
      return image.PixelWidth == w && image.PixelHeight == h;
    }
    catch { return false; }
  }

  private static bool ValidPdf(byte[] bytes)
  {
    if (bytes.Length < 5 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) return false;
    try
    {
      using var stream = new MemoryStream(bytes);
      using var document = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
      return document.PageCount > 0 && !document.SecuritySettings.IsEncrypted;
    }
    catch { return false; }
  }
}
