using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Domain.Acceptance;

namespace AuditSphereOps.Domain.Tests;

public sealed class AcceptanceEvaluationScoringTests
{
  private static ChecklistQuestion BooleanQuestion(bool evidence = false) =>
    new("CE", "CE-001", "A", "Synthetic yes/no question", "Identity", "BOOLEAN", evidence,
      null, false, 1, "test-v1");

  private static ChecklistQuestion TextQuestion() =>
    new("CE", "CE-002", "A", "Synthetic text question", "Identity", "TEXT", false,
      null, false, 2, "test-v1");

  // These weights and bands are synthetic test inputs; production scoring has no seeded values.
  private static AcceptanceScoringRuleDocument Rules(ChecklistQuestion question) => new(1,
    [new(question.Code, 3m, -2m, 1m, question.AnswerType == "TEXT" ? -0.5m : 1m)],
    [new(-2m, -1m, "RED"), new(-0.9m, -0.1m, "AMBER"), new(0m, 3m, "GREEN")]);

  private static ChecklistItem Item(ChecklistQuestion question, string? answer,
    string state = EvaluationAnswerStates.Answered, string? evidence = null)
  {
    var checklistAnswer = answer is null && state == EvaluationAnswerStates.Unanswered ? null :
      new ChecklistAnswer(question.Bank, question.Code, answer, evidence, DateTimeOffset.UnixEpoch, 1, state);
    return new(question, checklistAnswer, null, AcceptanceRules.IsAdverse(question, checklistAnswer), null);
  }

  [Fact]
  public void AppliesConfiguredRedAmberAndGreenBandsWithoutScoringAnUnansweredItemAsFavourable()
  {
    var question = BooleanQuestion();
    var text = TextQuestion();
    var green = AcceptanceRules.Summarize([question], [Item(question, "Yes")], [], Rules(question), "test-v1");
    var red = AcceptanceRules.Summarize([question], [Item(question, "No")], [], Rules(question), "test-v1");
    var amber = AcceptanceRules.Summarize([text], [Item(text, "Review noted")], [], Rules(text), "test-v1");
    var skipped = AcceptanceRules.Summarize([question],
      [Item(question, null, EvaluationAnswerStates.Unanswered)], [], Rules(question), "test-v1");

    Assert.Equal("GREEN", green.Status);
    Assert.Equal(3m, green.Score);
    Assert.Contains(green.Reasons, reason => reason.Contains("CE-001 contributed 3", StringComparison.Ordinal));
    Assert.Equal("RED", red.Status);
    Assert.Equal(-2m, red.Score);
    Assert.Equal("AMBER", amber.Status);
    Assert.Equal(-0.5m, amber.Score);
    Assert.Equal("AMBER", skipped.Status);
    Assert.Equal(0m, skipped.Score);
    Assert.Equal(new[] { "CE-001" }, skipped.UnansweredQuestions);
    Assert.Contains(skipped.Reasons, reason => reason.Contains("did not contribute favorable points", StringComparison.Ordinal));
  }

  [Fact]
  public void MissingRulesAndUnansweredItemsNeverAllowGreenButQuestionUploadsAreOptional()
  {
    var question = BooleanQuestion(evidence: true);
    var item = Item(question, "Yes");
    var missingRules = AcceptanceRules.Summarize([question], [item], [], null, null);
    var blockers = AcceptanceRules.Evaluate([question],
      new Dictionary<(string Bank, string Code), ChecklistAnswer>
      {
        [("CE", question.Code)] = item.Answer!
      }, []);
    var incompleteEvidence = AcceptanceRules.Summarize([question], [item], blockers, Rules(question), "test-v1");

    Assert.Equal("AMBER", missingRules.Status);
    Assert.Null(missingRules.Score);
    Assert.Equal("GREEN", incompleteEvidence.Status);
    Assert.Contains("CE-001", incompleteEvidence.MissingEvidence);

    var unanswered = AcceptanceRules.Evaluate([question], new Dictionary<(string Bank, string Code), ChecklistAnswer>(), []);
    Assert.DoesNotContain(unanswered, blocker => blocker.Kind == "evidence-missing" && blocker.QuestionCode == "CE-001");
    var unansweredSummary = AcceptanceRules.Summarize([question], [Item(question, null, EvaluationAnswerStates.Unanswered)],
      unanswered, Rules(question), "test-v1");
    Assert.Equal("AMBER", unansweredSummary.Status);
    Assert.Contains("CE-001", unansweredSummary.UnansweredQuestions);
    Assert.Contains("CE-001", unansweredSummary.MissingEvidence);

    var notApplicable = Item(question, EvaluationAnswerStates.NotApplicableValue,
      EvaluationAnswerStates.NotApplicable) with
    {
      Answer = new ChecklistAnswer("CE", question.Code, EvaluationAnswerStates.NotApplicableValue, null,
        DateTimeOffset.UnixEpoch, 1, EvaluationAnswerStates.NotApplicable, "Applicability requires review")
    };
    var notApplicableBlockers = AcceptanceRules.Evaluate([question],
      new Dictionary<(string Bank, string Code), ChecklistAnswer>
      {
        [("CE", question.Code)] = notApplicable.Answer!
      }, []);
    var notApplicableSummary = AcceptanceRules.Summarize([question], [notApplicable], notApplicableBlockers,
      Rules(question), "test-v1");
    Assert.Equal("GREEN", notApplicableSummary.Status);
    Assert.Contains("CE-001", notApplicableSummary.MissingEvidence);
    Assert.DoesNotContain(notApplicableBlockers, blocker => blocker.Kind == "evidence-missing");
  }

