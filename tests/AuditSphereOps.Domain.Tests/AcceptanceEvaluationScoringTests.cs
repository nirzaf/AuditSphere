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
    string state = EvaluationAnswerStates.Answered, string? evidence = null) =>
    new(question,
      answer is null && state == EvaluationAnswerStates.Unanswered ? null :
        new ChecklistAnswer("CE", question.Code, answer, evidence, DateTimeOffset.UnixEpoch, 1, state),
      null, false, null);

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
  public void MissingRulesAndRequiredEvidenceNeverAllowGreenProgression()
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
    Assert.Equal("AMBER", incompleteEvidence.Status);
    Assert.Contains("CE-001", incompleteEvidence.MissingEvidence);

    var unanswered = AcceptanceRules.Evaluate([question], new Dictionary<(string Bank, string Code), ChecklistAnswer>(), []);
    Assert.Contains(unanswered, blocker => blocker.Kind == "evidence-missing" && blocker.QuestionCode == "CE-001");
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
    Assert.Equal("AMBER", notApplicableSummary.Status);
    Assert.Contains("CE-001", notApplicableSummary.MissingEvidence);
    Assert.Contains(notApplicableBlockers, blocker => blocker.Kind == "evidence-missing");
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
}
