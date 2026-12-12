using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record UpdateClientProfileRequest(
  Guid ClientId,
  string LegalName,
  string? CommercialName = null,
  string? RegistrationNumber = null,
  string? TaxRegistrationNumber = null,
  string? EntityType = null,
  string? Jurisdiction = null,
  string? RestrictedProfile = null,
  long? ExpectedGeneration = null);

public sealed record SetClientArchiveRequest(Guid ClientId, bool IsArchived, long ExpectedRevision);
public sealed record ClientArchiveState(bool IsArchived, DateTimeOffset? LastArchivedAt, long Revision);

public sealed record UpdateClientContactRequest(
  Guid ContactId,
  string FullName,
  string Email,
  string Role,
  string? Phone = null,
  string? Title = null,
  string? SignatoryAuthority = null,
  string? ApprovedScope = null,
  DateTimeOffset? ValidFrom = null,
  DateTimeOffset? ValidTo = null,
  bool Primary = false,
  bool IsActive = true);

public sealed record CreateClientRelationshipRequest(
  Guid PrimaryClientId,
  Guid RelatedClientId,
  string RelationshipKind,
  decimal? OwnershipPercentage = null,
  DateOnly? EffectiveFrom = null,
  DateOnly? EffectiveTo = null,
  string? Notes = null);

public sealed record RevokeClientRelationshipRequest(
  Guid ClientId,
  Guid RelationshipId,
  string Reason);

public sealed record ClientRelationshipCandidate(Guid Id, string Name);
public sealed record ClientRelationshipCandidates(
  IReadOnlyList<ClientRelationshipCandidate> Items,
  int Total,
  int Page,
  int PageSize);

public sealed record ClientRelationshipDto(
  Guid Id,
  Guid PrimaryClientId,
  string PrimaryClientName,
  Guid RelatedClientId,
  string RelatedClientName,
  string RelationshipKind,
  decimal? OwnershipPercentage,
  DateOnly? EffectiveFrom,
  DateOnly? EffectiveTo,
  string? Notes,
  DateTimeOffset CreatedAt,
  bool IsActive,
  string EffectiveStatus);

public sealed record ClientOrganizationHierarchyDto(
  Guid ClientId,
  string LegalName,
  string? TaxRegistrationNumber,
  string? EntityType,
  IReadOnlyList<ClientRelationshipDto> Parents,
  IReadOnlyList<ClientRelationshipDto> Subsidiaries,
  IReadOnlyList<ClientRelationshipDto> Affiliates);

public sealed record ClientRelationshipPageDto(
  IReadOnlyList<ClientRelationshipDto> Items,
  int Total,
  int Page,
  int PageSize);

public sealed record ClientOrganizationHierarchyPagesDto(
  Guid ClientId,
  string LegalName,
  string? TaxRegistrationNumber,
  string? EntityType,
  ClientRelationshipPageDto Parents,
  ClientRelationshipPageDto Subsidiaries,
  ClientRelationshipPageDto Affiliates);

public static partial class PracticeCrmService
{
  public static Task<CommandResult<ClientArchiveState>> SetClientArchivedAsync(
    IAuditSphereDbContext db, ActorContext actor, SetClientArchiveRequest request, CancellationToken ct = default)
    => SetClientArchivedAsync(db, actor, request, TimeProvider.System, ct);

