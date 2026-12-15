using AuditSphereOps.Domain.Acceptance;

namespace AuditSphereOps.Application.Acceptance;

public sealed record ChecklistQuestion(
  string Bank, string Code, string Section, string Prompt, string Category, string AnswerType,
  bool RequiresEvidence, string? AdverseAnswer, bool EscalatesOnChange, int SortOrder, string TemplateVersion = "",
  string QuestionRequirement = AcceptanceQuestionRequirements.Required, string AttachmentRequirement = "",
  string AnswerRiskTreatment = "");

public sealed record ChecklistAnswer(string Bank, string Code, string? Answer, string? EvidenceReference,
  DateTimeOffset AnsweredAt, long Revision, string State = EvaluationAnswerStates.Answered,
  string? ApplicabilityReason = null);

public sealed record ChecklistClearance(string Area, string Status, string? EvidenceReference, DateTimeOffset? ClearedAt);

public sealed record ChecklistQuestionEvidence(Guid Id, long Revision, string Action, string? FileName,
  string? ContentSha256, long? ByteCount, string? SkipReason, DateTimeOffset CreatedAt);

public sealed record AcceptanceBlocker(string Kind, string Message, string? QuestionCode = null);

public sealed record AcceptanceEvaluationSummary(string Status, decimal? Score, string? RuleSetVersion, Guid? RuleSetRevisionId,
  IReadOnlyList<string> Reasons, IReadOnlyList<string> Risks, IReadOnlyList<string> UnansweredQuestions,
  IReadOnlyList<string> MissingEvidence);

/// <summary>
/// Pure acceptance-readiness evaluation. Filling every answer is not enough: answers that need evidence must carry a
/// reference, and an adverse answer (or a change in a key continuance item) needs a cleared specialist review of its
/// area recorded after that answer, with evidence. Nothing here reads a database, a clock or an identity.
/// </summary>
public static class AcceptanceRules
{
  public const string Yes = "YES";
  public const string No = "NO";

  /// <summary>The bank the path answers: the full onboarding bank for a new client, the delta bank for a recurring one.</summary>
  public static string BankFor(string path) => path == AcceptancePaths.Continuance ? "RV" : "CE";

  public static bool IsAdverse(ChecklistQuestion question, ChecklistAnswer? answer)
  {
    if (question.AnswerRiskTreatment == AcceptanceAnswerRiskTreatments.OptionalNoImpact) return false;
    if (answer is null || answer.State != EvaluationAnswerStates.Answered || answer.Answer is null || question.AdverseAnswer is null) return false;
    return string.Equals(answer.Answer.Trim(), question.AdverseAnswer, StringComparison.OrdinalIgnoreCase);
  }

  public static bool RequiresAttachment(ChecklistQuestion question) => question.AttachmentRequirement switch
  {
    AcceptanceAttachmentRequirements.Required => true,
    AcceptanceAttachmentRequirements.Optional or AcceptanceAttachmentRequirements.None => false,
    _ => question.RequiresEvidence
  };

