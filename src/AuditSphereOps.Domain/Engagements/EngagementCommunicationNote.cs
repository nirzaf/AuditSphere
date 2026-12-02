namespace AuditSphereOps.Domain.Engagements;

/// <summary>An internal, append-only record of an engagement communication and any recorded follow-up commitment.</summary>
public sealed class EngagementCommunicationNote
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid ClientId { get; set; }
  public Guid EngagementId { get; set; }
  public Guid AuthorUserId { get; set; }
  public Guid RequestId { get; set; }
  public string RequestDigest { get; set; } = string.Empty;
  public string Kind { get; set; } = string.Empty;
  public DateOnly OccurredOn { get; set; }
  public string Subject { get; set; } = string.Empty;
  public string Notes { get; set; } = string.Empty;
  public string? CorrespondenceReference { get; set; }
  public string? Commitment { get; set; }
  public DateOnly? FollowUpOn { get; set; }
  public Guid? ResponsibleUserId { get; set; }
  public DateTimeOffset RecordedAtUtc { get; set; }
}