  [Fact]
  public void NotApplicableIsDistinctAndUsesItsExplicitConfiguredWeight()
  {
    var question = BooleanQuestion();
    var item = Item(question, null, EvaluationAnswerStates.NotApplicable) with
    {
      Answer = new ChecklistAnswer("CE", question.Code, EvaluationAnswerStates.NotApplicableValue, null,
        DateTimeOffset.UnixEpoch, 1, EvaluationAnswerStates.NotApplicable, "Question does not apply")
    };
    var result = AcceptanceRules.Summarize([question], [item], [], Rules(question), "test-v1");

    Assert.Equal("GREEN", result.Status);
    Assert.Equal(1m, result.Score);
    Assert.Empty(result.UnansweredQuestions);
  }

  [Fact]
  public void SourceQuestionPoliciesArePreservedAndPendingPolicyNeverBecomesGreen()
  {
    Assert.Equal(62, QuestionnaireSeed.CeQuestions.Length);
    Assert.Equal(32, QuestionnaireSeed.RvQuestions.Length);
    Assert.All(QuestionnaireSeed.CeQuestions, q => Assert.Equal(AcceptanceQuestionRequirements.Required, q.QuestionRequirement));
    Assert.Equal(AcceptanceQuestionRequirements.PendingDecision,
      QuestionnaireSeed.RvQuestions.Single(q => q.QuestionCode == "RV-016").QuestionRequirement);
    Assert.Equal(21, QuestionnaireSeed.CeQuestions.Count(q => q.AttachmentRequirement == AcceptanceAttachmentRequirements.Required));
    Assert.Equal(3, QuestionnaireSeed.RvQuestions.Count(q => q.AttachmentRequirement == AcceptanceAttachmentRequirements.Required));
    Assert.Equal(4, QuestionnaireSeed.CeQuestions.Concat(QuestionnaireSeed.RvQuestions)
      .Count(q => q.AttachmentRequirement == AcceptanceAttachmentRequirements.None));
    Assert.Equal(16, QuestionnaireSeed.CeQuestions.Concat(QuestionnaireSeed.RvQuestions)
      .Count(q => q.AnswerRiskTreatment == AcceptanceAnswerRiskTreatments.MandatoryFavorableRed));
    Assert.Equal(5, QuestionnaireSeed.CeQuestions.Concat(QuestionnaireSeed.RvQuestions)
      .Count(q => q.AnswerRiskTreatment == AcceptanceAnswerRiskTreatments.OptionalNoImpact));

    var pending = new ChecklistQuestion("RV", "RV-016", "B.1", "Pending source decision", "Continuance", "BOOLEAN",
      false, "NO", false, 16, "test-v1", AcceptanceQuestionRequirements.PendingDecision,
      AcceptanceAttachmentRequirements.Optional, AcceptanceAnswerRiskTreatments.PartnerReviewIfUnfavorableAmber);
    var item = Item(pending, "Yes");
    var blockers = AcceptanceRules.Evaluate([pending],
      new Dictionary<(string Bank, string Code), ChecklistAnswer> { [("RV", pending.Code)] = item.Answer! }, []);
    var summary = AcceptanceRules.Summarize([pending], [item], [], Rules(pending), "test-v1");
    Assert.Equal("AMBER", summary.Status);
    Assert.Contains(blockers, x => x.Kind == "question-policy-pending" && x.QuestionCode == "RV-016");
    Assert.True(AcceptanceRules.HasOnlyPendingQuestionPolicyBlockers(blockers));
    Assert.False(AcceptanceRules.HasOnlyPendingQuestionPolicyBlockers(
      [.. blockers, new("evidence-missing", "Required supporting document is missing.", "RV-023")]));
  }

  [Fact]
  public void UnfavorableMandatoryFavorableAnswerIsRedAndNoImpactQuestionDoesNotAddRisk()
  {
    var mandatory = BooleanQuestion() with
    {
      AnswerRiskTreatment = AcceptanceAnswerRiskTreatments.MandatoryFavorableRed,
      AdverseAnswer = "NO"
    };
    var adverse = Item(mandatory, "No");
    var red = AcceptanceRules.Summarize([mandatory], [adverse], [], Rules(mandatory), "test-v1");
    Assert.Equal("RED", red.Status);
    Assert.Single(red.Risks);

    var optional = BooleanQuestion() with
    {
      Code = "CE-093",
      AnswerRiskTreatment = AcceptanceAnswerRiskTreatments.OptionalNoImpact,
      AdverseAnswer = "NO"
    };
    var informational = Item(optional, "No");
    var unaffected = AcceptanceRules.Summarize([optional], [informational], [], Rules(optional), "test-v1");
    Assert.Equal("GREEN", unaffected.Status);
    Assert.Empty(unaffected.Risks);
    Assert.Equal(0m, unaffected.Score);
  }
}
