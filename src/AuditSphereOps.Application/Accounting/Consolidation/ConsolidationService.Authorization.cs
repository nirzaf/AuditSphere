using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Accounting;

public static partial class ConsolidationService
{
  private static readonly string[] PreparerRoles = ["AccountingPreparer", "AccountingReviewer", "Manager", "Partner", "Administrator"];

  private static readonly string[] ReviewerRoles = ["AccountingReviewer", "Manager", "Partner", "Administrator"];

  private static async Task<CommandResult> FirmAuthAsync(
    IClientAccountingDbContext db, ActorContext actor, IReadOnlyList<string> roles, CancellationToken ct) =>
    await Application.Security.AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, RequiredRoles: roles.ToArray(), InternalOnly: true, RequireFirmWide: true), ct);

  private static async Task<CommandResult> GroupAuthAsync(
    IClientAccountingDbContext db, ActorContext actor, Guid groupId, IReadOnlyList<string> roles, CancellationToken ct)
    => await AuthorizationDecision.AuthorizeGroupAsync(db, actor, groupId, roles, ct);

  // Called inside the mutation transaction before group/scope locks. Role changes
  // take this row exclusively; current group authority is rechecked after the locks.
  private static async Task<bool> LockGroupAuthorityFenceAsync(
    IClientAccountingDbContext db, Guid firmId, CancellationToken ct) =>
    await db.FirmSafetyStates.FromSqlInterpolated(
      $"SELECT * FROM firm_safety_states WHERE id = {firmId} FOR SHARE")
      .AsNoTracking().SingleOrDefaultAsync(ct) is not null;

  private sealed record LockedGroupScope(ClientGroup Group, ConsolidationScopeVersion Scope);

  private static async Task<CommandResult<LockedGroupScope>> LockAuthorizedGroupScopeAsync(
    IClientAccountingDbContext db, ActorContext actor, Guid scopeVersionId,
    IReadOnlyList<string> roles, CancellationToken ct)
  {
    var groupId = await db.ConsolidationScopeVersions.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.Id == scopeVersionId)
      .Select(x => (Guid?)x.GroupId).SingleOrDefaultAsync(ct);
    if (groupId is null)
      return CommandResult<LockedGroupScope>.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var auth = await GroupAuthAsync(db, actor, groupId.Value, roles, ct);
    if (!auth.Succeeded)
      return CommandResult<LockedGroupScope>.Fail(auth.ErrorCode!, auth.Message!);
    if (!await LockGroupAuthorityFenceAsync(db, actor.FirmId, ct))
      return CommandResult<LockedGroupScope>.Fail(ErrorCodes.ScopeDenied, "The firm safety state is unavailable.");

    var group = await db.ClientGroups.FromSqlInterpolated($"""
      SELECT * FROM client_groups WHERE id = {groupId.Value} AND firm_id = {actor.FirmId} FOR UPDATE
      """).AsNoTracking().SingleOrDefaultAsync(ct);
    var scope = await db.ConsolidationScopeVersions.FromSqlInterpolated($"""
      SELECT * FROM consolidation_scope_versions
      WHERE id = {scopeVersionId} AND firm_id = {actor.FirmId} AND group_id = {groupId.Value} FOR UPDATE
      """).AsNoTracking().SingleOrDefaultAsync(ct);
    if (group is null || scope is null)
      return CommandResult<LockedGroupScope>.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    auth = await GroupAuthAsync(db, actor, group.Id, roles, ct);
    return auth.Succeeded
      ? CommandResult<LockedGroupScope>.Ok(new LockedGroupScope(group, scope))
      : CommandResult<LockedGroupScope>.Fail(auth.ErrorCode!, auth.Message!);
  }

  private static Task<bool> HasMethodOwnerAcceptanceAsync(
    IClientAccountingDbContext db, Guid firmId, Guid groupId, string method, CancellationToken ct) =>
    (from profile in db.AccountingCapabilityProfiles.AsNoTracking()
     join acceptance in db.AccountingCapabilityAcceptances.AsNoTracking()
       on new { profile.FirmId, CapabilityProfileId = profile.Id }
       equals new { acceptance.FirmId, acceptance.CapabilityProfileId }
     where profile.FirmId == firmId && profile.GroupId == groupId &&
       profile.ServiceKind == "GROUP_REPORTING" && profile.Status != AccountingWorkflowStates.Retired &&
       profile.ConsolidationMethod == method.Trim().ToUpperInvariant() &&
       acceptance.Stage == AccountingCapabilityAcceptanceStages.MethodOwnerApproval &&
     acceptance.Status == AccountingWorkflowStates.Approved
     select acceptance.Id).AnyAsync(ct);
}
