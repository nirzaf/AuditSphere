namespace AuditSphereOps.Domain.Practice;

/// <summary>
/// A discovery request for a service absent from the supported catalogue. Approval authorizes profile design only;
/// the request never becomes a supported service route without its separately approved workflow/reporting profile.
/// </summary>
public sealed class UnlistedServiceRouteRequest
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid LeadId { get; set; }
  public Guid RequestId { get; set; }
  public string RequestSha256 { get; set; } = string.Empty;
  public string RequestedServiceName { get; set; } = string.Empty;
  public string ServiceSummary { get; set; } = string.Empty;
  public string ProspectiveLegalName { get; set; } = string.Empty;
  public string? ProspectiveRegistrationNumber { get; set; }
  public string? ProspectiveJurisdiction { get; set; }
  public string EntityScope { get; set; } = string.Empty;
  public string PeriodStart { get; set; } = string.Empty;
  public string PeriodEnd { get; set; } = string.Empty;
  public Guid SubmittedByUserId { get; set; }
  public DateTimeOffset SubmittedAt { get; set; }
}

/// <summary>Partner disposition of an unlisted-service request; one final disposition is allowed.</summary>
public sealed class UnlistedServiceRouteDecision
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid ServiceRouteRequestId { get; set; }
  public Guid RequestId { get; set; }
  public string RequestSha256 { get; set; } = string.Empty;
  public string Decision { get; set; } = string.Empty; // APPROVE_FOR_PROFILE | REJECT
  public string Rationale { get; set; } = string.Empty;
  public Guid DecidedByUserId { get; set; }
  public DateTimeOffset DecidedAt { get; set; }
}
