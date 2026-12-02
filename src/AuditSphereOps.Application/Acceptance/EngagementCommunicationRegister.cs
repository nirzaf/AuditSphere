using System.Data;
using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Records;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Records;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Acceptance;

public sealed record RecordEngagementCommunication(Guid RequestId, string Kind, DateOnly OccurredOn, string Subject,
  string Notes, string? CorrespondenceReference = null, string? Commitment = null, DateOnly? FollowUpOn = null,
  Guid? ResponsibleUserId = null);
public sealed record EngagementCommunicationNoteReceipt(Guid EngagementId, Guid RequestId, Guid NoteId);
public sealed record EngagementCommunicationNoteView(Guid Id, string Kind, DateOnly OccurredOn, string Subject,
  string Notes, string? CorrespondenceReference, string? Commitment, DateOnly? FollowUpOn,
  string? ResponsibleName, string? RecordedByName, DateTimeOffset RecordedAtUtc);
public sealed record CommunicationFollowUpStaff(Guid UserId, string Name);
public sealed record EngagementCommunicationRegisterPage(Guid EngagementId, bool CanRecord, int Page,
  bool HasMore, IReadOnlyList<EngagementCommunicationNoteView> Entries,
  IReadOnlyList<CommunicationFollowUpStaff> EligibleStaff);

public static class EngagementCommunicationRegister
{
  private const int PageSize = 20;
  private const int StaffChoiceLimit = 100;

