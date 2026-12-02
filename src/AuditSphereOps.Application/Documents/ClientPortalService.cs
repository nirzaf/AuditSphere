using System.Data.Common;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Documents;

public sealed record FirstSignInStatus(bool Completed, string IdentityPath, bool CanComplete, string Message);
public sealed record PbcDelegationRow(Guid Id, Guid DelegateUserId, string DelegateName, DateTimeOffset CreatedAt);
public sealed record PbcDelegateCandidate(Guid UserId, string Name);
public sealed record ClientPortalIntentView(string State, string RecipientEmail, DateTimeOffset UpdatedAt, bool ContactHasClientAccess);

/// <summary>
/// Client portal onboarding rules. The first-sign-in requirement is derived from directory evidence for the identity
/// path and gates uploads; delegation is limited to the request's owner who is the client's primary contact, to
/// client-only users already holding a grant for that exact scope, and is checked on every command so revocation is
/// immediate.
/// </summary>
public static class ClientPortalService
{
  public const string TermsVersion = "PORTAL-SECURITY-2026-1";

  // Existing clients without a conversion intent retain their earlier onboarding contract.
  // This gate does not authorize an identity: callers first verify its current RoleGrant and scope.
  internal static async Task<bool> CommercialOnboardingClearedAsync(IAuditSphereDbContext db, Guid firmId, Guid clientId, Guid? engagementId, CancellationToken ct)
  {
    var intent = await db.ClientPortalIntents.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == firmId && x.PracticeClientId == clientId, ct);
    if (intent is null) return true;
    var target = engagementId ?? intent.ActivatedEngagementId;
    if (target is null || intent.ActivatedEngagementId != target) return false;
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == firmId && x.PracticeClientId == clientId && x.Id == target, ct);
    if (engagement is null ||
        !await db.EngagementActivations.AsNoTracking().AnyAsync(x => x.FirmId == firmId &&
          x.PracticeClientId == clientId && x.EngagementId == target, ct)) return false;

    var commercial = await DualKeyEvidence.CurrentCommercialKeyAsync(db, firmId, engagement, ct);
    if (commercial is null || commercial.ProposalId != intent.SourceProposalId) return false;
    var risk = await EngagementRiskEvidence.LatestAsync(db, firmId, engagement, ct);
    if (risk is not { Decision: "Accepted", DecidedByUserId: not null, DecidedAt: not null } ||
        !string.IsNullOrWhiteSpace(risk.Conditions) ||
        risk.Generation != await DualKeyEvidence.InputGenerationAsync(db, firmId, clientId, ct)) return false;

    // The issued letter remains immutable historical evidence of this exact accepted offer.
    // Current professional risk is reviewed separately above after accounting inputs change.
    var letters = await db.CommercialDocuments.AsNoTracking().Where(x => x.FirmId == firmId &&
      x.ProposalId == commercial.ProposalId && x.QuotationVersionId == commercial.QuotationVersionId &&
      x.Kind == CommercialDocumentKinds.EngagementLetter).Take(2).ToListAsync(ct);
    if (letters is not [var letter] || letter.AcceptanceDecisionId is null || letter.Bytes.Length == 0 ||
        Hashing.Sha256Hex(letter.Bytes) != letter.Sha256Hex) return false;
    if (letter.SignatureSpecimenId is null || letter.FirmSealSpecimenId is null || letter.CommercialAcceptedAt is null ||
        !await db.SignatureSpecimens.AsNoTracking().AnyAsync(x => x.Id == letter.SignatureSpecimenId &&
          x.FirmId == firmId && x.UserId == letter.CreatedByUserId, ct) ||
        !await db.FirmSealSpecimens.AsNoTracking().AnyAsync(x => x.Id == letter.FirmSealSpecimenId && x.FirmId == firmId, ct) ||
        !await db.Proposals.AsNoTracking().AnyAsync(x => x.Id == commercial.ProposalId && x.FirmId == firmId &&
          x.ResponseAt == letter.CommercialAcceptedAt, ct)) return false;
    var originalRisk = await db.AcceptanceDecisions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == letter.AcceptanceDecisionId && x.FirmId == firmId && x.PracticeClientId == clientId &&
      x.ServiceRoute == engagement.ServiceRoute && (x.EngagementId == null || x.EngagementId == target), ct);
    if (originalRisk is not { Decision: "Accepted", DecidedByUserId: not null, DecidedAt: not null } ||
        originalRisk.DecidedAt > letter.CreatedAt || !string.IsNullOrWhiteSpace(originalRisk.Conditions)) return false;
    return await FeeAgreementService.AdvanceCurrentlyPaidAsync(db, firmId, commercial.FeeAgreementId, ct);
  }

  internal static async Task RefreshCommercialIntentAsync(IAuditSphereDbContext db, Guid firmId, Guid clientId, CancellationToken ct)
  {
    var intent = await db.ClientPortalIntents.SingleOrDefaultAsync(x => x.FirmId == firmId && x.PracticeClientId == clientId, ct);
    if (intent is not null && intent.State == ClientPortalIntentStates.AwaitingAcceptance &&
        await CommercialOnboardingClearedAsync(db, firmId, clientId, intent.ActivatedEngagementId, ct))
    {
      intent.State = ClientPortalIntentStates.ReadyToInvite;
      intent.UpdatedAt = DateTimeOffset.UtcNow;
      await db.SaveChangesAsync(ct);
    }
  }

  public static async Task<IReadOnlyList<Guid>> AuthorizedPortalGrantIdsAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct = default)
  {
    var now = DateTimeOffset.UtcNow;
    var grants = await db.RoleGrants.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId && x.Role == "ClientUser" &&
      x.ClientId != null && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now)).Take(500).ToListAsync(ct);
    var ids = new List<Guid>();
    foreach (var grant in grants)
      if ((await AuthorizationDecision.AuthorizeAsync(db, actor, new(actor.FirmId, grant.ClientId, grant.EngagementId, ["ClientUser"]), ct)).Succeeded) ids.Add(grant.Id);
    return ids;
  }

  public static async Task<IReadOnlyList<Guid>> AuthorizedPortalClientIdsAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct = default)
  {
    var now = DateTimeOffset.UtcNow;
    var grants = await db.RoleGrants.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId && x.Role == "ClientUser" &&
      x.ClientId != null && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now)).Take(500).ToListAsync(ct);
    var ids = new List<Guid>();
    foreach (var grant in grants)
      if ((await AuthorizationDecision.AuthorizeAsync(db, actor, new(actor.FirmId, grant.ClientId, grant.EngagementId, ["ClientUser"]), ct)).Succeeded)
        if (!ids.Contains(grant.ClientId!.Value)) ids.Add(grant.ClientId.Value);
    return ids;
  }

  public static async Task<IReadOnlyList<Guid>> AuthorizedPortalEngagementIdsAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct = default)
  {
    var now = DateTimeOffset.UtcNow;
    var grants = db.RoleGrants.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId && x.Role == "ClientUser" &&
      x.ClientId != null && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now));
    var candidates = await db.Engagements.AsNoTracking().Where(e => e.FirmId == actor.FirmId && grants.Any(g => g.ClientId == e.PracticeClientId &&
      (g.EngagementId == null || g.EngagementId == e.Id))).OrderBy(e => e.Id).Take(500).Select(e => e.Id).ToListAsync(ct);
    var ids = new List<Guid>();
    foreach (var id in candidates)
      if ((await AuthorizationDecision.AuthorizeAsync(db, actor, new(actor.FirmId, EngagementId: id, RequiredRoles: ["ClientUser"]), ct)).Succeeded) ids.Add(id);
    return ids;
  }

  public static async Task<bool> HasPendingCommercialOnboardingAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct = default)
  {
    var now = DateTimeOffset.UtcNow;
    var grants = await db.RoleGrants.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId && x.Role == "ClientUser" && x.ClientId != null &&
      x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now)).Take(500).ToListAsync(ct);
    foreach (var grant in grants)
      if ((await AuthorizationDecision.AuthorizeAsync(db, actor, new(actor.FirmId, grant.ClientId, grant.EngagementId, ["ClientUser"]), ct)).ErrorCode == ErrorCodes.GateBlocked) return true;
    return false;
  }

  public static async Task<FirstSignInStatus> GetFirstSignInStatusAsync(
    IAuditSphereDbContext db, ActorContext actor, CancellationToken ct = default)
  {
    var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == actor.UserId && x.FirmId == actor.FirmId, ct);
    if (user is null) return new(false, ClientIdentityPaths.Unobserved, false, "The identity is unavailable.");
    var (path, observedAt) = await DeriveIdentityPathAsync(db, user, ct);
    if (await db.ClientPortalFirstSignIns.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId, ct))
      return new(true, path, false, "First sign-in is complete.");
    return path switch
    {
      ClientIdentityPaths.ProvisionedMember when observedAt is null => new(false, path, false,
        "This account was created with a temporary password. Sign in through Microsoft and change it; uploads open after that sign-in is observed."),
      ClientIdentityPaths.ProvisionedMember => new(false, path, true,
        "Microsoft required a new password at your first sign-in. Confirm the portal security terms to open uploads."),
      ClientIdentityPaths.ExternalIdentity => new(false, path, true,
        "Your organisation manages your password and multi-factor sign-in. Confirm the portal security terms to open uploads."),
      _ => new(false, path, true, "No directory record exists for this identity. Confirm the portal security terms to open uploads.")
    };
  }

  public static async Task<CommandResult> CompleteFirstSignInAsync(
    IAuditSphereDbContext db, ActorContext actor, bool acknowledged, CancellationToken ct = default)
  {
    if (!acknowledged)
      return CommandResult.Fail("portal.first-sign-in.acknowledgement", "Confirm the portal security terms first.");
    if (!await HoldsClientGrantAsync(db, actor, ct))
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var status = await GetFirstSignInStatusAsync(db, actor, ct);
    if (status.Completed) return CommandResult.Ok();
    if (!status.CanComplete) return CommandResult.Fail("portal.first-sign-in.pending", status.Message);
    var user = await db.Users.AsNoTracking().SingleAsync(x => x.Id == actor.UserId && x.FirmId == actor.FirmId, ct);
    var (path, observedAt) = await DeriveIdentityPathAsync(db, user, ct);
    db.ClientPortalFirstSignIns.Add(new ClientPortalFirstSignIn
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, UserId = actor.UserId, IdentityPath = path,
      SignInObservedAt = observedAt, TermsVersion = TermsVersion, CompletedAt = DateTimeOffset.UtcNow
    });
    try { await db.SaveChangesAsync(ct); }
    catch (DbUpdateException ex) when (IsFirstSignInDuplicate(ex, actor))
    {
      // A unique-index conflict can only be treated as an idempotent race after proving this exact user's row exists.
      return await db.ClientPortalFirstSignIns.AsNoTracking()
        .AnyAsync(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId, ct)
        ? CommandResult.Ok()
        : CommandResult.Fail("portal.first-sign-in.persistence", "The first-sign-in acknowledgement could not be confirmed. Try again.");
    }
    return CommandResult.Ok();
  }

  private static bool IsFirstSignInDuplicate(DbUpdateException exception, ActorContext actor)
  {
    if (exception.GetBaseException() is not DbException cause ||
        cause.GetType().FullName != "Npgsql.PostgresException") return false;
    var providerError = cause.GetType();
    if (providerError.GetProperty("SqlState")?.GetValue(cause) is not "23505" ||
        providerError.GetProperty("ConstraintName")?.GetValue(cause) is not string constraint ||
        constraint != "IX_client_portal_first_sign_ins_firm_id_user_id") return false;
    return exception.Entries.Any(entry => entry.Entity is ClientPortalFirstSignIn signIn &&
      signIn.FirmId == actor.FirmId && signIn.UserId == actor.UserId);
  }

  /// <summary>Requires completion of the client portal's first-sign-in gate before a client mutation.</summary>
  public static async Task<CommandResult> RequireFirstSignInAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct) =>
    await db.ClientPortalFirstSignIns.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId, ct)
      ? CommandResult.Ok()
      : CommandResult.Fail("portal.first-sign-in.required", "Complete your first portal sign-in before making client portal changes.");

  /// <summary>Shared client write gate: current access, first sign-in, active engagement, and the existing final-release/freeze window.</summary>
  public static async Task<CommandResult> RequireUploadWindowAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == engagementId, ct);
    if (engagement is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new(actor.FirmId, engagement.PracticeClientId, engagementId, ["ClientUser"]), ct);
    if (!auth.Succeeded) return auth;
    var firstSignIn = await RequireFirstSignInAsync(db, actor, ct);
    if (!firstSignIn.Succeeded) return firstSignIn;
    if (!string.Equals(engagement.Status, "Active", StringComparison.OrdinalIgnoreCase))
      return CommandResult.Fail("pbc.engagement-inactive", "Client portal changes are available only for active engagements.");
    var released = await db.EngagementFileFreezes.AnyAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.State == "FROZEN", ct) ||
      await db.CommercialDeliverableBundles.AnyAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct);
    return released ? CommandResult.Fail(ErrorCodes.ProtectedState, "Client uploads are frozen after final release. You can still download your released documents.") : CommandResult.Ok();
  }

  /// <summary>Owner of the request, or holder of an unrevoked delegation for it.</summary>
  public static async Task<bool> IsRequestParticipantAsync(IAuditSphereDbContext db, ActorContext actor, PbcRequest request, CancellationToken ct) =>
    actor.UserId == request.ClientOwnerUserId ||
    await db.PbcRequestDelegations.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId && x.PbcRequestId == request.Id &&
      x.DelegateUserId == actor.UserId && x.RevokedAt == null, ct);

  /// <summary>Requests the client identity owns or was delegated; callers still apply the grant scope.</summary>
  public static IQueryable<PbcRequest> ParticipantRequests(IAuditSphereDbContext db, ActorContext actor) =>
    db.PbcRequests.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.State != PbcStates.Draft &&
      (x.ClientOwnerUserId == actor.UserId || db.PbcRequestDelegations.Any(d => d.FirmId == actor.FirmId &&
        d.PbcRequestId == x.Id && d.DelegateUserId == actor.UserId && d.RevokedAt == null)));

  public static async Task<bool> IsPrimaryContactAsync(IAuditSphereDbContext db, ActorContext actor, Guid clientId, CancellationToken ct = default)
  {
    var email = await db.Users.AsNoTracking().Where(x => x.Id == actor.UserId && x.FirmId == actor.FirmId && x.UserKind == "Client" && !x.Disabled)
      .Select(x => x.Email).SingleOrDefaultAsync(ct);
    if (string.IsNullOrWhiteSpace(email)) return false;
    var upper = email.ToUpperInvariant();
    var now = DateTimeOffset.UtcNow;
    return await db.ClientContacts.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId && x.PracticeClientId == clientId && x.Primary &&
      x.Email.ToUpper() == upper && (x.ValidFrom == null || x.ValidFrom <= now) && (x.ValidTo == null || x.ValidTo >= now), ct);
  }

  public static async Task<CommandResult<Guid>> DelegateRequestAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid requestId, Guid delegateUserId, CancellationToken ct = default)
  {
    var request = await db.PbcRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestId && x.FirmId == actor.FirmId, ct);
    if (request is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeDelegatorAsync(db, actor, request, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (request.State is PbcStates.Accepted or PbcStates.Closed)
      return CommandResult<Guid>.Fail("pbc.delegation.state", "A closed request cannot be delegated.");
    if (!(await DelegateCandidatesAsync(db, actor, request, ct)).Any(x => x.UserId == delegateUserId))
      return CommandResult<Guid>.Fail("pbc.delegation.ineligible",
        "Only another client user with access to this exact engagement, and no firm role, can receive a delegation.");
    var existing = await db.PbcRequestDelegations.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId &&
      x.PbcRequestId == requestId && x.DelegateUserId == delegateUserId && x.RevokedAt == null, ct);
    if (existing is not null) return CommandResult<Guid>.Ok(existing.Id);
    var delegation = new PbcRequestDelegation
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = request.ClientId, EngagementId = request.EngagementId,
      PbcRequestId = requestId, DelegatorUserId = actor.UserId, DelegateUserId = delegateUserId, CreatedAt = DateTimeOffset.UtcNow
    };
    db.PbcRequestDelegations.Add(delegation);
    await db.SaveChangesAsync(ct);
    return CommandResult<Guid>.Ok(delegation.Id);
  }

  public static async Task<CommandResult> RevokeDelegationAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid delegationId, CancellationToken ct = default)
  {
    var snapshot = await db.PbcRequestDelegations.AsNoTracking().SingleOrDefaultAsync(x =>
      x.Id == delegationId && x.FirmId == actor.FirmId, ct);
    if (snapshot is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (await db.FirmSafetyStates.FromSqlInterpolated($"SELECT * FROM firm_safety_states WHERE id = {actor.FirmId} FOR UPDATE")
        .AsNoTracking().SingleOrDefaultAsync(ct) is null ||
        await db.ClientSafetyStates.FromSqlInterpolated($"SELECT * FROM client_safety_states WHERE id = {snapshot.ClientId} AND firm_id = {actor.FirmId} FOR UPDATE")
          .AsNoTracking().SingleOrDefaultAsync(ct) is null)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var delegation = await db.PbcRequestDelegations.FromSqlInterpolated($"""
      SELECT * FROM pbc_request_delegations WHERE firm_id = {actor.FirmId} AND id = {delegationId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (delegation is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    // A tracking query can return a snapshot from an earlier command; reload it only after locking the row.
    await db.PbcRequestDelegations.Attach(delegation).ReloadAsync(ct);
    if (delegation.ClientId != snapshot.ClientId ||
        delegation.EngagementId != snapshot.EngagementId || delegation.PbcRequestId != snapshot.PbcRequestId)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var request = await db.PbcRequests.FromSqlInterpolated($"""
      SELECT * FROM pbc_requests WHERE firm_id = {actor.FirmId} AND id = {delegation.PbcRequestId} FOR UPDATE
      """).AsNoTracking().SingleOrDefaultAsync(ct);
    if (request is null || request.ClientId != delegation.ClientId || request.EngagementId != delegation.EngagementId)
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var auth = await AuthorizeDelegatorAsync(db, actor, request, ct);
    if (!auth.Succeeded) return auth;
    if (delegation.RevokedAt is not null)
    {
      if (tx is not null) await tx.CommitAsync(ct);
      return CommandResult.Ok();
    }
    delegation.RevokedAt = DateTimeOffset.UtcNow;
    delegation.RevokedByUserId = actor.UserId;
    await db.SaveChangesAsync(ct);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static async Task<List<PbcDelegationRow>> DelegationsAsync(
    IAuditSphereDbContext db, ActorContext actor, PbcRequest request, CancellationToken ct = default)
  {
    if (!(await AuthorizeDelegatorAsync(db, actor, request, ct)).Succeeded) return [];
    var rows = await db.PbcRequestDelegations.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.ClientId == request.ClientId && x.EngagementId == request.EngagementId &&
        x.PbcRequestId == request.Id && x.RevokedAt == null)
      .OrderBy(x => x.CreatedAt).ToListAsync(ct);
    var ids = rows.Select(x => x.DelegateUserId).ToArray();
    var names = await db.Users.AsNoTracking().Where(x => x.FirmId == actor.FirmId && ids.Contains(x.Id))
      .ToDictionaryAsync(x => x.Id, x => string.IsNullOrWhiteSpace(x.DisplayName) ? x.Email : x.DisplayName, ct);
    return rows.Select(x => new PbcDelegationRow(x.Id, x.DelegateUserId, names.GetValueOrDefault(x.DelegateUserId, "User"), x.CreatedAt)).ToList();
  }

  /// <summary>Client-only users of the same client with a grant covering the request's engagement.</summary>
  public static async Task<List<PbcDelegateCandidate>> DelegateCandidatesAsync(
    IAuditSphereDbContext db, ActorContext actor, PbcRequest request, CancellationToken ct = default)
  {
    if (!(await AuthorizeDelegatorAsync(db, actor, request, ct)).Succeeded) return [];
    return await ScopedClientUsers(db, actor.FirmId, request.ClientId, request.EngagementId, DateTimeOffset.UtcNow)
      .Where(u => u.Id != actor.UserId)
      .OrderBy(u => u.DisplayName)
      .Select(u => new PbcDelegateCandidate(u.Id, u.DisplayName == "" ? u.Email : u.DisplayName))
      .ToListAsync(ct);
  }

  internal static IQueryable<AppUser> ScopedClientUsers(IAuditSphereDbContext db, Guid firmId, Guid clientId,
    Guid engagementId, DateTimeOffset now)
  {
    var grants = db.RoleGrants.AsNoTracking().Where(g => g.FirmId == firmId && g.RevokedAt == null &&
      (g.ExpiresAt == null || g.ExpiresAt > now));
    return db.Users.AsNoTracking().Where(u => u.FirmId == firmId && u.UserKind == "Client" && !u.Disabled &&
      grants.Any(g => g.UserId == u.Id && g.Role == "ClientUser" && g.ClientId == clientId &&
        (g.EngagementId == null || g.EngagementId == engagementId)) &&
      !grants.Any(g => g.UserId == u.Id && g.Role != "ClientUser"));
  }

  public static async Task<ClientPortalIntentView?> GetIntentAsync(IAuditSphereDbContext db, Guid firmId, Guid clientId, CancellationToken ct = default)
  {
    var intent = await db.ClientPortalIntents.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == firmId && x.PracticeClientId == clientId, ct);
    if (intent is null) return null;
    var upper = intent.RecipientEmail.ToUpperInvariant();
    var now = DateTimeOffset.UtcNow;
    var hasAccess = await db.Users.AsNoTracking().AnyAsync(u => u.FirmId == firmId && u.Email.ToUpper() == upper &&
      !u.Disabled && u.UserKind == "Client" &&
      db.RoleGrants.Any(g => g.FirmId == firmId && g.UserId == u.Id && g.Role == "ClientUser" &&
        g.ClientId == clientId && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now)), ct);
    var cleared = await CommercialOnboardingClearedAsync(db, firmId, clientId, intent.ActivatedEngagementId, ct);
    return new(!cleared ? ClientPortalIntentStates.AwaitingAcceptance : hasAccess ? ClientPortalIntentStates.Invited : ClientPortalIntentStates.ReadyToInvite,
      intent.RecipientEmail, intent.UpdatedAt, cleared && hasAccess);
  }

  private static async Task<CommandResult> AuthorizeDelegatorAsync(IAuditSphereDbContext db, ActorContext actor, PbcRequest request, CancellationToken ct)
  {
    if (actor.UserId != request.ClientOwnerUserId || !await IsPrimaryContactAsync(db, actor, request.ClientId, ct))
      return CommandResult.Fail(ErrorCodes.ScopeDenied, "Only the client's primary contact who owns this request can delegate it.");
    return await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, request.ClientId, request.EngagementId, ["ClientUser"]), ct);
  }

  private static async Task<bool> HoldsClientGrantAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct)
  {
    var now = DateTimeOffset.UtcNow;
    return await db.RoleGrants.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId &&
      x.Role == "ClientUser" && x.ClientId != null && x.RevokedAt == null && (x.ExpiresAt == null || x.ExpiresAt > now), ct)
      && await db.Users.AsNoTracking().AnyAsync(u => u.FirmId == actor.FirmId && u.Id == actor.UserId &&
        !u.Disabled && u.UserKind == "Client" && u.SessionEpoch == actor.SessionEpoch, ct);
  }

  private static async Task<(string Path, DateTimeOffset? ObservedAt)> DeriveIdentityPathAsync(IAuditSphereDbContext db, AppUser user, CancellationToken ct)
  {
    var observation = await db.DirectoryUserObservations.AsNoTracking()
      .Where(x => x.FirmId == user.FirmId && x.ObjectId == user.Subject && x.Source.StartsWith("GRAPH_"))
      .OrderByDescending(x => x.ObservedAt).FirstOrDefaultAsync(ct);
    if (observation is null) return (ClientIdentityPaths.Unobserved, null);
    if (observation.Source == "GRAPH_PROVISIONED")
      return (ClientIdentityPaths.ProvisionedMember,
        user.LastSignInAt is { } signIn && signIn > observation.ObservedAt ? signIn : null);
    return (ClientIdentityPaths.ExternalIdentity, null);
  }
}