  internal static async Task<CommandResult<ClientArchiveState>> SetClientArchivedAsync(
    IAuditSphereDbContext db, ActorContext actor, SetClientArchiveRequest request, TimeProvider clock, CancellationToken ct = default)
  {
    if (request.ClientId == Guid.Empty || request.ExpectedRevision < 0)
      return CommandResult<ClientArchiveState>.Fail("crm.invalid", "A client and non-negative archive revision are required.");

    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.ClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<ClientArchiveState>.Fail(auth.ErrorCode!, auth.Message!);

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<ClientArchiveState>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");

    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.ClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<ClientArchiveState>.Fail(auth.ErrorCode!, auth.Message!);

    var client = await db.PracticeClients.FromSql(
      $"SELECT * FROM practice_clients WHERE firm_id = {actor.FirmId} AND id = {request.ClientId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);
    if (client is null)
      return CommandResult<ClientArchiveState>.Fail(ErrorCodes.ScopeDenied, "Client unavailable.");

    var latest = await db.ClientLifecycleEvents.AsNoTracking().Where(e => e.FirmId == actor.FirmId && e.ClientId == request.ClientId)
      .OrderByDescending(e => e.Revision).Select(e => new { e.Revision, e.EventKind }).FirstOrDefaultAsync(ct);
    var revision = latest?.Revision ?? 0;
    if (revision != request.ExpectedRevision)
      return CommandResult<ClientArchiveState>.Fail(ErrorCodes.GenerationStale, "Client archive state changed; refresh the profile and retry.");

    var isArchived = latest?.EventKind == ClientLifecycleEventKinds.Archived;
    var lastArchivedAt = await db.ClientLifecycleEvents.AsNoTracking().Where(e => e.FirmId == actor.FirmId &&
        e.ClientId == request.ClientId && e.EventKind == ClientLifecycleEventKinds.Archived)
      .OrderByDescending(e => e.Revision).Select(e => (DateTimeOffset?)e.OccurredAt).FirstOrDefaultAsync(ct);
    if (isArchived == request.IsArchived)
    {
      await tx.CommitAsync(ct);
      return CommandResult<ClientArchiveState>.Ok(new(isArchived, lastArchivedAt, revision));
    }

    var nextRevision = checked(revision + 1);
    // PostgreSQL timestamptz retains microseconds; return the same instant that is persisted.
    var utcTicks = clock.GetUtcNow().UtcDateTime.Ticks;
    var occurredAt = new DateTimeOffset(utcTicks - utcTicks % 10, TimeSpan.Zero);
    db.ClientLifecycleEvents.Add(new ClientLifecycleEvent
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = request.ClientId, Revision = nextRevision,
      EventKind = request.IsArchived ? ClientLifecycleEventKinds.Archived : ClientLifecycleEventKinds.Restored,
      ActorUserId = actor.UserId, OccurredAt = occurredAt
    });
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<ClientArchiveState>.Ok(new(request.IsArchived,
      request.IsArchived ? occurredAt : lastArchivedAt, nextRevision));
  }

  public static async Task<CommandResult> UpdateClientProfileAsync(
    IAuditSphereDbContext db, ActorContext actor, UpdateClientProfileRequest request, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(request.LegalName))
      return CommandResult.Fail("crm.invalid", "Legal name is required.");

    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.ClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return auth;

    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");

    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.ClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return auth;

    var client = await db.PracticeClients.SingleOrDefaultAsync(x => x.Id == request.ClientId && x.FirmId == actor.FirmId, ct);
    if (client is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var safety = await db.ClientSafetyStates.FromSql(
      $"SELECT * FROM client_safety_states WHERE id = {client.Id} AND firm_id = {actor.FirmId} FOR UPDATE")
      .SingleOrDefaultAsync(ct);
    if (safety is null) return CommandResult.Fail(ErrorCodes.GateBlocked, "Client safety state is unavailable.");

    if (request.ExpectedGeneration.HasValue && safety.InputGeneration != request.ExpectedGeneration.Value)
      return CommandResult.Fail(ErrorCodes.GenerationStale, "Client record changed; reload current details.");

    client.LegalName = request.LegalName.Trim();
    client.CommercialName = TrimOrNull(request.CommercialName);
    client.RegistrationNumber = TrimOrNull(request.RegistrationNumber);
    client.TaxRegistrationNumber = TrimOrNull(request.TaxRegistrationNumber);
    client.EntityType = TrimOrNull(request.EntityType);
    client.Jurisdiction = TrimOrNull(request.Jurisdiction);
    client.RestrictedProfile = TrimOrNull(request.RestrictedProfile);
    safety.InputGeneration++;

    await db.SaveChangesAsync(ct);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult> UpdateClientContactAsync(
    IAuditSphereDbContext db, ActorContext actor, UpdateClientContactRequest request, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Role))
      return CommandResult.Fail("crm.invalid", "Full name, email and role are required.");
    if (!System.Net.Mail.MailAddress.TryCreate(request.Email.Trim(), out _))
      return CommandResult.Fail("crm.invalid", "Invalid email address format.");
    if (request.ValidFrom.HasValue && request.ValidTo.HasValue && request.ValidFrom.Value > request.ValidTo.Value)
      return CommandResult.Fail("crm.invalid", "Valid from must precede or equal valid to.");

    await using var tx = db.Database.CurrentTransaction is null
      ? await db.Database.BeginTransactionAsync(ct)
      : null;
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");

