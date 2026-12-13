using System.Globalization;
using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record CreateUnlistedServiceRouteRequest(Guid RequestId, Guid LeadId, string RequestedServiceName,
  string ServiceSummary, string ProspectiveLegalName, string? ProspectiveRegistrationNumber,
  string? ProspectiveJurisdiction, string EntityScope, string PeriodStart, string PeriodEnd);
public sealed record DecideUnlistedServiceRouteRequest(Guid RequestId, Guid ServiceRouteRequestId,
  string Decision, string Rationale);

/// <summary>Firm-scoped intake and independent Partner review for service requests outside the supported catalogue.</summary>
public static class UnlistedServiceRouteRequestService
{
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
  private static readonly string[] CommercialRoles = ["Administrator", "Partner", "Manager", "RelationshipManager"];
  private static readonly string[] PartnerRoles = ["Partner"];

  private static AuthorizationRequest FirmAuthority(ActorContext actor, string[] roles) =>
    new(actor.FirmId, RequiredRoles: roles, InternalOnly: true, RequireFirmWide: true);

  private static async Task<bool> LockFirmWriteAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct) =>
    await db.FirmSafetyStates.FromSql($"SELECT * FROM firm_safety_states WHERE id = {actor.FirmId} FOR UPDATE")
      .AsNoTracking().SingleOrDefaultAsync(ct) is not null;

  private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
  private static bool ValidText(string? value, int maximum) => value is { Length: > 0 } && value.Length <= maximum &&
    !value.Any(char.IsControl);

  private static bool PeriodValid(string start, string end) =>
    DateOnly.TryParseExact(start, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) &&
    DateOnly.TryParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to) && from <= to;

  private static bool IsSupportedServiceName(string name) => EngagementLetterTemplates.All.Any(route =>
    string.Equals(route.ServiceRoute, name, StringComparison.OrdinalIgnoreCase) ||
    string.Equals(route.Id, name, StringComparison.OrdinalIgnoreCase) ||
    string.Equals(route.Heading, name, StringComparison.OrdinalIgnoreCase));

  public static async Task<CommandResult<Guid>> CreateAsync(IAuditSphereDbContext db, ActorContext actor,
    CreateUnlistedServiceRouteRequest? request, CancellationToken ct = default)
  {
    var serviceName = Clean(request?.RequestedServiceName);
    var summary = Clean(request?.ServiceSummary);
    var legalName = Clean(request?.ProspectiveLegalName);
    var registration = Clean(request?.ProspectiveRegistrationNumber);
    var jurisdiction = Clean(request?.ProspectiveJurisdiction);
    var scope = Clean(request?.EntityScope);
    var start = Clean(request?.PeriodStart);
    var end = Clean(request?.PeriodEnd);
    if (request is null || request.RequestId == Guid.Empty || request.LeadId == Guid.Empty ||
        !ValidText(serviceName, 100) || IsSupportedServiceName(serviceName!) || !ValidText(summary, 4000) ||
        !ValidText(legalName, 300) || registration?.Length > 64 || jurisdiction?.Length > 100 ||
        !ValidText(scope, 10_000) || !ValidText(start, 10) || !ValidText(end, 10) || !PeriodValid(start!, end!))
      return CommandResult<Guid>.Fail("crm.service-request-invalid",
        "Enter a new service name, brief service description, prospective client identity, entity scope and valid reporting period.");

    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, CommercialRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, "Service request unavailable.");
    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (!await LockFirmWriteAsync(db, actor, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Service request unavailable.");
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, CommercialRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, "Service request unavailable.");

    var requestHash = Hashing.Sha256Hex(JsonSerializer.Serialize(new
    {
      actor.FirmId, actor.UserId, actor.SessionEpoch, request.RequestId, request.LeadId,
      RequestedServiceName = serviceName, ServiceSummary = summary, ProspectiveLegalName = legalName,
      ProspectiveRegistrationNumber = registration, ProspectiveJurisdiction = jurisdiction,
      EntityScope = scope, PeriodStart = start, PeriodEnd = end
    }, Json));
    var prior = await db.UnlistedServiceRouteRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.RequestId == request.RequestId, ct);
    if (prior is not null)
      return prior.SubmittedByUserId == actor.UserId && prior.RequestSha256 == requestHash
        ? CommandResult<Guid>.Ok(prior.Id)
        : CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "This request identity is already bound to another service request.");

    var lead = await db.Leads.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.Id == request.LeadId && x.Status == CrmStates.LeadQualified, ct);
    if (lead is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Qualified lead unavailable.");
    var row = new UnlistedServiceRouteRequest
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, LeadId = request.LeadId,
      RequestId = request.RequestId, RequestSha256 = requestHash, RequestedServiceName = serviceName!,
      ServiceSummary = summary!, ProspectiveLegalName = legalName!, ProspectiveRegistrationNumber = registration,
      ProspectiveJurisdiction = jurisdiction, EntityScope = scope!, PeriodStart = start!, PeriodEnd = end!,
      SubmittedByUserId = actor.UserId, SubmittedAt = DateTimeOffset.UtcNow
    };
    db.UnlistedServiceRouteRequests.Add(row);
    await db.SaveChangesAsync(ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, CommercialRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, "Service request unavailable.");
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(row.Id);
  }

  public static async Task<CommandResult<Guid>> DecideAsync(IAuditSphereDbContext db, ActorContext actor,
    DecideUnlistedServiceRouteRequest? request, CancellationToken ct = default)
  {
    var decision = request?.Decision?.Trim().ToUpperInvariant();
    var rationale = Clean(request?.Rationale);
    if (request is null || request.RequestId == Guid.Empty || request.ServiceRouteRequestId == Guid.Empty ||
        decision is not ("APPROVE_FOR_PROFILE" or "REJECT") || !ValidText(rationale, 2000))
      return CommandResult<Guid>.Fail("crm.service-review-invalid", "Select a service request, authorized decision and rationale.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, PartnerRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, "Service request unavailable.");
    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (!await LockFirmWriteAsync(db, actor, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Service request unavailable.");
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, PartnerRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, "Service request unavailable.");
    var serviceRequest = await db.UnlistedServiceRouteRequests.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.Id == request.ServiceRouteRequestId, ct);
    if (serviceRequest is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Service request unavailable.");
    if (serviceRequest.SubmittedByUserId == actor.UserId)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The requester cannot review their own service request.");
    var requestHash = Hashing.Sha256Hex(JsonSerializer.Serialize(new
    {
      actor.FirmId, actor.UserId, actor.SessionEpoch, request.RequestId, serviceRequest.Id,
      Decision = decision, Rationale = rationale
    }, Json));
    var prior = await db.UnlistedServiceRouteDecisions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.RequestId == request.RequestId, ct);
    if (prior is not null)
      return prior.RequestSha256 == requestHash
        ? CommandResult<Guid>.Ok(prior.Id)
        : CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "This request identity is already bound to another service review.");
    if (await db.UnlistedServiceRouteDecisions.AsNoTracking().AnyAsync(x =>
          x.FirmId == actor.FirmId && x.ServiceRouteRequestId == serviceRequest.Id, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "This service request already has a final Partner disposition.");
    var row = new UnlistedServiceRouteDecision
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ServiceRouteRequestId = serviceRequest.Id,
      RequestId = request.RequestId, RequestSha256 = requestHash, Decision = decision!, Rationale = rationale!,
      DecidedByUserId = actor.UserId, DecidedAt = DateTimeOffset.UtcNow
    };
    db.UnlistedServiceRouteDecisions.Add(row);
    await db.SaveChangesAsync(ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, PartnerRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, "Service request unavailable.");
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(row.Id);
  }
}
