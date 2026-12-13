using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Acceptance;

public sealed record CreateAcceptanceScoringRevisionRequest(Guid RequestId, string Bank, string TemplateVersion,
  AcceptanceScoringRuleDocument Rules);
public sealed record DecideAcceptanceScoringRevisionRequest(Guid RequestId, Guid RevisionId, string Decision,
  string Rationale);
public sealed record AcceptanceScoringRevisionView(Guid Id, string Bank, string TemplateVersion, int Revision,
  Guid RequestId, Guid CreatedByUserId, string CreatedBy, string RulesJson, string RulesSha256, string Status,
  string? DecisionRationale, Guid? DecisionRequestId, string? DecidedBy, DateTimeOffset? DecidedAt);
public sealed record AcceptanceScoringRulesWorkspace(IReadOnlyList<AcceptanceScoringRevisionView> Revisions,
  AcceptanceScoringRevisionView? Active);
public sealed record ApprovedAcceptanceScoringRules(AcceptanceScoringRuleDocument Rules, string Version, Guid RevisionId);

/// <summary>Stores firm-agreed rule versions and applies them only after independent Partner approval.</summary>
public static class AcceptanceScoringService
{
  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
  private static readonly string[] DraftRoles = ["Partner", "Manager"];
  private static readonly string[] ApprovalRoles = ["Partner"];

  private static AuthorizationRequest FirmAuthority(ActorContext actor, string[] roles) =>
    new(actor.FirmId, RequiredRoles: roles, InternalOnly: true, RequireFirmWide: true);

  private static async Task<bool> LockFirmWriteAsync(IAuditSphereDbContext db, ActorContext actor, CancellationToken ct) =>
    await db.FirmSafetyStates.FromSql($"SELECT * FROM firm_safety_states WHERE id = {actor.FirmId} FOR UPDATE")
      .AsNoTracking().SingleOrDefaultAsync(ct) is not null;

  private static bool ValidText(string? value, int maximum) => value is { Length: > 0 } && value.Length <= maximum &&
    !value.Any(char.IsControl);

  private static AcceptanceScoringRuleDocument Canonical(AcceptanceScoringRuleDocument rules) => new(rules.SchemaVersion,
    rules.Questions.OrderBy(x => x.QuestionCode, StringComparer.OrdinalIgnoreCase)
      .Select(x => x with { QuestionCode = x.QuestionCode.Trim().ToUpperInvariant() }).ToArray(),
    rules.Bands.OrderBy(x => x.Minimum).ThenBy(x => x.Maximum)
      .Select(x => x with { Status = x.Status.Trim().ToUpperInvariant() }).ToArray());

  private static bool ValidValues(AcceptanceScoringRuleDocument rules) =>
    rules.Questions is { Count: > 0 and <= 200 } && rules.Bands is { Count: >= 3 and <= 100 } &&
    rules.Questions.All(x => x is not null && ValidText(x.QuestionCode, 50) &&
      InRange(x.Yes) && InRange(x.No) && InRange(x.NotApplicable) && InRange(x.Answered)) &&
    rules.Bands.All(x => x is not null && InRange(x.Minimum) && InRange(x.Maximum));

  private static bool InRange(decimal value) => value is >= -1_000_000m and <= 1_000_000m;

  private static async Task<IReadOnlyList<ChecklistQuestion>> QuestionsAsync(IAuditSphereDbContext db, string bank,
    string templateVersion, CancellationToken ct)
  {
    return await (from q in db.QuestionDefinitions.AsNoTracking()
      join t in db.QuestionnaireTemplates.AsNoTracking() on q.TemplateId equals t.Id
      where t.IsActive && t.Bank == bank && t.Version == templateVersion
      orderby q.SortOrder
      select new ChecklistQuestion(t.Bank, q.QuestionCode, q.Section, q.PromptText, q.Category, q.AnswerType,
        q.RequiresEvidence, q.AdverseAnswer, q.EscalatesOnChange, q.SortOrder, t.Version)).ToListAsync(ct);
  }