  public static async Task<CommandResult<EngagementCommunicationRegisterPage>> ReadAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid engagementId, int page, CancellationToken ct = default)
  {
    if (page is < 0 or > 1000)
      return CommandResult<EngagementCommunicationRegisterPage>.Fail("request.invalid", "Choose a valid register page.");
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<EngagementCommunicationRegisterPage>.Fail(ErrorCodes.GateBlocked, "The communication register requires an independent read snapshot.");

    EngagementCommunicationRegisterPage result;
    Guid clientId;
    var now = DateTimeOffset.UtcNow;
    await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var eligibleClient = await AuthorizedClientAsync(db, actor, engagementId, ct);
      if (eligibleClient is null) return Denied<EngagementCommunicationRegisterPage>();
      clientId = eligibleClient.Value;
      var frozen = await db.EngagementFileFreezes.AsNoTracking().AnyAsync(f => f.FirmId == actor.FirmId &&
        f.EngagementId == engagementId && f.ClientId == clientId && f.State == FileFreezeStates.Frozen, ct);
      var notes = await ScopedNotes(db, actor, clientId, engagementId)
        .OrderByDescending(n => n.OccurredOn).ThenByDescending(n => n.RecordedAtUtc).ThenByDescending(n => n.Id)
        .Skip(page * PageSize).Take(PageSize + 1).ToListAsync(ct);
      var more = notes.Count > PageSize;
      if (more) notes.RemoveAt(PageSize);
      var staffIds = notes.Select(n => n.AuthorUserId).Concat(notes.Where(n => n.ResponsibleUserId.HasValue)
        .Select(n => n.ResponsibleUserId!.Value)).Distinct().ToArray();
      var names = await db.Users.AsNoTracking().Where(u => u.FirmId == actor.FirmId && staffIds.Contains(u.Id))
        .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
      var options = frozen ? [] : await EligibleStaff(db, actor.FirmId, clientId, engagementId, now)
        .OrderBy(u => u.DisplayName).ThenBy(u => u.Id)
        .Take(StaffChoiceLimit).Select(u => new CommunicationFollowUpStaff(u.Id, u.DisplayName)).ToListAsync(ct);
      result = new(engagementId, !frozen, page, more, notes.Select(note =>
        new EngagementCommunicationNoteView(note.Id, note.Kind, note.OccurredOn, note.Subject, note.Notes,
          note.CorrespondenceReference, note.Commitment, note.FollowUpOn,
          note.ResponsibleUserId is { } owner ? names.GetValueOrDefault(owner) : null,
          names.GetValueOrDefault(note.AuthorUserId), note.RecordedAtUtc)).ToArray(), options);
      await tx.CommitAsync(ct);
    }
    if (await AuthorizedClientAsync(db, actor, engagementId, ct) != clientId)
      return Denied<EngagementCommunicationRegisterPage>();
    return CommandResult<EngagementCommunicationRegisterPage>.Ok(result);
  }

  public static async Task<CommandResult<EngagementCommunicationNoteReceipt>> RecordAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid engagementId, RecordEngagementCommunication request, CancellationToken ct = default)
  {
    var now = DateTimeOffset.UtcNow;
    var input = Canonical(request, DateOnly.FromDateTime(now.UtcDateTime));
    if (input is null) return CommandResult<EngagementCommunicationNoteReceipt>.Fail("communication.invalid",
      "Choose a type and past or current date, then provide a subject and notes. A correspondence needs a reference. A follow-up needs a commitment, date and responsible staff member.");
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<EngagementCommunicationNoteReceipt>.Fail(ErrorCodes.GateBlocked, "Recording a communication requires an independent transaction.");
    var clientId = await AuthorizedClientAsync(db, actor, engagementId, ct);
    if (clientId is null) return Denied<EngagementCommunicationNoteReceipt>();

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    var locked = await db.Engagements.FromSqlInterpolated(
      $"SELECT * FROM engagements WHERE firm_id = {actor.FirmId} AND id = {engagementId} AND practice_client_id = {clientId.Value} FOR UPDATE")
      .AsNoTracking().SingleOrDefaultAsync(ct);
    if (locked is null || await AuthorizedClientAsync(db, actor, engagementId, ct) != clientId)
      return Denied<EngagementCommunicationNoteReceipt>();

    var digest = Hashing.Sha256Hex(JsonSerializer.Serialize(new { actor.FirmId, ClientId = clientId.Value, engagementId, actor.UserId, Input = input }));
    var prior = await ScopedNotes(db, actor, clientId.Value, engagementId).SingleOrDefaultAsync(n =>
      n.AuthorUserId == actor.UserId && n.RequestId == input.RequestId, ct);
    if (prior is not null)
    {
      if (!string.Equals(prior.RequestDigest, digest, StringComparison.Ordinal))
        return CommandResult<EngagementCommunicationNoteReceipt>.Fail(ErrorCodes.IdempotencyConflict, "This request key is already bound to different notes.");
      await tx.CommitAsync(ct);
      return CommandResult<EngagementCommunicationNoteReceipt>.Ok(Receipt(prior));
    }

    var writable = await FileFreezeService.RequireWritableAsync(db, actor, engagementId, "ENGAGEMENT_COMMUNICATION_NOTE", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct);
      return CommandResult<EngagementCommunicationNoteReceipt>.Fail(writable.ErrorCode!, writable.Message!);
    }

    if (input.ResponsibleUserId is { } responsible && !await EligibleStaff(db, actor.FirmId, clientId.Value, engagementId,
        DateTimeOffset.UtcNow).AnyAsync(u => u.Id == responsible, ct))
      return CommandResult<EngagementCommunicationNoteReceipt>.Fail("communication.staff-unavailable",
        "Choose a current staff member for this engagement.");
    var note = new EngagementCommunicationNote
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = clientId.Value, EngagementId = engagementId,
      AuthorUserId = actor.UserId, RequestId = input.RequestId, RequestDigest = digest, Kind = input.Kind,
      OccurredOn = input.OccurredOn, Subject = input.Subject, Notes = input.Notes,
      CorrespondenceReference = input.CorrespondenceReference, Commitment = input.Commitment,
      FollowUpOn = input.FollowUpOn, ResponsibleUserId = input.ResponsibleUserId, RecordedAtUtc = DateTimeOffset.UtcNow,
    };
    db.EngagementCommunicationNotes.Add(note);
    await db.SaveChangesAsync(ct);
    if (await AuthorizedClientAsync(db, actor, engagementId, ct) != clientId)
      return Denied<EngagementCommunicationNoteReceipt>();
    await tx.CommitAsync(ct);
    return CommandResult<EngagementCommunicationNoteReceipt>.Ok(Receipt(note));
  }

  public static async Task<CommandResult<EngagementCommunicationNoteReceipt>> ReceiptAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid engagementId, Guid requestId, CancellationToken ct = default)
  {
    var clientId = await AuthorizedClientAsync(db, actor, engagementId, ct);
    if (clientId is null) return Denied<EngagementCommunicationNoteReceipt>();
    var note = await ScopedNotes(db, actor, clientId.Value, engagementId).SingleOrDefaultAsync(n =>
      n.AuthorUserId == actor.UserId && n.RequestId == requestId, ct);
    if (await AuthorizedClientAsync(db, actor, engagementId, ct) != clientId) return Denied<EngagementCommunicationNoteReceipt>();
    return note is null
      ? CommandResult<EngagementCommunicationNoteReceipt>.Fail("communication.receipt-not-found", "No matching register receipt has been observed.")
      : CommandResult<EngagementCommunicationNoteReceipt>.Ok(Receipt(note));
  }

  private static async Task<Guid?> AuthorizedClientAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct)
  {
    var clientId = await db.Engagements.AsNoTracking().Where(e => e.FirmId == actor.FirmId && e.Id == engagementId)
      .Select(e => (Guid?)e.PracticeClientId).SingleOrDefaultAsync(ct);
    if (clientId is null) return null;
    var auth = await EngagementCommunicationTimelineQuery.AuthorizeAsync(db, actor, clientId.Value, engagementId, ct);
    return auth.Succeeded ? clientId : null;
  }

  private static IQueryable<EngagementCommunicationNote> ScopedNotes(IAuditSphereDbContext db, ActorContext actor,
    Guid clientId, Guid engagementId) => db.EngagementCommunicationNotes.AsNoTracking()
      .Where(n => n.FirmId == actor.FirmId && n.ClientId == clientId && n.EngagementId == engagementId);

  private static IQueryable<AuditSphereOps.Domain.Security.AppUser> EligibleStaff(IAuditSphereDbContext db, Guid firmId,
    Guid clientId, Guid engagementId, DateTimeOffset now) =>
    db.Users.AsNoTracking().Where(u => u.FirmId == firmId && u.UserKind == "Staff" && !u.Disabled &&
      db.RoleGrants.Any(g => g.FirmId == firmId && g.UserId == u.Id && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now) &&
        ((g.ClientId == null && g.EngagementId == null) ||
         (g.ClientId == clientId && (g.EngagementId == null || g.EngagementId == engagementId)))));

  private static RecordEngagementCommunication? Canonical(RecordEngagementCommunication request, DateOnly today)
  {
    var subject = request.Subject?.Trim();
    var notes = request.Notes?.Trim();
    var reference = string.IsNullOrWhiteSpace(request.CorrespondenceReference) ? null : request.CorrespondenceReference.Trim();
    var commitment = string.IsNullOrWhiteSpace(request.Commitment) ? null : request.Commitment.Trim();
    if (request.RequestId == Guid.Empty || request.Kind is not ("MEETING" or "PHONE_CALL" or "CORRESPONDENCE") ||
        request.OccurredOn == default || request.OccurredOn > today || subject is null || notes is null ||
        subject.Length is < 1 or > 200 || subject.Any(char.IsControl) || notes.Length is < 1 or > 6000 ||
        notes.Contains('\0') || reference is { Length: > 250 } || reference?.Any(char.IsControl) == true ||
        commitment is { Length: > 2000 } || commitment?.Contains('\0') == true ||
        request.Kind == "CORRESPONDENCE" && reference is null || request.ResponsibleUserId == Guid.Empty ||
        request.FollowUpOn.HasValue != request.ResponsibleUserId.HasValue ||
        (request.FollowUpOn is { } followUp && (followUp < request.OccurredOn || commitment is null)))
      return null;
    return request with { Subject = subject, Notes = notes, CorrespondenceReference = reference, Commitment = commitment };
  }

  private static EngagementCommunicationNoteReceipt Receipt(EngagementCommunicationNote note) => new(note.EngagementId, note.RequestId, note.Id);

  private static CommandResult<T> Denied<T>() => CommandResult<T>.Fail(ErrorCodes.ScopeDenied, "The communication register is unavailable in your current engagement scope.");
}
