// Acceptance + engagements: questionnaires (CE/RV seeds), decisions, engagement shells (§§13–14, 27.2).
namespace AuditSphereOps.Domain.Acceptance;

public static class AcceptancePaths
{
  /// <summary>First acceptance: the full CE onboarding bank (KYC, AML, independence, ...).</summary>
  public const string NewClient = "NEW_CLIENT";
  /// <summary>Recurring client: the RV delta bank against the prior accepted decision.</summary>
  public const string Continuance = "CONTINUANCE";
}

public static class EvaluationAnswerStates
{
  public const string Answered = "ANSWERED";
  public const string Unanswered = "UNANSWERED";
  public const string NotApplicable = "NOT_APPLICABLE";
  public const string UnansweredValue = "__UNANSWERED__";
  public const string NotApplicableValue = "__NOT_APPLICABLE__";
}

public static class AcceptanceQuestionRequirements
{
  public const string Required = "REQUIRED";
  public const string PendingDecision = "PENDING_DECISION";
}

public static class AcceptanceAttachmentRequirements
{
  public const string Required = "REQUIRED";
  public const string Optional = "OPTIONAL";
  public const string None = "NONE";
}

public static class AcceptanceAnswerRiskTreatments
{
  public const string MandatoryFavorableRed = "MANDATORY_FAVORABLE_RED";
  public const string PartnerReviewIfUnfavorableAmber = "PARTNER_REVIEW_IF_UNFAVORABLE_AMBER";
  public const string OptionalNoImpact = "OPTIONAL_NO_IMPACT";
}

public static class AcceptanceQuestionEvidenceActions
{
  public const string Attached = "ATTACHED";
  public const string Skipped = "SKIPPED";
}

public sealed class EvaluationResponse
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid PracticeClientId { get; set; }
  public string Bank { get; set; } = "CE";  // CE | RV
  public string QuestionId { get; set; } = string.Empty;
  public string Answer { get; set; } = string.Empty;
  /// <summary>ANSWERED, UNANSWERED or NOT_APPLICABLE; older rows default to ANSWERED.</summary>
  public string AnswerState { get; set; } = EvaluationAnswerStates.Answered;
  /// <summary>Required reason when a question is explicitly marked not applicable.</summary>
  public string? ApplicabilityReason { get; set; }
  /// <summary>Reference to the KYC/AML/independence evidence supporting the answer (a document or record identity).</summary>
  public string? EvidenceReference { get; set; }
  /// <summary>Client input generation the answer belongs to; a new generation requires fresh answers.</summary>
  public long Generation { get; set; } = 1;
  public long Revision { get; set; } = 1;
  public Guid AnsweredByUserId { get; set; }
  public DateTimeOffset AnsweredAt { get; set; }
}

/// <summary>Append-only upload or deferral decision for one acceptance question in one client generation.</summary>
public sealed class AcceptanceQuestionEvidenceAction
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid PracticeClientId { get; set; }
  public string Bank { get; set; } = "CE";
  public string QuestionId { get; set; } = string.Empty;
  public long Generation { get; set; }
  public long Revision { get; set; }
  public string Action { get; set; } = AcceptanceQuestionEvidenceActions.Attached;
  public string? SkipReason { get; set; }
  public string? FileName { get; set; }
  public string? ContentType { get; set; }
  public byte[]? Content { get; set; }
  public long? ByteCount { get; set; }
  public string? ContentSha256 { get; set; }
  public Guid ActorUserId { get; set; }
  public DateTimeOffset CreatedAt { get; set; }
  public Guid RequestId { get; set; }
  public string RequestSha256 { get; set; } = string.Empty;
}

/// <summary>A versioned firm-configured scoring rule set. It has no effect until separate Partner approval exists.</summary>
public sealed class AcceptanceScoringRuleSetRevision
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public string Bank { get; set; } = "CE";
  public string TemplateVersion { get; set; } = string.Empty;
  public int Revision { get; set; }
  public string RulesJson { get; set; } = string.Empty;
  public string RulesSha256 { get; set; } = string.Empty;
  public Guid RequestId { get; set; }
  public Guid CreatedByUserId { get; set; }
  public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Independent Partner approval or retirement of a scoring revision.</summary>