    var contact = await db.ClientContacts.SingleOrDefaultAsync(x => x.Id == request.ContactId && x.FirmId == actor.FirmId, ct);
    if (contact is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Contact not found.");

    var contactEntry = db.ClientContacts.Attach(contact);
    await contactEntry.ReloadAsync(ct);
    if (contactEntry.State == EntityState.Detached || contact.FirmId != actor.FirmId)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Contact not found.");

    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: contact.PracticeClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return auth;

    contact.FullName = request.FullName.Trim();
    contact.Email = request.Email.Trim().ToLowerInvariant();
    contact.Role = request.Role.Trim();
    contact.Phone = TrimOrNull(request.Phone);
    contact.Title = TrimOrNull(request.Title);
    contact.SignatoryAuthority = TrimOrNull(request.SignatoryAuthority);
    contact.ApprovedScope = TrimOrNull(request.ApprovedScope);
    contact.ValidFrom = request.ValidFrom;
    contact.ValidTo = request.ValidTo;
    contact.Primary = request.Primary;
    contact.IsActive = request.IsActive;

    await db.SaveChangesAsync(ct);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult<Guid>> CreateClientRelationshipAsync(
    IAuditSphereDbContext db, ActorContext actor, CreateClientRelationshipRequest request, CancellationToken ct = default)
  {
    if (request.PrimaryClientId == request.RelatedClientId)
      return CommandResult<Guid>.Fail("crm.invalid", "A client cannot form an organization relationship with itself.");

    var kind = request.RelationshipKind.Trim().ToUpperInvariant();
    if (!ClientRelationshipKinds.All.Contains(kind))
      return CommandResult<Guid>.Fail("crm.invalid", $"Relationship kind must be one of {string.Join(", ", ClientRelationshipKinds.All)}.");

    if (request.OwnershipPercentage is < 0 or > 100)
      return CommandResult<Guid>.Fail("crm.invalid", "Ownership percentage must be between 0 and 100.");

    if (request.EffectiveFrom.HasValue && request.EffectiveTo.HasValue && request.EffectiveFrom.Value > request.EffectiveTo.Value)
      return CommandResult<Guid>.Fail("crm.invalid", "Effective from must precede or equal effective to.");

    var authPrimary = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.PrimaryClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!authPrimary.Succeeded) return CommandResult<Guid>.Fail(authPrimary.ErrorCode!, authPrimary.Message!);

    var authRelated = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.RelatedClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!authRelated.Succeeded) return CommandResult<Guid>.Fail(authRelated.ErrorCode!, authRelated.Message!);

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");