  private static async Task<bool> ValidDocumentAsync(IAuditSphereDbContext db, string bank, string templateVersion,
    AcceptanceScoringRuleDocument rules, CancellationToken ct)
  {
    if (!ValidText(bank, 4) || bank is not ("CE" or "RV") || !ValidText(templateVersion, 50) ||
        !ValidValues(rules) || !AcceptanceRules.RuleSetCovers(await QuestionsAsync(db, bank, templateVersion, ct), rules))
      return false;
    var statuses = rules.Bands.Select(x => x.Status).ToHashSet(StringComparer.Ordinal);
    if (!statuses.SetEquals(["RED", "AMBER", "GREEN"])) return false;
    var bands = rules.Bands.OrderBy(x => x.Minimum).ThenBy(x => x.Maximum).ToArray();
    return bands.All(x => x.Minimum <= x.Maximum) &&
      bands.Skip(1).Select((band, i) => band.Minimum > bands[i].Maximum).All(x => x);
  }

  private static string RevisionVersion(AcceptanceScoringRuleSetRevision revision) =>
    $"{revision.Bank}:{revision.TemplateVersion}:r{revision.Revision}";

  private static async Task<(AcceptanceScoringRuleSetRevision? Revision, AcceptanceScoringRuleSetDecision? Decision)>
    LatestDecisionAsync(IAuditSphereDbContext db, Guid firmId, string bank, string version, CancellationToken ct)
  {
    var latest = await (from decision in db.AcceptanceScoringRuleSetDecisions.AsNoTracking()
      join revision in db.AcceptanceScoringRuleSetRevisions.AsNoTracking()
        on new { decision.FirmId, decision.RevisionId } equals new { revision.FirmId, RevisionId = revision.Id }
      where decision.FirmId == firmId && revision.Bank == bank && revision.TemplateVersion == version
      orderby decision.DecidedAt descending, decision.Id descending
      select new { Revision = revision, Decision = decision }).FirstOrDefaultAsync(ct);
    return latest is null ? (null, null) : (latest.Revision, latest.Decision);
  }

