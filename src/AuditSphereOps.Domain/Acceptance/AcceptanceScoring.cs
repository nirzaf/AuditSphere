namespace AuditSphereOps.Domain.Acceptance;

/// <summary>Firm-agreed scoring inputs. No default rule set is seeded or implied by the product.</summary>
public sealed record AcceptanceQuestionScoreRule(string QuestionCode, decimal Yes, decimal No,
  decimal NotApplicable, decimal Answered);

public sealed record AcceptanceScoreBand(decimal Minimum, decimal Maximum, string Status);

public sealed record AcceptanceScoringRuleDocument(int SchemaVersion,
  IReadOnlyList<AcceptanceQuestionScoreRule> Questions, IReadOnlyList<AcceptanceScoreBand> Bands);