  /// <summary>True for a valid boolean answer spelling (yes/no in any case).</summary>
  public static string? NormalizeBoolean(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant() switch
  {
    "YES" or "Y" or "TRUE" => "Yes",
    "NO" or "N" or "FALSE" => "No",
    _ => null
  };

  public static IReadOnlyList<AcceptanceBlocker> Evaluate(
    IReadOnlyList<ChecklistQuestion> questions,
    IReadOnlyDictionary<(string Bank, string Code), ChecklistAnswer> answers,
    IReadOnlyList<ChecklistClearance> clearances,
    IReadOnlyDictionary<(string Bank, string Code), ChecklistQuestionEvidence>? evidenceActions = null)
  {
    var blockers = new List<AcceptanceBlocker>();
    if (questions.Count == 0)
      return [new("no-questions", "No question bank is loaded for this acceptance path.")];

    foreach (var question in questions.OrderBy(x => x.SortOrder))
    {
      if (question.QuestionRequirement == AcceptanceQuestionRequirements.PendingDecision)
        blockers.Add(new("question-policy-pending", $"{question.Code} remains in the source workbook with a pending firm decision.", question.Code));
      var hasAttachment = evidenceActions is not null &&
        evidenceActions.TryGetValue((question.Bank, question.Code), out var evidence) &&
        evidence.Action == AcceptanceQuestionEvidenceActions.Attached;
      if (RequiresAttachment(question) && !hasAttachment)
      {
        var deferred = evidenceActions is not null && evidenceActions.TryGetValue((question.Bank, question.Code), out evidence) &&
          evidence.Action == AcceptanceQuestionEvidenceActions.Skipped;
        blockers.Add(new("evidence-missing", deferred
          ? $"{question.Code} evidence was deferred; attach the required document before progression."
          : $"{question.Code} needs its required supporting document before progression.", question.Code));
      }
      if (!answers.TryGetValue((question.Bank, question.Code), out var answer))
        continue;
      if (answer.State == EvaluationAnswerStates.Unanswered)
        continue;
      if (answer.State == EvaluationAnswerStates.NotApplicable)
        continue;
      if (answer.State != EvaluationAnswerStates.Answered || string.IsNullOrWhiteSpace(answer.Answer)) continue;
      if (!IsAdverse(question, answer)) continue;
      var cleared = clearances.Any(c => string.Equals(c.Area, question.Category, StringComparison.OrdinalIgnoreCase) &&
        c.Status == "CLEARED" && !string.IsNullOrWhiteSpace(c.EvidenceReference) && c.ClearedAt >= answer.AnsweredAt);
      if (!cleared)
        blockers.Add(new("adverse-uncleared", question.EscalatesOnChange
          ? $"{question.Code} reports a change that needs a cleared {question.Category} review with evidence."
          : $"{question.Code} is an adverse answer; a cleared {question.Category} review with evidence, recorded after the answer, is required.", question.Code));
    }

    foreach (var open in clearances.Where(c => c.Status != "CLEARED"))
      blockers.Add(new("clearance-open", $"The {open.Area} specialist review is {open.Status}."));
    return blockers;
  }

  /// <summary>
  /// A pending source-workbook disposition is an Amber hold for an authorized Partner's decision. It may be
  /// resolved only by that decision; missing required evidence and unresolved specialist checks remain hard blockers.
  /// </summary>
  public static bool HasOnlyPendingQuestionPolicyBlockers(IReadOnlyList<AcceptanceBlocker> blockers) =>
    blockers.Count > 0 && blockers.All(x => x.Kind == "question-policy-pending");

  /// <summary>
  /// Evaluates only against an approved firm rule revision. An absent, incomplete or non-covering rule set is Amber;
  /// unanswered questions never contribute points and can never turn an otherwise Green score into Green.
  /// </summary>
  public static AcceptanceEvaluationSummary Summarize(
    IReadOnlyList<ChecklistQuestion> questions,
    IReadOnlyList<ChecklistItem> items,
    IReadOnlyList<AcceptanceBlocker> blockers,
    AcceptanceScoringRuleDocument? rules,
    string? ruleSetVersion,
    Guid? ruleSetRevisionId = null)
  {
    var unanswered = items.Where(x => x.Answer is null || x.Answer.State == EvaluationAnswerStates.Unanswered)
      .Select(x => x.Question.Code).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    var missingEvidence = items.Where(x => RequiresAttachment(x.Question) &&
        (x.Evidence is null || x.Evidence.Action != AcceptanceQuestionEvidenceActions.Attached))
      .Select(x => x.Question.Code).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    var risks = items.Where(x => x.Adverse).Select(x => $"{x.Question.Code}: {x.Question.Prompt}")
      .OrderBy(x => x, StringComparer.Ordinal).ToArray();
    var reasons = new List<string>();
    decimal? score = null;
    var status = "AMBER";

    if (rules is null || !RuleSetCovers(questions, rules))
    {
      reasons.Add("No approved scoring rule set covers this questionnaire version; no score was calculated and Partner review is required.");
    }
    else
    {
      var ruleByCode = rules.Questions.ToDictionary(x => x.QuestionCode, StringComparer.OrdinalIgnoreCase);
      var total = 0m;
      foreach (var item in items)
      {
        var answer = item.Answer;
        if (answer is null || answer.State == EvaluationAnswerStates.Unanswered ||
            answer.State == EvaluationAnswerStates.Answered && answer.Answer is null) continue;
        if (item.Question.AnswerRiskTreatment == AcceptanceAnswerRiskTreatments.OptionalNoImpact)
        {
          reasons.Add($"{item.Question.Code} is marked optional with no evaluation impact in the reviewed questionnaire.");
          continue;
        }
        var rule = ruleByCode[item.Question.Code];
        var contribution = answer.State == EvaluationAnswerStates.NotApplicable
          ? rule.NotApplicable
          : string.Equals(item.Question.AnswerType, "BOOLEAN", StringComparison.OrdinalIgnoreCase)
            ? string.Equals(answer.Answer, "Yes", StringComparison.OrdinalIgnoreCase) ? rule.Yes : rule.No
            : rule.Answered;
        total += contribution;
        var responseLabel = answer.State == EvaluationAnswerStates.NotApplicable
          ? "not applicable"
          : string.Equals(item.Question.AnswerType, "BOOLEAN", StringComparison.OrdinalIgnoreCase)
            ? answer.Answer ?? "answered"
            : "answered";
        reasons.Add($"{item.Question.Code} contributed {contribution} under the approved rule for its {responseLabel} response.");
      }
      score = total;
      var band = rules.Bands.SingleOrDefault(x => total >= x.Minimum && total <= x.Maximum);
      if (band is null)
      {
        reasons.Add($"The score {total} is outside the approved score bands; Partner review is required.");
      }
      else
      {
        status = band.Status;
        reasons.Add($"Score {total} falls within the firm-approved {band.Status} band ({band.Minimum} to {band.Maximum}).");
      }
      if (status == "GREEN" && (unanswered.Length > 0 || missingEvidence.Length > 0 || blockers.Count > 0))
      {
        status = "AMBER";
        reasons.Add("Incomplete answers or unresolved mandatory evidence and specialist checks prevent Green progression.");
      }
    }

    var mandatoryUnfavorable = items.Count(x =>
      x.Question.AnswerRiskTreatment == AcceptanceAnswerRiskTreatments.MandatoryFavorableRed && x.Adverse);
    if (mandatoryUnfavorable > 0)
    {
      status = "RED";
      reasons.Add($"{mandatoryUnfavorable} mandatory-favorable answer(s) are unfavorable; Red stops progression under the reviewed questionnaire.");
    }

    if (unanswered.Length > 0)
      reasons.Add($"{unanswered.Length} question(s) are unanswered; unanswered items did not contribute favorable points.");
    if (missingEvidence.Length > 0)
      reasons.Add($"{missingEvidence.Length} required evidence reference(s) are missing.");
    var unresolved = blockers.Where(x => x.Kind is "adverse-uncleared" or "clearance-open").ToArray();
    if (unresolved.Length > 0)
      reasons.Add($"{unresolved.Length} adverse-answer or specialist-clearance item(s) remain unresolved.");
    var pendingPolicies = questions.Where(x => x.QuestionRequirement == AcceptanceQuestionRequirements.PendingDecision)
      .Select(x => x.Code).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    if (pendingPolicies.Length > 0)
    {
      if (status != "RED") status = "AMBER";
      reasons.Add($"{string.Join(", ", pendingPolicies)} still needs a firm questionnaire-policy decision; an authorized Partner decision is required before progression.");
    }
    if (status == "AMBER" && !reasons.Any(x => x.Contains("Partner review", StringComparison.Ordinal)))
      reasons.Add("Partner decision is required before progression.");
    return new(status, score, ruleSetVersion, ruleSetRevisionId, reasons, risks, unanswered, missingEvidence);
  }

  public static bool RuleSetCovers(IReadOnlyList<ChecklistQuestion> questions, AcceptanceScoringRuleDocument rules)
  {
    if (rules.SchemaVersion != 1 || questions.Count == 0 || rules.Questions.Count != questions.Count ||
        rules.Bands.Count < 3) return false;
    var rulesByCode = new Dictionary<string, AcceptanceQuestionScoreRule>(StringComparer.OrdinalIgnoreCase);
    foreach (var rule in rules.Questions)
      if (string.IsNullOrWhiteSpace(rule.QuestionCode) || !rulesByCode.TryAdd(rule.QuestionCode, rule)) return false;
    if (questions.Any(q => !rulesByCode.ContainsKey(q.Code))) return false;
    var bands = rules.Bands.OrderBy(x => x.Minimum).ToArray();
    if (bands.Any(x => x.Minimum > x.Maximum || x.Status is not ("RED" or "AMBER" or "GREEN")) ||
        bands.Select(x => x.Status).Distinct(StringComparer.Ordinal).Count() != 3) return false;
    for (var i = 1; i < bands.Length; i++)
      if (bands[i].Minimum <= bands[i - 1].Maximum) return false;
    return true;
  }
}