  public static async Task<ApprovedAcceptanceScoringRules?> LoadApprovedAsync(IAuditSphereDbContext db,
    Guid firmId, IReadOnlyList<ChecklistQuestion> questions, CancellationToken ct)
  {
    var banks = questions.Select(x => (x.Bank, x.TemplateVersion)).Distinct().ToArray();
    if (banks.Length != 1) return null;
    var (revision, decision) = await LatestDecisionAsync(db, firmId, banks[0].Bank, banks[0].TemplateVersion, ct);
    if (revision is null || decision?.Decision != "APPROVE" ||
        Hashing.Sha256Hex(revision.RulesJson) != revision.RulesSha256) return null;
    try
    {
      var rules = JsonSerializer.Deserialize<AcceptanceScoringRuleDocument>(revision.RulesJson, Json);
      return rules is not null && AcceptanceRules.RuleSetCovers(questions, rules)
      ? new(rules, RevisionVersion(revision), revision.Id) : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  public static async Task<CommandResult<Guid>> CreateRevisionAsync(IAuditSphereDbContext db, ActorContext actor,
    CreateAcceptanceScoringRevisionRequest? request, CancellationToken ct = default)
  {
    if (request is null || request.RequestId == Guid.Empty || request.Rules is null ||
        request.Rules.Questions is null || request.Rules.Bands is null ||
        request.Rules.Questions.Count is 0 or > 200 || request.Rules.Bands.Count is < 3 or > 100 ||
        request.Rules.Questions.Any(x => x is null) || request.Rules.Bands.Any(x => x is null) ||
        request.Bank is not ("CE" or "RV") || !ValidText(request.TemplateVersion, 50))
      return CommandResult<Guid>.Fail("acceptance.scoring.invalid", "Provide a questionnaire bank, active version, scoring rules and request identity.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, DraftRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var rules = Canonical(request.Rules);
    if (!await ValidDocumentAsync(db, request.Bank, request.TemplateVersion, rules, ct))
      return CommandResult<Guid>.Fail("acceptance.scoring.invalid", "Rules must cover every question and define non-overlapping Red, Amber and Green score bands.");
    var json = JsonSerializer.Serialize(rules, Json);
    if (json.Length > 100_000)
      return CommandResult<Guid>.Fail("acceptance.scoring.invalid", "The complete scoring rule document exceeds the supported size.");
    var digest = Hashing.Sha256Hex(json);
    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (!await LockFirmWriteAsync(db, actor, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, DraftRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var existing = await db.AcceptanceScoringRuleSetRevisions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.RequestId == request.RequestId, ct);
    if (existing is not null)
      return existing.CreatedByUserId == actor.UserId && existing.RulesSha256 == digest &&
          existing.Bank == request.Bank && existing.TemplateVersion == request.TemplateVersion
        ? CommandResult<Guid>.Ok(existing.Id)
        : CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "This request identity is already bound to different scoring rules.");
    var revision = (await db.AcceptanceScoringRuleSetRevisions.Where(x => x.FirmId == actor.FirmId &&
      x.Bank == request.Bank && x.TemplateVersion == request.TemplateVersion).MaxAsync(x => (int?)x.Revision, ct) ?? 0) + 1;
    var row = new AcceptanceScoringRuleSetRevision { Id = Guid.CreateVersion7(), FirmId = actor.FirmId,
      Bank = request.Bank, TemplateVersion = request.TemplateVersion, Revision = revision, RulesJson = json,
      RulesSha256 = digest, RequestId = request.RequestId, CreatedByUserId = actor.UserId, CreatedAt = DateTimeOffset.UtcNow };
    db.AcceptanceScoringRuleSetRevisions.Add(row);
    await db.SaveChangesAsync(ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, DraftRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(row.Id);
  }

  public static async Task<CommandResult<Guid>> DecideRevisionAsync(IAuditSphereDbContext db, ActorContext actor,
    DecideAcceptanceScoringRevisionRequest? request, CancellationToken ct = default)
  {
    var decision = request?.Decision?.Trim().ToUpperInvariant();
    var rationale = request?.Rationale?.Trim();
    if (request is null || request.RequestId == Guid.Empty || request.RevisionId == Guid.Empty ||
        decision is not ("APPROVE" or "RETIRE") || !ValidText(rationale, 2000))
      return CommandResult<Guid>.Fail("acceptance.scoring.invalid", "Provide a valid rule revision, Partner decision, rationale and request identity.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, ApprovalRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
    if (!await LockFirmWriteAsync(db, actor, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, ApprovalRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var revision = await db.AcceptanceScoringRuleSetRevisions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.Id == request.RevisionId, ct);
    if (revision is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Scoring revision unavailable.");
    var requestHash = Hashing.Sha256Hex(JsonSerializer.Serialize(new
      { actor.FirmId, actor.UserId, actor.SessionEpoch, request.RequestId, revision.Id, Decision = decision, Rationale = rationale }, Json));
    var prior = await db.AcceptanceScoringRuleSetDecisions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.RequestId == request.RequestId, ct);
    if (prior is not null)
      return prior.RequestSha256 == requestHash
        ? CommandResult<Guid>.Ok(prior.Id)
        : CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "This request identity is already bound to another scoring decision.");
    var targetDecision = await db.AcceptanceScoringRuleSetDecisions.AsNoTracking().AnyAsync(x =>
      x.FirmId == actor.FirmId && x.RevisionId == revision.Id, ct);
    var latestRevision = await db.AcceptanceScoringRuleSetRevisions.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.Bank == revision.Bank && x.TemplateVersion == revision.TemplateVersion).MaxAsync(x => (int?)x.Revision, ct);
    var (active, activeDecision) = await LatestDecisionAsync(db, actor.FirmId, revision.Bank, revision.TemplateVersion, ct);
    if (decision == "APPROVE" && (revision.CreatedByUserId == actor.UserId || targetDecision || latestRevision != revision.Revision))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, revision.CreatedByUserId == actor.UserId
        ? "A Partner cannot approve scoring rules they authored."
        : "Only the latest unreviewed scoring revision can be approved; create a replacement revision first.");
    if (decision == "RETIRE" && (active?.Id != revision.Id || activeDecision?.Decision != "APPROVE"))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Only the currently approved scoring revision can be retired.");
    var row = new AcceptanceScoringRuleSetDecision { Id = Guid.CreateVersion7(), FirmId = actor.FirmId,
      RevisionId = revision.Id, Decision = decision, RequestId = request.RequestId, RequestSha256 = requestHash,
      Rationale = rationale!, DecidedByUserId = actor.UserId, DecidedAt = DateTimeOffset.UtcNow };
    db.AcceptanceScoringRuleSetDecisions.Add(row);
    await db.SaveChangesAsync(ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, ApprovalRoles), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(row.Id);
  }

  public static async Task<CommandResult<AcceptanceScoringRulesWorkspace>> GetAsync(IAuditSphereDbContext db,
    ActorContext actor, string bank, CancellationToken ct = default)
  {
    bank = bank?.Trim().ToUpperInvariant() ?? string.Empty;
    if (bank is not ("CE" or "RV")) return CommandResult<AcceptanceScoringRulesWorkspace>.Fail("acceptance.scoring.invalid", "Select CE or RV.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, DraftRoles), ct);
    if (!auth.Succeeded) return CommandResult<AcceptanceScoringRulesWorkspace>.Fail(auth.ErrorCode!, "Scoring rules unavailable.");
    var activeVersions = await db.QuestionnaireTemplates.AsNoTracking().Where(x => x.IsActive && x.Bank == bank)
      .Select(x => x.Version).Distinct().ToArrayAsync(ct);
    var rows = await db.AcceptanceScoringRuleSetRevisions.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.Bank == bank && activeVersions.Contains(x.TemplateVersion))
      .OrderByDescending(x => x.TemplateVersion).ThenByDescending(x => x.Revision).Take(20).ToListAsync(ct);
    var activePairs = activeVersions.Select(version => (Bank: bank, TemplateVersion: version)).ToArray();
    var activeDecisions = new List<(AcceptanceScoringRuleSetRevision Revision, AcceptanceScoringRuleSetDecision Decision)>();
    foreach (var pair in activePairs)
    {
      var (active, decision) = await LatestDecisionAsync(db, actor.FirmId, pair.Bank, pair.TemplateVersion, ct);
      if (active is not null && decision?.Decision == "APPROVE") activeDecisions.Add((active, decision));
    }
    var ids = rows.Select(x => x.Id).Concat(activeDecisions.Select(x => x.Revision.Id)).Distinct().ToArray();
    var decisions = await db.AcceptanceScoringRuleSetDecisions.AsNoTracking().Where(x => x.FirmId == actor.FirmId && ids.Contains(x.RevisionId))
      .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).ToListAsync(ct);
    var latestPerRevision = decisions.GroupBy(x => x.RevisionId).ToDictionary(x => x.Key, x => x.First());
    var reviewerIds = rows.Select(x => x.CreatedByUserId).Concat(activeDecisions.Select(x => x.Revision.CreatedByUserId))
      .Concat(decisions.Select(x => x.DecidedByUserId)).Distinct().ToArray();
    var reviewerNames = await db.Users.AsNoTracking().Where(x => x.FirmId == actor.FirmId && reviewerIds.Contains(x.Id))
      .ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);
    string ReviewerName(Guid userId) => reviewerNames.GetValueOrDefault(userId, "User unavailable");
    AcceptanceScoringRevisionView View(AcceptanceScoringRuleSetRevision revision,
      AcceptanceScoringRuleSetDecision? decision = null)
    {
      if (decision is null) latestPerRevision.TryGetValue(revision.Id, out decision);
      return decision is null
        ? new(revision.Id, revision.Bank, revision.TemplateVersion, revision.Revision, revision.RequestId,
          revision.CreatedByUserId, ReviewerName(revision.CreatedByUserId), revision.RulesJson, revision.RulesSha256,
          "DRAFT", null, null, null, null)
        : new(revision.Id, revision.Bank, revision.TemplateVersion, revision.Revision, revision.RequestId,
          revision.CreatedByUserId, ReviewerName(revision.CreatedByUserId), revision.RulesJson, revision.RulesSha256,
          decision.Decision, decision.Rationale, decision.RequestId, ReviewerName(decision.DecidedByUserId), decision.DecidedAt);
    }
    var activeViews = activeDecisions.Select(x => View(x.Revision, x.Decision)).ToList();
    if (!(await AuthorizationDecision.AuthorizeAsync(db, actor, FirmAuthority(actor, DraftRoles), ct)).Succeeded)
      return CommandResult<AcceptanceScoringRulesWorkspace>.Fail(ErrorCodes.ScopeDenied, "Scoring rules unavailable.");
    return CommandResult<AcceptanceScoringRulesWorkspace>.Ok(new(rows.Select(revision => View(revision)).ToArray(),
      activeViews.OrderByDescending(x => x.TemplateVersion, StringComparer.Ordinal).ThenByDescending(x => x.Revision).FirstOrDefault()));
  }
}