public sealed class AcceptanceScoringRuleSetDecision
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid RevisionId { get; set; }
  public string Decision { get; set; } = "APPROVE"; // APPROVE | RETIRE
  public Guid RequestId { get; set; }
  public string RequestSha256 { get; set; } = string.Empty;
  public string Rationale { get; set; } = string.Empty;
  public Guid DecidedByUserId { get; set; }
  public DateTimeOffset DecidedAt { get; set; }
}

public sealed class AcceptanceDecision
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid PracticeClientId { get; set; }
  public Guid? EngagementId { get; set; }
  /// <summary>Exact CRM opportunity whose prospective client and scope were reviewed.</summary>
  public Guid? OpportunityId { get; set; }
  /// <summary>Digest of prospect identity, route, entity scope and period approved for this opportunity.</summary>
  public string? OpportunityBasisSha256 { get; set; }
  public string Decision { get; set; } = "Pending"; // Pending|Accepted|AcceptedWithConditions|Declined|Deferred
  public string ServiceRoute { get; set; } = string.Empty;
  public long Generation { get; set; } = 1;         // §22: approvals bind to generation
  public string Rationale { get; set; } = string.Empty;
  public string? Conditions { get; set; }
  /// <summary>NEW_CLIENT or CONTINUANCE: which checklist the decision was made against.</summary>
  public string Path { get; set; } = AcceptancePaths.NewClient;
  /// <summary>For a continuance decision, the prior accepted decision it reviews the delta against.</summary>
  public Guid? PriorDecisionId { get; set; }
  public string EvaluationTemplateVersion { get; set; } = string.Empty;
  public string EvaluationSnapshotDigest { get; set; } = string.Empty;
  public Guid? ScoringRuleSetRevisionId { get; set; }
  public Guid? DecidedByUserId { get; set; }
  public DateTimeOffset? DecidedAt { get; set; }
}

public sealed class SpecialistClearance
{
  public Guid Id { get; set; }
  public Guid FirmId { get; set; }
  public Guid PracticeClientId { get; set; }
  public Guid? EngagementId { get; set; }
  public string Area { get; set; } = string.Empty; // Independence|AML|Valuation|Tax|IT
  public Guid? SpecialistUserId { get; set; }
  public string SpecialistName { get; set; } = string.Empty;
  public string Status { get; set; } = "PENDING"; // PENDING|CLEARED|HOLD|CONDITIONS
  public string? EvidenceReference { get; set; }
  public string? Conditions { get; set; }
  public DateTimeOffset? ClearedAt { get; set; }
  public DateTimeOffset CreatedAt { get; set; }
}

public sealed class QuestionnaireTemplate
{
  public Guid Id { get; set; }
  public string Bank { get; set; } = "CE"; // CE|RV
  public string Version { get; set; } = "1.0";
  public string Name { get; set; } = string.Empty;
  public bool IsActive { get; set; } = true;
  public DateTimeOffset CreatedAt { get; set; }
}

public sealed class QuestionDefinition
{
  public Guid Id { get; set; }
  public Guid TemplateId { get; set; }
  public string QuestionCode { get; set; } = string.Empty; // CE-01..CE-62, RV-01..RV-30
  public string Section { get; set; } = string.Empty;      // Section letter / title
  public string PromptText { get; set; } = string.Empty;
  public string Category { get; set; } = string.Empty;
  public string AnswerType { get; set; } = "BOOLEAN";      // BOOLEAN|TEXT|CHOICE
  /// <summary>YES or NO when that answer is adverse and needs a cleared specialist review; null when informational.</summary>
  public string? AdverseAnswer { get; set; }
  /// <summary>A key continuance delta item (management, borrowings, fraud, litigation): an adverse answer escalates.</summary>
  public bool EscalatesOnChange { get; set; }
  public bool RequiresEvidence { get; set; }
  /// <summary>Whether the source workbook keeps this question in the checklist or leaves its disposition pending.</summary>
  public string QuestionRequirement { get; set; } = AcceptanceQuestionRequirements.Required;
  /// <summary>REQUIRED, OPTIONAL or NONE, exactly as identified by the reviewed questionnaire source.</summary>
  public string AttachmentRequirement { get; set; } = AcceptanceAttachmentRequirements.Optional;
  /// <summary>Firm-reviewed answer and escalation treatment; this is not a numeric score.</summary>
  public string AnswerRiskTreatment { get; set; } = AcceptanceAnswerRiskTreatments.PartnerReviewIfUnfavorableAmber;
  public int SortOrder { get; set; }
}