    authPrimary = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.PrimaryClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!authPrimary.Succeeded) return CommandResult<Guid>.Fail(authPrimary.ErrorCode!, authPrimary.Message!);

    authRelated = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: request.RelatedClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!authRelated.Succeeded) return CommandResult<Guid>.Fail(authRelated.ErrorCode!, authRelated.Message!);

    var primaryClient = await db.PracticeClients.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.PrimaryClientId && x.FirmId == actor.FirmId, ct);
    var relatedClient = await db.PracticeClients.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.RelatedClientId && x.FirmId == actor.FirmId, ct);
    if (primaryClient is null || relatedClient is null)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Both entities must exist in the authorized firm scope.");

    // Check duplicate active relationship of same kind
    var duplicate = await db.ClientRelationships.AsNoTracking().AnyAsync(x =>
      x.FirmId == actor.FirmId &&
      x.PrimaryClientId == request.PrimaryClientId &&
      x.RelatedClientId == request.RelatedClientId &&
      x.RelationshipKind == kind &&
      x.RevokedAt == null, ct);
    if (duplicate)
      return CommandResult<Guid>.Fail("crm.duplicate", "An active relationship of this kind already exists between these entities.");

    // Ownership-tree cycle check for Parent/Subsidiary relationships
    if (kind is ClientRelationshipKinds.Parent or ClientRelationshipKinds.Subsidiary)
    {
      Guid parentId = kind == ClientRelationshipKinds.Parent ? request.PrimaryClientId : request.RelatedClientId;
      Guid childId = kind == ClientRelationshipKinds.Parent ? request.RelatedClientId : request.PrimaryClientId;

      // Traverse only descendants of the proposed child. UNION deduplicates nodes, so even a
      // pre-existing legacy cycle cannot make the recursive query run indefinitely.
      var createsCycle = await db.Database.SqlQuery<bool>($"""
        WITH RECURSIVE reachable_clients(client_id) AS (
          SELECT CASE
            WHEN relationship_kind = {ClientRelationshipKinds.Parent} THEN related_client_id
            ELSE primary_client_id
          END
          FROM client_relationships
          WHERE firm_id = {actor.FirmId}
            AND revoked_at IS NULL
            AND (
              (relationship_kind = {ClientRelationshipKinds.Parent} AND primary_client_id = {childId})
              OR (relationship_kind = {ClientRelationshipKinds.Subsidiary} AND related_client_id = {childId})
            )
          UNION
          SELECT CASE
            WHEN relationship.relationship_kind = {ClientRelationshipKinds.Parent} THEN relationship.related_client_id
            ELSE relationship.primary_client_id
          END
          FROM reachable_clients AS node
          JOIN client_relationships AS relationship
            ON relationship.firm_id = {actor.FirmId}
            AND relationship.revoked_at IS NULL
            AND (
              (relationship.relationship_kind = {ClientRelationshipKinds.Parent} AND relationship.primary_client_id = node.client_id)
              OR (relationship.relationship_kind = {ClientRelationshipKinds.Subsidiary} AND relationship.related_client_id = node.client_id)
            )
        )
        SELECT EXISTS (
          SELECT 1 FROM reachable_clients WHERE client_id = {parentId}
        ) AS "Value"
        """).SingleAsync(ct);

      // Adding parent -> child creates a cycle exactly when parent is already below child.
      if (createsCycle)
      {
        return CommandResult<Guid>.Fail("crm.relationship-cycle", "Adding this relationship creates an ownership-tree cycle.");
      }
    }

    var relationship = new ClientRelationship
    {
      Id = Guid.CreateVersion7(),
      FirmId = actor.FirmId,
      PrimaryClientId = request.PrimaryClientId,
      RelatedClientId = request.RelatedClientId,
      RelationshipKind = kind,
      OwnershipPercentage = request.OwnershipPercentage,
      EffectiveFrom = request.EffectiveFrom,
      EffectiveTo = request.EffectiveTo,
      Notes = TrimOrNull(request.Notes),
      CreatedByUserId = actor.UserId,
      CreatedAt = DateTimeOffset.UtcNow
    };

    db.ClientRelationships.Add(relationship);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(relationship.Id);
  }

  public static async Task<CommandResult> RevokeClientRelationshipAsync(
    IAuditSphereDbContext db, ActorContext actor, RevokeClientRelationshipRequest request, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(request.Reason))
      return CommandResult.Fail("crm.invalid", "A revocation reason is required.");

    var preflightRelationship = await db.ClientRelationships.AsNoTracking()
      .SingleOrDefaultAsync(x => x.Id == request.RelationshipId && x.FirmId == actor.FirmId &&
        (x.PrimaryClientId == request.ClientId || x.RelatedClientId == request.ClientId), ct);
    if (preflightRelationship is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Relationship not found.");

    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: preflightRelationship.PrimaryClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return auth;

    await using var tx = await db.Database.BeginTransactionAsync(ct);
    if (await LockFirmAsync(db, actor.FirmId, ct) is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Firm safety state is unavailable.");

    var rel = await db.ClientRelationships.SingleOrDefaultAsync(x => x.Id == request.RelationshipId && x.FirmId == actor.FirmId &&
      (x.PrimaryClientId == request.ClientId || x.RelatedClientId == request.ClientId), ct);
    if (rel is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Relationship not found.");

    var relEntry = db.ClientRelationships.Attach(rel);
    await relEntry.ReloadAsync(ct);
    if (relEntry.State == EntityState.Detached || rel.FirmId != actor.FirmId ||
        (rel.PrimaryClientId != request.ClientId && rel.RelatedClientId != request.ClientId))
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Relationship not found.");

    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, ClientId: rel.PrimaryClientId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
    if (!auth.Succeeded) return auth;

    if (rel.RevokedAt.HasValue)
    {
      await tx.CommitAsync(ct);
      return CommandResult.Ok();
    }

    rel.RevokedAt = DateTimeOffset.UtcNow;
    rel.RevokedByUserId = actor.UserId;
    rel.RevocationReason = request.Reason.Trim();

    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<CommandResult<ClientRelationshipCandidates>> GetClientRelationshipCandidatesAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, string? search, int page, int pageSize,
    CancellationToken ct = default)
  {
    if (page is < 0 or > 10000 || pageSize is not (10 or 25 or 50) || search?.Length > 100)
      return CommandResult<ClientRelationshipCandidates>.Fail("request.invalid", "Invalid relationship-candidate search or page.");

    var sourceAuthorization = new AuthorizationRequest(actor.FirmId, ClientId: clientId,
      RequiredRoles: CommercialRoles, InternalOnly: true);
    if (!(await AuthorizationDecision.AuthorizeAsync(db, actor, sourceAuthorization, ct)).Succeeded)
      return CommandResult<ClientRelationshipCandidates>.Fail(ErrorCodes.ScopeDenied, "Client unavailable.");

    var firmWideRequest = new AuthorizationRequest(actor.FirmId, RequiredRoles: CommercialRoles,
      InternalOnly: true, RequireFirmWide: true);
    var firmWide = await AuthorizationDecision.AuthorizeAsync(db, actor, firmWideRequest, ct);
    Guid[] authorizedClientIds = [];
    if (!firmWide.Succeeded)
    {
      var scopedClientIds = await db.RoleGrants.AsNoTracking()
        .Where(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId && x.RevokedAt == null &&
          (x.ExpiresAt == null || x.ExpiresAt > DateTimeOffset.UtcNow) && x.ClientId != null && x.EngagementId == null &&
          CommercialRoles.Contains(x.Role))
        .Select(x => x.ClientId!.Value).Distinct().ToListAsync(ct);
      var authorized = new List<Guid>(scopedClientIds.Count);
      foreach (var candidateId in scopedClientIds)
      {
        var candidateAuthorization = await AuthorizationDecision.AuthorizeAsync(db, actor,
          new AuthorizationRequest(actor.FirmId, ClientId: candidateId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
        if (candidateAuthorization.Succeeded) authorized.Add(candidateId);
      }
      authorizedClientIds = [.. authorized];
    }

    var query = db.PracticeClients.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.Id != clientId &&
      (firmWide.Succeeded || authorizedClientIds.Contains(x.Id)));
    if (!string.IsNullOrWhiteSpace(search))
    {
      var term = search.Trim().ToLowerInvariant();
      query = query.Where(x => x.LegalName.ToLower().Contains(term) ||
        (x.CommercialName != null && x.CommercialName.ToLower().Contains(term)));
    }

    var total = await query.CountAsync(ct);
    var items = await query.OrderBy(x => x.LegalName).ThenBy(x => x.Id)
      .Skip(page * pageSize).Take(pageSize)
      .Select(x => new ClientRelationshipCandidate(x.Id, x.LegalName)).ToListAsync(ct);

    // The total also depends on off-page choices, so recheck every scope used by this projection.
    if (!(await AuthorizationDecision.AuthorizeAsync(db, actor, sourceAuthorization, ct)).Succeeded ||
        (firmWide.Succeeded && !(await AuthorizationDecision.AuthorizeAsync(db, actor, firmWideRequest, ct)).Succeeded))
      return CommandResult<ClientRelationshipCandidates>.Fail(ErrorCodes.ScopeDenied, "Client unavailable.");
    if (!firmWide.Succeeded)
    {
      foreach (var candidateId in authorizedClientIds)
      {
        var current = await AuthorizationDecision.AuthorizeAsync(db, actor,
          new AuthorizationRequest(actor.FirmId, ClientId: candidateId, RequiredRoles: CommercialRoles, InternalOnly: true), ct);
        if (!current.Succeeded)
          return CommandResult<ClientRelationshipCandidates>.Fail(ErrorCodes.ScopeDenied, "Relationship choices changed. Refresh and try again.");
      }
    }

    return CommandResult<ClientRelationshipCandidates>.Ok(new(items, total, page, pageSize));
  }

  public static async Task<CommandResult<ClientOrganizationHierarchyDto>> GetClientHierarchyAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, CancellationToken ct = default)
  {
    var authorization = new AuthorizationRequest(actor.FirmId, ClientId: clientId,
      RequiredRoles: CommercialRoles, InternalOnly: true);
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, authorization, ct);
    if (!auth.Succeeded) return CommandResult<ClientOrganizationHierarchyDto>.Fail(auth.ErrorCode!, auth.Message!);

    var client = await db.PracticeClients.AsNoTracking().SingleOrDefaultAsync(x => x.Id == clientId && x.FirmId == actor.FirmId, ct);
    if (client is null) return CommandResult<ClientOrganizationHierarchyDto>.Fail(ErrorCodes.ScopeDenied, "Client not found.");

    var allRels = await db.ClientRelationships.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && (x.PrimaryClientId == clientId || x.RelatedClientId == clientId))
      .ToListAsync(ct);
    var asOfDate = DateOnly.FromDateTime(DateTime.UtcNow);

    // Counterpart nodes are separate client records with their own scope: the hierarchy may only
    // reveal relationship metadata for counterpart clients the actor can currently access. An
    // inaccessible counterpart is omitted entirely (no name, identifier or existence disclosure),
    // the consistent safe policy for restricted group nodes (STE-REM-03).
    var counterpartIds = allRels
      .Select(r => r.PrimaryClientId == clientId ? r.RelatedClientId : r.PrimaryClientId)
      .Distinct()
      .ToList();
    AuthorizationRequest CounterpartRequest(Guid counterpartId) => new(actor.FirmId,
      ClientId: counterpartId, RequiredRoles: CommercialRoles, InternalOnly: true);

    // Batch counterpart scope checks instead of issuing identity, client and grant queries per edge.
    var initialCounterpartSnapshot = await AuthorizationDecision.LoadBatchAuthorizationSnapshotAsync(
      db, actor, counterpartIds.Append(clientId), requestedEngagementIds: null, includeGrantTargets: false, ct);
    var initialAuthorizationAt = DateTimeOffset.UtcNow;
    auth = initialCounterpartSnapshot.Authorize(actor, authorization, initialAuthorizationAt);
    if (!auth.Succeeded) return CommandResult<ClientOrganizationHierarchyDto>.Fail(auth.ErrorCode!, auth.Message!);
    var authorizedCounterparts = counterpartIds
      .Where(counterpartId => initialCounterpartSnapshot.Authorize(actor,
        CounterpartRequest(counterpartId), initialAuthorizationAt).Succeeded)
      .ToHashSet();

    var clientIds = authorizedCounterparts.Append(clientId).Distinct().ToList();
    var names = await db.PracticeClients.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && clientIds.Contains(x.Id))
      .ToDictionaryAsync(x => x.Id, x => x.LegalName, ct);

    // Recheck the source and each visible counterpart after name resolution, still with a bounded
    // number of database reads. Revoked or expired counterpart access removes the node entirely.
    var currentCounterpartSnapshot = await AuthorizationDecision.LoadBatchAuthorizationSnapshotAsync(
      db, actor, authorizedCounterparts.Append(clientId), requestedEngagementIds: null, includeGrantTargets: false, ct);
    var currentAuthorizationAt = DateTimeOffset.UtcNow;
    auth = currentCounterpartSnapshot.Authorize(actor, authorization, currentAuthorizationAt);
    if (!auth.Succeeded) return CommandResult<ClientOrganizationHierarchyDto>.Fail(auth.ErrorCode!, auth.Message!);
    foreach (var counterpartId in authorizedCounterparts.ToArray())
    {
      var current = currentCounterpartSnapshot.Authorize(actor, CounterpartRequest(counterpartId), currentAuthorizationAt);
      if (!current.Succeeded) authorizedCounterparts.Remove(counterpartId);
    }

    var parents = new List<ClientRelationshipDto>();
    var subsidiaries = new List<ClientRelationshipDto>();
    var affiliates = new List<ClientRelationshipDto>();

    foreach (var r in allRels)
    {
      var counterpartId = r.PrimaryClientId == clientId ? r.RelatedClientId : r.PrimaryClientId;
      if (!authorizedCounterparts.Contains(counterpartId)) continue;

      var dto = new ClientRelationshipDto(
        r.Id,
        r.PrimaryClientId,
        names.GetValueOrDefault(r.PrimaryClientId, "Unknown"),
        r.RelatedClientId,
        names.GetValueOrDefault(r.RelatedClientId, "Unknown"),
        r.RelationshipKind,
        r.OwnershipPercentage,
        r.EffectiveFrom,
        r.EffectiveTo,
        r.Notes,
        r.CreatedAt,
        IsActive: r.RevokedAt == null,
        EffectiveStatus: RelationshipStatus(r, asOfDate));

      if (r.RelationshipKind == ClientRelationshipKinds.Affiliate)
      {
        affiliates.Add(dto);
      }
      else if (r.PrimaryClientId == clientId)
      {
        if (r.RelationshipKind == ClientRelationshipKinds.Parent) subsidiaries.Add(dto); // Client is parent of related => related is subsidiary
        else parents.Add(dto); // Client is subsidiary of related => related is parent
      }
      else // r.RelatedClientId == clientId
      {
        if (r.RelationshipKind == ClientRelationshipKinds.Parent) parents.Add(dto); // Related is parent of client
        else subsidiaries.Add(dto); // Related is subsidiary of client
      }
    }

    return CommandResult<ClientOrganizationHierarchyDto>.Ok(new(
      client.Id,
      client.LegalName,
      client.TaxRegistrationNumber,
      client.EntityType,
      parents,
      subsidiaries,
      affiliates));
  }

  public static async Task<CommandResult<ClientOrganizationHierarchyPagesDto>> GetClientHierarchyPagesAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, int parentsPage, int subsidiariesPage,
    int affiliatesPage, int pageSize, CancellationToken ct = default)
  {
    if (pageSize is not (10 or 25 or 50))
      return CommandResult<ClientOrganizationHierarchyPagesDto>.Fail("request.invalid", "Invalid organization hierarchy page.");
    var maximumPage = int.MaxValue / pageSize;
    if (parentsPage < 0 || parentsPage > maximumPage || subsidiariesPage < 0 || subsidiariesPage > maximumPage ||
        affiliatesPage < 0 || affiliatesPage > maximumPage)
      return CommandResult<ClientOrganizationHierarchyPagesDto>.Fail("request.invalid", "Invalid organization hierarchy page.");

    var request = new AuthorizationRequest(actor.FirmId, ClientId: clientId,
      RequiredRoles: CommercialRoles, InternalOnly: true);
    var initialSnapshot = await AuthorizationDecision.LoadBatchAuthorizationSnapshotAsync(
      db, actor, requestedClientIds: [clientId], requestedEngagementIds: null, includeGrantTargets: false, ct);
    var initialAt = DateTimeOffset.UtcNow;
    var auth = initialSnapshot.Authorize(actor, request, initialAt);
    if (!auth.Succeeded)
      return CommandResult<ClientOrganizationHierarchyPagesDto>.Fail(auth.ErrorCode!, auth.Message!);

    var client = await db.PracticeClients.AsNoTracking()
      .SingleOrDefaultAsync(x => x.Id == clientId && x.FirmId == actor.FirmId, ct);
    if (client is null)
      return CommandResult<ClientOrganizationHierarchyPagesDto>.Fail(ErrorCodes.ScopeDenied, "Client not found.");

    var asOfDate = DateOnly.FromDateTime(DateTime.UtcNow);
    var initialScope = initialSnapshot.CurrentClientGrantScope(actor, actor.FirmId, CommercialRoles, initialAt);
    var initialRelationships = CurrentAuthorizedHierarchyRelationships(db, actor.FirmId, clientId, initialScope);

    // Resolve only the requested page names before the fresh authorization read. This preserves
    // the existing two-snapshot boundary without loading the complete relationship history.
    await ResolveHierarchyPageNamesAsync(db, actor.FirmId, clientId, initialRelationships.Where(x =>
        x.RelationshipKind != ClientRelationshipKinds.Affiliate &&
        ((x.PrimaryClientId == clientId && x.RelationshipKind != ClientRelationshipKinds.Parent) ||
         (x.PrimaryClientId != clientId && x.RelationshipKind == ClientRelationshipKinds.Parent))),
      parentsPage, pageSize, ct);
    await ResolveHierarchyPageNamesAsync(db, actor.FirmId, clientId, initialRelationships.Where(x =>
        x.RelationshipKind != ClientRelationshipKinds.Affiliate &&
        ((x.PrimaryClientId == clientId && x.RelationshipKind == ClientRelationshipKinds.Parent) ||
         (x.PrimaryClientId != clientId && x.RelationshipKind != ClientRelationshipKinds.Parent))),
      subsidiariesPage, pageSize, ct);
    await ResolveHierarchyPageNamesAsync(db, actor.FirmId, clientId,
      initialRelationships.Where(x => x.RelationshipKind == ClientRelationshipKinds.Affiliate), affiliatesPage, pageSize, ct);

    var currentSnapshot = await AuthorizationDecision.LoadBatchAuthorizationSnapshotAsync(
      db, actor, requestedClientIds: [clientId], requestedEngagementIds: null, includeGrantTargets: false, ct);
    var currentAt = DateTimeOffset.UtcNow;
    auth = currentSnapshot.Authorize(actor, request, currentAt);
    if (!auth.Succeeded)
      return CommandResult<ClientOrganizationHierarchyPagesDto>.Fail(auth.ErrorCode!, auth.Message!);

    // The grant scope and relationship/client join keep filtering and complete authorized totals
    // in SQL. Only the requested rows are materialized; counterpart membership grants no file access.
    var currentScope = currentSnapshot.CurrentClientGrantScope(actor, actor.FirmId, CommercialRoles, currentAt);
    var currentRelationships = CurrentAuthorizedHierarchyRelationships(db, actor.FirmId, clientId, currentScope);
    var parents = await ProjectHierarchyPageAsync(db, actor.FirmId, currentRelationships.Where(x =>
        x.RelationshipKind != ClientRelationshipKinds.Affiliate &&
        ((x.PrimaryClientId == clientId && x.RelationshipKind != ClientRelationshipKinds.Parent) ||
         (x.PrimaryClientId != clientId && x.RelationshipKind == ClientRelationshipKinds.Parent))),
      clientId, client.LegalName, parentsPage, pageSize, asOfDate, ct);
    var subsidiaries = await ProjectHierarchyPageAsync(db, actor.FirmId, currentRelationships.Where(x =>
        x.RelationshipKind != ClientRelationshipKinds.Affiliate &&
        ((x.PrimaryClientId == clientId && x.RelationshipKind == ClientRelationshipKinds.Parent) ||
         (x.PrimaryClientId != clientId && x.RelationshipKind != ClientRelationshipKinds.Parent))),
      clientId, client.LegalName, subsidiariesPage, pageSize, asOfDate, ct);
    var affiliates = await ProjectHierarchyPageAsync(db, actor.FirmId,
      currentRelationships.Where(x => x.RelationshipKind == ClientRelationshipKinds.Affiliate),
      clientId, client.LegalName, affiliatesPage, pageSize, asOfDate, ct);

    return CommandResult<ClientOrganizationHierarchyPagesDto>.Ok(new(
      client.Id, client.LegalName, client.TaxRegistrationNumber, client.EntityType,
      parents, subsidiaries, affiliates));
  }

  private static IQueryable<ClientRelationship> CurrentAuthorizedHierarchyRelationships(
    IAuditSphereDbContext db, Guid firmId, Guid clientId, AuthorizationDecision.ClientGrantScope scope)
  {
    var includeFirmWideClients = scope.IncludesFirmWide;
    var authorizedClientIds = scope.ClientIds.ToArray();
    var candidates = db.ClientRelationships.AsNoTracking()
      .Where(x => x.FirmId == firmId)
      .Where(x => x.PrimaryClientId == clientId || x.RelatedClientId == clientId);
    if (!includeFirmWideClients)
      candidates = candidates.Where(x => authorizedClientIds.Contains(
        x.PrimaryClientId == clientId ? x.RelatedClientId : x.PrimaryClientId));

    return candidates;
  }

  private static async Task ResolveHierarchyPageNamesAsync(
    IAuditSphereDbContext db, Guid firmId, Guid clientId, IQueryable<ClientRelationship> relationships,
    int page, int size, CancellationToken ct)
  {
    var named = relationships.Join(db.PracticeClients.AsNoTracking().Where(x => x.FirmId == firmId),
      relationship => relationship.PrimaryClientId == clientId ? relationship.RelatedClientId : relationship.PrimaryClientId,
      counterpart => counterpart.Id,
      (relationship, counterpart) => new { Relationship = relationship, CounterpartName = counterpart.LegalName });
    _ = await named.OrderBy(x => x.Relationship.CreatedAt).ThenBy(x => x.Relationship.Id)
      .Skip(page * size).Take(size).Select(x => x.CounterpartName).ToListAsync(ct);
  }

  private static async Task<ClientRelationshipPageDto> ProjectHierarchyPageAsync(
    IAuditSphereDbContext db, Guid firmId, IQueryable<ClientRelationship> relationships, Guid clientId, string clientName,
    int page, int size, DateOnly asOfDate, CancellationToken ct)
  {
    var named = relationships.Join(db.PracticeClients.AsNoTracking().Where(x => x.FirmId == firmId),
      relationship => relationship.PrimaryClientId == clientId ? relationship.RelatedClientId : relationship.PrimaryClientId,
      counterpart => counterpart.Id,
      (relationship, counterpart) => new { Relationship = relationship, CounterpartName = counterpart.LegalName });
    var total = await named.CountAsync(ct);
    var rows = await named.OrderBy(x => x.Relationship.CreatedAt).ThenBy(x => x.Relationship.Id)
      .Skip(page * size).Take(size).ToListAsync(ct);
    var items = rows.Select(x =>
    {
      var relationship = x.Relationship;
      return new ClientRelationshipDto(
        relationship.Id,
        relationship.PrimaryClientId,
        relationship.PrimaryClientId == clientId ? clientName : x.CounterpartName,
        relationship.RelatedClientId,
        relationship.RelatedClientId == clientId ? clientName : x.CounterpartName,
        relationship.RelationshipKind,
        relationship.OwnershipPercentage,
        relationship.EffectiveFrom,
        relationship.EffectiveTo,
        relationship.Notes,
        relationship.CreatedAt,
        IsActive: relationship.RevokedAt == null,
        EffectiveStatus: RelationshipStatus(relationship, asOfDate));
    }).ToArray();
    return new(items, total, page, size);
  }

  private static string RelationshipStatus(ClientRelationship relationship, DateOnly asOfDate)
  {
    if (relationship.RevokedAt.HasValue) return "REVOKED";
    if (relationship.EffectiveFrom.HasValue && relationship.EffectiveFrom.Value > asOfDate) return "FUTURE";
    if (relationship.EffectiveTo.HasValue && relationship.EffectiveTo.Value < asOfDate) return "EXPIRED";
    return "ACTIVE";
  }

}
