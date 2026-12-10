using System.Data;
using System.Globalization;
using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Records;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Completion;

public sealed record DeliverableView(Guid Id, string Kind, string Title, int Version, bool Signed, bool Current, string ContentSha256, DateTimeOffset CreatedAt,
  string SignatureKind = ReportSignatureKinds.None, string? CertificateSubject = null);
public sealed record ReportSignatureCheck(string SignatureKind, string State, string? Subject, string? ThumbprintSha256, string Message);
public sealed record ReportAttempt(Guid? DeliverableId, Guid? HoldingLetterId, string Message);
public sealed record ConfirmationDashboardRow(Guid CaseId, string Type, string Respondent, decimal BookedAmount, string Currency, string Status,
  string Monitoring, int? DaysSinceDispatch, bool Critical, string? CriticalityRationale, bool ReturnedEvaluatedResponse = false);
public sealed record EqrReviewBasis(long CaseRevision, string FactsDigest, Guid? ReportDeliverableId, string? ReportSha256);
public sealed record RecordEqrDecisionRequest(string Status, string? Notes, bool FindingsDiscussed,
  string RequestKey, long ExpectedCaseRevision, string? ExpectedFactsDigest = null,
  Guid? ExpectedReportDeliverableId = null, string? ExpectedReportSha256 = null);

/// <summary>
/// Completion deliverables. Every generated document records a digest of the reviewed facts it was built from; a
/// Summary Review Memorandum is current only while those facts are unchanged, Partner clearance binds to a current
/// SRM, the opinion binds to that clearance and the Independent Auditor's Report binds to the opinion. The final
/// report is refused (and a versioned holding letter produced) while a critical confirmation is outstanding, and it is
/// signed only by the deciding Partner with a registered PNG specimen after management has acknowledged the current
/// representation letter and client comments are resolved. The platform records human decisions; it never forms one.
/// </summary>
public static partial class AuditDeliverableService
{
  // Compatibility for the retained rollback host and internal callers. The Angular portal supplies a stable ID.
  public static Task<CommandResult<Guid>> CommentAsync(IAuditSphereDbContext db, ActorContext actor, Guid reviewId, string body, CancellationToken ct = default) =>
    CommentAsync(db, actor, reviewId, Guid.CreateVersion7(), body, ct);

  private static readonly string[] PreparerRoles = ["Manager", "Partner", "Administrator"];
  private static readonly string[] ReaderRoles = ["Staff", "Senior", "Manager", "Partner", "Administrator", "Reviewer", "Auditor"];
  public const int FollowUpDays = 14;
  public const int AlternativeProcedureDays = 30;
  public const int MaxSignatureBytes = 512 * 1024;

  // ── Facts and currency ────────────────────────────────────────────────────────────────────────────

  private sealed record MaterialitySummary(string? Currency, decimal OverallMateriality, decimal PerformanceMateriality,
    decimal ClearlyTrivialThreshold, string BenchmarkSource);

  /// <summary>Per-currency uncorrected differences with gross and signed-net amounts, plus AJE linkage counts (STE §4.3.3).</summary>
  private sealed record DifferenceCurrencySummary(string Currency, int UncorrectedCount, decimal UncorrectedGross, decimal UncorrectedNet,
    int ProposedAdjustments, int AgreedAdjustments, int RejectedAdjustments, int AppliedAdjustments);

  private sealed record UnresolvedVariance(string AccountArea, string PeriodReference, decimal DifferenceAmount, string Currency, string Conclusion);

  /// <summary>One itemised adjustment (STE 4.3.3): the signed difference, its correction state and the linked journal, if any.</summary>
  private sealed record AdjustmentLine(string Currency, decimal Amount, string CorrectionState, Guid? JournalId, long? JournalRevision);

  private sealed record Facts(
    string Client, string PeriodEnd, MaterialitySummary? Materiality, IReadOnlyList<object> Risks, IReadOnlyList<string> RedAreas,
    IReadOnlyList<object> Procedures, int OpenReviewNotes, IReadOnlyList<Finding> Findings,
    IReadOnlyList<DifferenceCurrencySummary> UnadjustedDifferences, int ConfirmationsOutstanding, int ConfirmationsCriticalOutstanding,
    IReadOnlyList<object> Confirmations, object? GoingConcern, IReadOnlyList<UnresolvedVariance> UnresolvedVariances,
    IReadOnlyList<string> Blockers, IReadOnlyList<AdjustmentLine> Adjustments, string? SamplingEvidenceDigest);

  private static async Task<Facts> FactsAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct)
  {
    var engagement = await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == engagementId && x.FirmId == actor.FirmId, ct);
    var client = await db.PracticeClients.AsNoTracking().SingleAsync(x => x.FirmId == actor.FirmId && x.Id == engagement.PracticeClientId, ct);
    var materialityAssessment = await db.MaterialityAssessments.AsNoTracking().Where(x =>
      x.FirmId == actor.FirmId && x.ClientId == engagement.PracticeClientId && x.EngagementId == engagementId)
      .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    var latestCalculation = await MaterialityEngineService.GetLatestAsync(db, actor.FirmId, engagementId, ct);
    MaterialitySummary? materiality = null;
    if (materialityAssessment is { } approvedMateriality && await MaterialityEngineService.IsPartnerApprovedCurrentAsync(db, approvedMateriality, ct))
    {
      var currency = latestCalculation is { } latest && latest.AssessmentId == approvedMateriality.Id && !string.IsNullOrWhiteSpace(latest.Calculation.Currency)
        ? latest.Calculation.Currency : null;
      materiality = new MaterialitySummary(currency, approvedMateriality.OverallMateriality, approvedMateriality.PerformanceMateriality,
        approvedMateriality.ClearlyTrivialThreshold, approvedMateriality.BenchmarkSource);
    }
    var routing = await RiskBandService.GetRoutingForAuthorizedScopeAsync(db, actor.FirmId, engagementId, ct);
    var redAreas = routing.Succeeded
      ? routing.Value!.Where(r => r.Band == RiskBands.Red).Select(r => r.Area).Distinct().ToList() : [];
    var procedureRows = await db.AuditProcedures.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.ClientId == engagement.PracticeClientId && x.EngagementId == engagementId && x.ApplicabilityStatus == AuditApplicabilityStatuses.Applicable)
      .OrderBy(x => x.SourceProcedureId).ToListAsync(ct);
    var procedureEvidence = await AuditFieldworkService.EvaluateProcedureEvidenceBatchForAuthorizedScopeAsync(
      db, actor.FirmId, engagement.PracticeClientId, engagementId, procedureRows, ct);
    var procedures = procedureRows.Select(x =>
    {
      procedureEvidence.TryGetValue(x.Id, out var evidence);
      return (object)new
      {
        x.Id, x.SourceProcedureId, x.Title, x.Status, x.CurrentResultRevision,
        EvidenceState = evidence?.State ?? "EVIDENCE_UNAVAILABLE", Satisfied = evidence?.Satisfied ?? false,
        ResultId = evidence?.ResultId, ResultRevision = evidence?.Revision, InputGeneration = evidence?.InputGeneration,
        ReviewId = evidence?.ReviewId, ReviewerUserId = evidence?.ReviewerUserId
      };
    }).ToList();
    var openNotes = (await ReviewNotesService.OpenNoteIdsAsync(db, actor.FirmId, engagementId, ct)).Count;
    var findings = await db.Findings.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId).OrderBy(x => x.CreatedAt).ToListAsync(ct);
    var differenceRows = await db.AuditDifferences.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId).ToListAsync(ct);
    var unadjustedDifferences = differenceRows
      .GroupBy(x => x.Currency, StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Key, StringComparer.Ordinal)
      .Select(g =>
      {
        var open = g.Where(x => !x.Corrected).ToList();
        return new DifferenceCurrencySummary(g.Key.ToUpperInvariant(), open.Count,
          MoneyPolicy.Normalize(open.Sum(x => Math.Abs(x.Amount))), MoneyPolicy.Normalize(open.Sum(x => x.Amount)),
          g.Count(x => x.CorrectionState == AuditDifferenceCorrectionStates.Proposed),
          g.Count(x => x.CorrectionState == AuditDifferenceCorrectionStates.Agreed),
          g.Count(x => x.CorrectionState == AuditDifferenceCorrectionStates.Rejected),
          g.Count(x => x.CorrectionState is AuditDifferenceCorrectionStates.AppliedInReporting
            or AuditDifferenceCorrectionStates.ReportedPostedExternally or AuditDifferenceCorrectionStates.VerifiedReflected));
      }).ToList();
    var confirmations = await ConfirmationRowsAsync(db, actor.FirmId, engagementId, ct);
    var outstandingConfirmations = confirmations.Count(c => c.Status != AuditConfirmationStatuses.Closed);
    // The report-release blocking count: critical cases without a returned and independently evaluated
    // response, which stays blocking even after alternative-only closure (STE-REM-08).
    var criticalConfirmations = confirmations.Count(c => c.Critical && !c.ReturnedEvaluatedResponse);
    var varianceRows = await db.AnalyticalReviewVarianceInvestigations.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId)
      .OrderBy(x => x.RecordedAt)
      .Select(x => new { x.AccountArea, x.PeriodReference, x.DifferenceAmount, x.Currency, x.Conclusion,
        x.ReviewedByUserId, x.ReviewedAt, x.ReviewedRevision, x.Revision })
      .ToListAsync(ct);
    var unresolvedVariances = varianceRows
      .Where(x => x.Conclusion == VarianceInvestigationConclusions.Unexplained ||
        !AuditFieldworkService.IsCurrentReviewedBasis(x.ReviewedByUserId, x.ReviewedAt, x.ReviewedRevision, x.Revision))
      .Select(x => new UnresolvedVariance(x.AccountArea, x.PeriodReference, x.DifferenceAmount, x.Currency, x.Conclusion))
      .ToList();
    var gc = GoingConcernAssessmentSelection.Select(await db.GoingConcernAssessments.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId).ToListAsync(ct)).Assessment;
    var currentGoingConcern = gc is null ? null : new
    {
      gc.Id,
      gc.Revision,
      gc.Conclusion,
      Reviewed = AuditFieldworkService.IsCurrentReviewedBasis(gc.ReviewedByUserId, gc.ReviewedAt,
        gc.ReviewedRevision, gc.Revision)
    };
    var completion = await AuditFieldworkService.EvaluateCompletionForAuthorizedScopeAsync(db, actor.FirmId, engagement.PracticeClientId, engagementId, ct);
    return new(client.CommercialName ?? client.LegalName, engagement.PeriodEnd, materiality,
      routing.Succeeded ? routing.Value!.Select(r => (object)new { r.RiskId, r.Area, r.Band, r.PartnerCleared }).ToList() : [],
      redAreas,
      procedures, openNotes, findings, unadjustedDifferences,
      outstandingConfirmations, criticalConfirmations,
      confirmations.Select(c => (object)new { c.CaseId, c.Status, c.Critical }).ToList(), currentGoingConcern, unresolvedVariances,
      completion.Succeeded ? completion.Value!.Blockers : ["completion:unavailable"],
      differenceRows.Where(x => x.CorrectionState is not null || x.ProposedJournalId is not null)
        .OrderBy(x => x.Currency, StringComparer.Ordinal).ThenBy(x => x.Id)
        .Select(x => new AdjustmentLine(x.Currency.ToUpperInvariant(), MoneyPolicy.Normalize(x.Amount), x.CorrectionState ?? "NOT_RECORDED",
          x.ProposedJournalId, x.ProposedJournalRevision)).ToList(),
      await AuditSamplingEvidence.DigestAsync(db, actor.FirmId, engagement.PracticeClientId, engagementId, ct));
  }

  private static string Digest(object value) => Hashing.Sha256Hex(JsonSerializer.Serialize(value));

  /// <summary>
  /// The exact outstanding critical set, identified the same way the holding letter stores it. A null digest means nothing
  /// is outstanding. Used to tell whether the latest holding letter still describes the current blockers.
  /// </summary>
  internal static async Task<(string? Digest, int Count)> CurrentOutstandingCriticalAsync(IAuditSphereDbContext db, Guid firmId, Guid engagementId, CancellationToken ct)
  {
    var critical = (await ConfirmationRowsAsync(db, firmId, engagementId, ct)).Where(c => c.Critical && !c.ReturnedEvaluatedResponse).ToList();
    return critical.Count == 0 ? (null, 0) : (Digest(critical.Select(c => new { c.CaseId, c.Status })), critical.Count);
  }

  private static string FactsDigest(Facts facts)
  {
    var basis = new { facts.Materiality, facts.Risks, facts.RedAreas, facts.Procedures, facts.OpenReviewNotes,
      Findings = facts.Findings.Select(f => new { f.Id, f.FindingType, f.Corrected, f.MonetaryAmount, f.ManagementResponse, f.Status,
        f.LetterDesignatedAt, f.LetterRecommendation }),
      facts.UnadjustedDifferences, facts.UnresolvedVariances, facts.Confirmations, facts.GoingConcern, facts.Blockers };
    return facts.SamplingEvidenceDigest is null ? Digest(basis) : Digest(new { basis, facts.SamplingEvidenceDigest });
  }

  internal sealed record DeliverableMeta(Guid Id, Guid FirmId, Guid ClientId, Guid EngagementId, string Kind, int Version,
    string InputDigest, string InputSummaryJson, Guid? SignedFromDeliverableId, string ContentSha256, Guid CreatedByUserId,
    DateTimeOffset CreatedAt);

  /// <summary>True while the facts a deliverable was generated from are unchanged (a signed copy follows its source).</summary>
  public static Task<bool> IsCurrentAsync(IAuditSphereDbContext db, ActorContext actor, AuditDeliverable deliverable, CancellationToken ct = default) =>
    IsCurrentAsync(db, actor, ToMeta(deliverable), ct);

  private static async Task<bool> IsCurrentAsync(IAuditSphereDbContext db, ActorContext actor, DeliverableMeta deliverable, CancellationToken ct)
  {
    var client = actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase);
    if (deliverable.FirmId != actor.FirmId || !(await AuthorizationDecision.AuthorizeAsync(db, actor,
        new(actor.FirmId, deliverable.ClientId, deliverable.EngagementId, client ? ["ClientUser"] : ReaderRoles, InternalOnly: !client), ct)).Succeeded) return false;
    return await IsCurrentForAuthorizedScopeAsync(db, actor, deliverable, ct);
  }

  internal static Task<bool> IsCurrentForAuthorizedScopeAsync(IAuditSphereDbContext db, ActorContext actor, AuditDeliverable deliverable, CancellationToken ct) =>
    IsCurrentForAuthorizedScopeAsync(db, actor, ToMeta(deliverable), ct);

  internal static async Task<bool> IsCurrentForAuthorizedScopeAsync(IAuditSphereDbContext db, ActorContext actor, DeliverableMeta deliverable, CancellationToken ct)
  {
    if (deliverable.SignedFromDeliverableId is { } source)
      return await db.AuditDeliverables.AsNoTracking().Where(x => x.Id == source && x.FirmId == deliverable.FirmId &&
          x.EngagementId == deliverable.EngagementId)
        .Select(x => new DeliverableMeta(x.Id, x.FirmId, x.ClientId, x.EngagementId, x.Kind, x.Version,
          x.InputDigest, x.InputSummaryJson, x.SignedFromDeliverableId, x.ContentSha256, x.CreatedByUserId, x.CreatedAt))
        .SingleOrDefaultAsync(ct) is { } unsigned && await IsCurrentForAuthorizedScopeAsync(db, actor, unsigned, ct);
    var latest = await db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == deliverable.FirmId && x.EngagementId == deliverable.EngagementId &&
      x.Kind == deliverable.Kind && x.SignedFromDeliverableId == null).MaxAsync(x => (int?)x.Version, ct);
    if (latest != deliverable.Version) return false;
    return deliverable.InputDigest == await ExpectedDigestAsync(db, actor, deliverable.EngagementId, deliverable.Kind, ct);
  }

  private static DeliverableMeta ToMeta(AuditDeliverable deliverable) => new(
    deliverable.Id, deliverable.FirmId, deliverable.ClientId, deliverable.EngagementId, deliverable.Kind, deliverable.Version,
    deliverable.InputDigest, deliverable.InputSummaryJson, deliverable.SignedFromDeliverableId, deliverable.ContentSha256,
    deliverable.CreatedByUserId, deliverable.CreatedAt);

  private static async Task<string> ExpectedDigestAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, string kind, CancellationToken ct)
  {
    var facts = FactsDigest(await FactsAsync(db, actor, engagementId, ct));
    if (kind != DeliverableKinds.IndependentAuditorsReport) return facts;
    var opinion = await CurrentOpinionForAuthorizedScopeAsync(db, actor, engagementId, ct);
    return Digest(new { facts, Opinion = opinion?.Id });
  }

  // ── Summary Review Memorandum (3.3-03) ────────────────────────────────────────────────────────────

  public static async Task<CommandResult<Guid>> GenerateSummaryReviewMemorandumAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId,
    string recommendations, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(recommendations) || recommendations.Length > 8000)
      return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "Write the reviewer's recommendations for the Partner.");
    var auth = await AuthorizeAsync(db, actor, engagementId, ["Manager", "Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, engagementId, ct);
    auth = await AuthorizeAsync(db, actor, engagementId, ["Manager", "Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, engagementId, "generate Summary Review Memorandum", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return CommandResult<Guid>.Fail(writable.ErrorCode!, writable.Message!);
    }
    var generated = await CompileSummaryAsync(db, actor, engagementId, recommendations, ct);
    if (generated.Succeeded) await tx.CommitAsync(ct);
    return generated;
  }

  /// <summary>Called within the authorized final workprogramme review transaction. Compiles facts, never an audit opinion.</summary>
  internal static async Task CompileAfterFinalReviewAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct)
  {
    var applicable = db.AuditProcedures.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
      x.ApplicabilityStatus == AuditApplicabilityStatuses.Applicable);
    if (!await applicable.AnyAsync(ct) || await applicable.AnyAsync(x => x.Status != AuditProcedureStatuses.Reviewed, ct)) return;
    // The final automatic SRM handoff requires a current independent Manager approval of all applied
    // workprogrammes (STE 4.3.3, STE-REM-05): the approval must postdate the latest applicable
    // procedure review, otherwise reviewed facts changed after it was recorded.
    var latestReviewAt = await db.AuditProcedureReviews.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId)
      .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
      .Select(x => (DateTimeOffset?)x.CreatedAt).FirstOrDefaultAsync(ct);
    var approval = await db.AuditWorkprogramManagerApprovals.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId)
      .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    if (approval is null || latestReviewAt is not null && approval.CreatedAt < latestReviewAt) return;
    var facts = await FactsAsync(db, actor, engagementId, ct);
    var digest = FactsDigest(facts);
    if (await db.AuditDeliverables.AnyAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
      x.Kind == DeliverableKinds.SummaryReviewMemorandum && x.InputDigest == digest, ct)) return;
    var comments = await db.AuditProcedureReviews.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
      x.Decision == AuditProcedureReviewDecisions.Reviewed && x.Comment != null).OrderBy(x => x.CreatedAt).Select(x => x.Comment!).ToListAsync(ct);
    var recommendation = comments.Count == 0
      ? "Automatically compiled after all applicable workprogrammes were reviewed. No reviewer recommendation was recorded; human Partner clearance is still required."
      : "Recorded reviewer comments:\n" + string.Join("\n", comments);
    await CompileSummaryAsync(db, actor, engagementId, recommendation, ct);
  }

  private static string Amount(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);

  /// <summary>Factual gross/net presentation with SAD/PM comparison where an approved basis exists; never a materiality conclusion.</summary>
  private static string DifferenceComparison(DifferenceCurrencySummary difference, MaterialitySummary? materiality)
  {
    if (materiality is null) return "Unavailable: no Partner-approved materiality is current.";
    if (string.IsNullOrEmpty(materiality.Currency) || !string.Equals(materiality.Currency, difference.Currency, StringComparison.OrdinalIgnoreCase))
      return $"Unavailable: no approved translation basis between {difference.Currency} and " +
        (string.IsNullOrEmpty(materiality.Currency) ? "the materiality currency" : $"{materiality.Currency}") + ".";
    var comparison = $"Gross {Amount(difference.UncorrectedGross)} vs SAD {Amount(materiality.ClearlyTrivialThreshold)} and PM {Amount(materiality.OverallMateriality)}; " +
      $"net {Amount(difference.UncorrectedNet)} vs PM {Amount(materiality.OverallMateriality)}.";
    if (difference.UncorrectedGross > materiality.OverallMateriality) return comparison + " Gross exceeds PM.";
    if (difference.UncorrectedGross > materiality.ClearlyTrivialThreshold) return comparison + " Gross exceeds SAD.";
    return comparison;
  }

  private static async Task<CommandResult<Guid>> CompileSummaryAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId,
    string recommendations, CancellationToken ct)
  {
    var facts = await FactsAsync(db, actor, engagementId, ct);
    var differenceRows = facts.UnadjustedDifferences
      .Select(d => (IReadOnlyList<string>)[$"{d.Currency}", d.UncorrectedCount.ToString(CultureInfo.InvariantCulture),
        Amount(d.UncorrectedGross), Amount(d.UncorrectedNet), DifferenceComparison(d, facts.Materiality)]).ToList();
    var adjustmentLines = facts.UnadjustedDifferences
      .Where(d => d.ProposedAdjustments + d.AgreedAdjustments + d.RejectedAdjustments + d.AppliedAdjustments > 0)
      .Select(d => $"{d.Currency}: proposed {d.ProposedAdjustments}, agreed {d.AgreedAdjustments}, rejected {d.RejectedAdjustments}, applied {d.AppliedAdjustments}.")
      .ToList();
    // Each recorded adjustment, not only the per-currency counts: amount, correction state and the journal it is linked to.
    var adjustmentRows = facts.Adjustments.Select(a => (IReadOnlyList<string>)[a.Currency, Amount(a.Amount), a.CorrectionState,
      a.JournalId is { } journal ? $"{journal} (revision {a.JournalRevision})" : "No journal recorded"]).ToList();
    var sections = new List<DocumentSection>
    {
      new("Engagement", [$"Client: {facts.Client}. Period ended {facts.PeriodEnd}."]),
      new("Materiality", facts.Materiality is { } mat
        ? [$"Planning materiality (PM): {Amount(mat.OverallMateriality)}{(mat.Currency is { } c ? $" {c}" : "")}. Tolerable error (TE): {Amount(mat.PerformanceMateriality)}. " +
           $"Clearly trivial threshold (SAD): {Amount(mat.ClearlyTrivialThreshold)}. Benchmark source: {mat.BenchmarkSource}.",
          "PM is planning materiality, TE is tolerable error, and SAD is the clearly trivial threshold used to summarise uncorrected differences."]
        : ["No Partner-approved materiality is current. SAD/PM comparisons below are unavailable; professional conclusions cannot rely on a materiality comparison."]),
      new("Key risk areas", facts.Risks.Count == 0 ? ["No risks recorded."] : [], facts.Risks.Count == 0 ? null
        : new DocumentTable(["Risk", "Band", "Partner review"], facts.Risks.Select(r => { var j = JsonSerializer.SerializeToElement(r);
          return (IReadOnlyList<string>)[j.GetProperty("Area").GetString() ?? "", j.GetProperty("Band").GetString() ?? "not assessed", j.GetProperty("PartnerCleared").GetBoolean() ? "Cleared" : "Open"]; }).ToList())),
      new("Red areas", facts.RedAreas.Count == 0 ? ["No risk area is currently banded Red."]
        : [$"The following risk areas are banded Red and require Audit Manager execution with mandatory Engagement Partner review: {string.Join(", ", facts.RedAreas)}."]),
      new("Work performed", [$"{facts.Procedures.Count} applicable procedures; {facts.Procedures.Count(p => JsonSerializer.SerializeToElement(p).GetProperty("Satisfied").GetBoolean())} current independently reviewed; {facts.OpenReviewNotes} open review note(s)."]),
      new("Procedure evidence state", facts.Procedures.Count == 0 ? ["No applicable procedures are in scope."] : [], facts.Procedures.Count == 0 ? null
        : new DocumentTable(["Procedure", "Evidence state", "Result", "Review"], facts.Procedures.Select(p => { var j = JsonSerializer.SerializeToElement(p);
          return (IReadOnlyList<string>)[j.GetProperty("SourceProcedureId").GetString() ?? "", j.GetProperty("EvidenceState").GetString() ?? "",
            j.TryGetProperty("ResultRevision", out var revision) && revision.ValueKind == JsonValueKind.Number ? $"revision {revision.GetInt64()}" : "no current result",
            j.TryGetProperty("ReviewId", out var review) && review.ValueKind == JsonValueKind.String ? "independently reviewed" : "review outstanding"]; }).ToList())),
      new("Uncorrected differences", facts.UnadjustedDifferences.Count == 0
        ? ["No uncorrected differences are recorded in the audit documentation. This states the documented position; it is not a conclusion that misstatements are absent or immaterial."]
        : [], facts.UnadjustedDifferences.Count == 0 ? null
        : new DocumentTable(["Currency", "Count", "Gross", "Net (signed)", "SAD/PM comparison"], differenceRows)),
      new("Adjusting journal entries", adjustmentLines.Count == 0
        ? ["No recorded difference is linked to an adjusting journal entry. Adjustment decisions remain the responsible team's human judgment."]
        : adjustmentLines, adjustmentRows.Count == 0 ? null
        : new DocumentTable(["Currency", "Difference (signed)", "Correction state", "Journal reference"], adjustmentRows)),
      new("Significant variances", facts.UnresolvedVariances.Count == 0 ? ["No unresolved analytical-review variance investigations are recorded."] : [],
        facts.UnresolvedVariances.Count == 0 ? null
        : new DocumentTable(["Area", "Period", "Difference", "Currency", "Conclusion"],
          facts.UnresolvedVariances.Select(v => (IReadOnlyList<string>)[v.AccountArea, v.PeriodReference, Amount(v.DifferenceAmount), v.Currency, v.Conclusion]).ToList())),
      new("Confirmations", [$"{facts.ConfirmationsOutstanding} confirmation(s) are outstanding, of which {facts.ConfirmationsCriticalOutstanding} are critical; " +
        $"{facts.Confirmations.Count - facts.ConfirmationsOutstanding} are closed. Outstanding critical confirmations block report release."]),
      new("Unresolved issues", facts.Blockers.Count == 0 ? ["None: every completion gate is satisfied."] : facts.Blockers.ToList()),
      new("Reviewer recommendations", [recommendations.Trim()])
    };
    return await StoreAsync(db, actor, engagementId, DeliverableKinds.SummaryReviewMemorandum, FactsDigest(facts),
      new { facts.Blockers, facts.OpenReviewNotes, Recommendations = recommendations.Trim() }, facts.Client, sections, null, null, ct);
  }

  // ── Partner clearance (3.3-04) ────────────────────────────────────────────────────────────────────

  public static async Task<CommandResult<Guid>> PartnerClearAsync(IAuditSphereDbContext db, ActorContext actor, Guid srmId, string keyRiskAreasComment,
    string notesComment, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(keyRiskAreasComment) || string.IsNullOrWhiteSpace(notesComment))
      return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "Record the Partner's review of key risk areas and of the financial-statement notes.");
    var srm = await db.AuditDeliverables.AsNoTracking().SingleOrDefaultAsync(x => x.Id == srmId && x.FirmId == actor.FirmId && x.Kind == DeliverableKinds.SummaryReviewMemorandum, ct);
    if (srm is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizePartnerAsync(db, actor, srm.EngagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, srm.EngagementId, ct);
    auth = await AuthorizePartnerAsync(db, actor, srm.EngagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, srm.EngagementId, "record Partner completion clearance", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return CommandResult<Guid>.Fail(writable.ErrorCode!, writable.Message!);
    }
    if (!await IsCurrentAsync(db, actor, srm, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale, "The work changed after this memorandum; generate a current Summary Review Memorandum first.");
    var facts = await FactsAsync(db, actor, srm.EngagementId, ct);
    var blocking = facts.Blockers.Where(b => !b.StartsWith("confirmation:", StringComparison.Ordinal)).ToList();
    if (blocking.Count > 0)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, $"Prior review stages are incomplete: {string.Join(", ", blocking.Take(8))}.");
    var clearance = new PartnerCompletionClearance
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = srm.ClientId, EngagementId = srm.EngagementId, SummaryReviewMemorandumId = srm.Id,
      KeyRiskAreasComment = keyRiskAreasComment.Trim(), FinancialStatementNotesComment = notesComment.Trim(), PartnerUserId = actor.UserId, ClearedAt = DateTimeOffset.UtcNow
    };
    db.PartnerCompletionClearances.Add(clearance);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(clearance.Id);
  }

  // ── Opinion (4.1-04) ──────────────────────────────────────────────────────────────────────────────

  public static async Task<CommandResult<Guid>> DecideOpinionAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, string opinionType,
    string? focusArea, string? basisText, CancellationToken ct = default)
  {
    var type = (opinionType ?? string.Empty).Trim().ToUpperInvariant();
    if (!AuditOpinionTypes.All.Contains(type)) return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "Choose Clean, Qualified, Adverse or Disclaimer.");
    if (type != AuditOpinionTypes.Unmodified &&
        (string.IsNullOrWhiteSpace(focusArea) || focusArea.Trim().Length > 200 ||
         string.IsNullOrWhiteSpace(basisText) || basisText.Trim().Length > 4000))
      return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid,
        "A modified opinion needs an affected area of up to 200 characters and a basis of up to 4,000 characters.");
    var auth = await AuthorizePartnerAsync(db, actor, engagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, engagementId, ct);
    auth = await AuthorizePartnerAsync(db, actor, engagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, engagementId, "record audit opinion", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return CommandResult<Guid>.Fail(writable.ErrorCode!, writable.Message!);
    }
    var clearance = await CurrentClearanceAsync(db, actor, engagementId, ct);
    if (clearance is null) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Partner clearance of a current Summary Review Memorandum is required before the opinion.");
    OpinionFsliOption? selectedArea = null;
    if (type != AuditOpinionTypes.Unmodified)
    {
      var choices = await AffectedFinancialStatementAreasAsync(db, actor, engagementId, ct);
      var matching = choices.Where(x => x.Id.ToString("D") == focusArea?.Trim() || x.Name == focusArea?.Trim() || x.Code == focusArea?.Trim()).Take(2).ToList();
      if (matching.Count != 1) return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "Select one affected FSLI from the approved reporting taxonomy; free-text or ambiguous areas are not accepted.");
      selectedArea = matching[0];
    }
    var decision = new AuditOpinionDecision
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = clearance.ClientId, EngagementId = engagementId, PartnerClearanceId = clearance.Id, OpinionType = type,
      FocusArea = selectedArea?.Name, AffectedTaxonomyNodeId = selectedArea?.Id,
      BasisText = type == AuditOpinionTypes.Unmodified ? null : basisText!.Trim(), DecidedByUserId = actor.UserId, DecidedAt = DateTimeOffset.UtcNow
    };
    db.AuditOpinionDecisions.Add(decision);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(decision.Id);
  }

  /// <summary>Opinion paragraphs for each opinion type, with the Partner's basis injected where the type requires it.</summary>
  public static IReadOnlyList<DocumentSection> OpinionSections(AuditOpinionDecision opinion, string client, string periodEnd)
  {
    var statements = $"the financial statements of {client} for the period ended {periodEnd}";
    return opinion.OpinionType switch
    {
      AuditOpinionTypes.Qualified =>
      [
        new("Qualified Opinion", [$"In our opinion, except for the effects of the matter described in the Basis for Qualified Opinion section of our report, {statements} present fairly, in all material respects, the financial position and performance in accordance with the applicable financial reporting framework."]),
        new("Basis for Qualified Opinion", [$"Focus area: {opinion.FocusArea}.", opinion.BasisText!, "We conducted our audit in accordance with International Standards on Auditing. We believe that the audit evidence we have obtained is sufficient and appropriate to provide a basis for our qualified opinion."])
      ],
      AuditOpinionTypes.Adverse =>
      [
        new("Adverse Opinion", [$"In our opinion, because of the significance of the matter described in the Basis for Adverse Opinion section of our report, {statements} do not present fairly the financial position and performance in accordance with the applicable financial reporting framework."]),
        new("Basis for Adverse Opinion", [$"Focus area: {opinion.FocusArea}.", opinion.BasisText!])
      ],
      AuditOpinionTypes.Disclaimer =>
      [
        new("Disclaimer of Opinion", [$"We do not express an opinion on {statements}. Because of the significance of the matter described in the Basis for Disclaimer of Opinion section of our report, we have not been able to obtain sufficient appropriate audit evidence to provide a basis for an audit opinion."]),
        new("Basis for Disclaimer of Opinion", [$"Focus area: {opinion.FocusArea}.", opinion.BasisText!])
      ],
      _ =>
      [
        new("Opinion", [$"In our opinion, {statements} present fairly, in all material respects, the financial position and performance in accordance with the applicable financial reporting framework."]),
        new("Basis for Opinion", ["We conducted our audit in accordance with International Standards on Auditing. We believe that the audit evidence we have obtained is sufficient and appropriate to provide a basis for our opinion."])
      ]
    };
  }

  // ── Report trio and holding letter (4.1-01, 3.4-02) ───────────────────────────────────────────────

  public static async Task<CommandResult<ReportAttempt>> GenerateReportAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, string kind, CancellationToken ct = default)
  {
    kind = (kind ?? string.Empty).Trim().ToUpperInvariant();
    if (kind is not (DeliverableKinds.AuditFindingsReport or DeliverableKinds.ManagementLetter or DeliverableKinds.IndependentAuditorsReport or DeliverableKinds.RepresentationLetter))
      return CommandResult<ReportAttempt>.Fail(ErrorCodes.AuditPlanning.Invalid, "Unsupported deliverable.");
    var auth = await AuthorizeAsync(db, actor, engagementId, PreparerRoles, ct);
    if (!auth.Succeeded) return CommandResult<ReportAttempt>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, engagementId, ct);
    auth = await AuthorizeAsync(db, actor, engagementId, PreparerRoles, ct);
    if (!auth.Succeeded) return CommandResult<ReportAttempt>.Fail(auth.ErrorCode!, auth.Message!);
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, engagementId, $"generate {DeliverableKinds.Title(kind)}", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return CommandResult<ReportAttempt>.Fail(writable.ErrorCode!, writable.Message!);
    }
    var facts = await FactsAsync(db, actor, engagementId, ct);
    var digest = FactsDigest(facts);
    List<DocumentSection> sections;
    string? signature = null;
    switch (kind)
    {
      case DeliverableKinds.AuditFindingsReport:
        sections =
        [
          new("Scope", [$"Findings arising from our audit of {facts.Client} for the period ended {facts.PeriodEnd}."]),
          new("Findings", facts.Findings.Count == 0 ? ["No findings were recorded."] : [], facts.Findings.Count == 0 ? null
            : new DocumentTable(["Type", "Impact", "Amount", "Corrected", "Status"], facts.Findings.Select(f => (IReadOnlyList<string>)[f.FindingType, f.ImpactDescription,
              f.MonetaryAmount?.ToString("N2", CultureInfo.InvariantCulture) ?? "", f.Corrected ? "Yes" : "No", f.Status]).ToList(), [2])),
          new("Uncorrected differences", facts.UnadjustedDifferences.Count == 0
            ? ["No uncorrected differences are recorded in the audit documentation."]
            : [], facts.UnadjustedDifferences.Count == 0 ? null
            : new DocumentTable(["Currency", "Count", "Gross", "Net (signed)"], facts.UnadjustedDifferences.Select(d =>
              (IReadOnlyList<string>)[$"{d.Currency}", d.UncorrectedCount.ToString(CultureInfo.InvariantCulture), Amount(d.UncorrectedGross), Amount(d.UncorrectedNet)]).ToList()))
        ];
        break;
      case DeliverableKinds.ManagementLetter:
        var designated = facts.Findings.Where(f => f.LetterDesignatedAt is not null).ToList();
        var incomplete = designated.Where(f => string.IsNullOrWhiteSpace(f.ImpactDescription) || string.IsNullOrWhiteSpace(f.LetterRecommendation)).ToList();
        if (incomplete.Count > 0)
          return CommandResult<ReportAttempt>.Fail(ErrorCodes.GateBlocked,
            $"{incomplete.Count} designated matter(s) lack an impact description or a recommendation. Complete or un-designate them before the management letter can be generated.");
        sections =
        [
          new("Purpose", ["This letter sets out matters that came to our attention during the audit and management's responses. It is not a complete list of all weaknesses that may exist."]),
          new("Matters and management responses", designated.Count == 0 ? ["No matters were designated for the management letter."] : [], designated.Count == 0 ? null
            : new DocumentTable(["Matter", "Impact", "Recommendation", "Management response"], designated.Select(f => (IReadOnlyList<string>)[f.FindingType, f.ImpactDescription,
              f.LetterRecommendation!, f.ManagementResponse ?? "Awaiting response"]).ToList()))
        ];
        break;
      case DeliverableKinds.RepresentationLetter:
        var recordedDifferences = facts.UnadjustedDifferences.Count == 0
          ? "No uncorrected misstatements were recorded in the audit documentation at the date of this letter."
          : "Uncorrected misstatements recorded in the audit documentation: " + string.Join("; ",
              facts.UnadjustedDifferences.Select(d => $"{d.Currency} gross {Amount(d.UncorrectedGross)}, net {Amount(d.UncorrectedNet)}")) + ".";
        sections =
        [
          new("Representations", [$"We confirm, to the best of our knowledge and belief, the following representations made to you in connection with your audit of the financial statements of {facts.Client} for the period ended {facts.PeriodEnd}.",
            "We have fulfilled our responsibilities for the preparation of the financial statements in accordance with the applicable framework.",
            "We have provided you with all relevant information and access, and all transactions have been recorded and reflected in the financial statements.",
            recordedDifferences,
            "In management's opinion, the effects of uncorrected misstatements are immaterial, individually and in aggregate, to the financial statements taken as a whole."])
        ];
        signature = "Signed on behalf of management";
        break;
      default:
        var opinion = await CurrentOpinionAsync(db, actor, engagementId, ct);
        if (opinion is null)
          return CommandResult<ReportAttempt>.Fail(ErrorCodes.GateBlocked, "Record the Partner's opinion on a current clearance before the Independent Auditor's Report.");
        // The specification's literal critical-unreturned rule (STE-REM-08): a case that remains Critical
        // without its current returned and independently evaluated response keeps holding the report,
        // regardless of alternative-only closure or a later criticality reassessment.
        var critical = (await ConfirmationRowsAsync(db, actor.FirmId, engagementId, ct)).Where(c => c.Critical && !c.ReturnedEvaluatedResponse).ToList();
        if (critical.Count > 0)
        {
          var holding = await StoreAsync(db, actor, engagementId, DeliverableKinds.HoldingLetter, Digest(critical.Select(c => new { c.CaseId, c.Status })), new { Outstanding = critical.Count },
            facts.Client,
            [
              new("Status of the audit", [$"Our audit of {facts.Client} for the period ended {facts.PeriodEnd} cannot be completed and our report cannot be issued until the following critical third-party confirmations are received and evaluated."]),
              new("Outstanding confirmations", [], new DocumentTable(["Type", "Respondent", "Amount", "Status", "Days since dispatch"],
                critical.Select(c => (IReadOnlyList<string>)[c.Type, c.Respondent, c.BookedAmount.ToString("N2", CultureInfo.InvariantCulture), c.Monitoring, c.DaysSinceDispatch?.ToString(CultureInfo.InvariantCulture) ?? "not dispatched"]).ToList(), [2]))
            ], null, null, ct);
          var dispatch = await HoldingLetterDispatch.QueueAsync(db, actor.FirmId, engagementId, holding.Value, critical.Count, ct);
          await tx.CommitAsync(ct);
          return CommandResult<ReportAttempt>.Ok(new(null, holding.Value,
            $"The Independent Auditor's Report is held: {critical.Count} critical confirmation(s) remain without a returned and independently evaluated response. A Pending Confirmation / Holding Letter was generated. {dispatch.Message}"));
        }
        sections = [.. OpinionSections(opinion, facts.Client, facts.PeriodEnd),
          new("Responsibilities", ["Management is responsible for the preparation of the financial statements. Our responsibility is to express an opinion on them based on our audit."])];
        digest = Digest(new { facts = digest, Opinion = opinion.Id });
        signature = "Engagement Partner";
        break;
    }
    var stored = await StoreAsync(db, actor, engagementId, kind, digest, new { facts.Blockers.Count }, facts.Client, sections, signature, null, ct);
    if (!stored.Succeeded) return CommandResult<ReportAttempt>.Fail(stored.ErrorCode!, stored.Message!);
    await tx.CommitAsync(ct);
    return CommandResult<ReportAttempt>.Ok(new(stored.Value, null, $"{DeliverableKinds.Title(kind)} generated."));
  }

  // ── PNG signatures (4.1-03) ───────────────────────────────────────────────────────────────────────

  public static async Task<CommandResult<Guid>> RegisterSignatureAsync(IAuditSphereDbContext db, ActorContext actor, byte[] png, CancellationToken ct = default)
  {
    if (png.Length == 0 || png.Length > MaxSignatureBytes) return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "Upload a PNG signature of at most 512 KB.");
    if (AuditDeliverableRenderer.ReadPngSize(png) is not { } size || size.Width is < 50 or > 2000 || size.Height is < 20 or > 1000 || !AuditDeliverableRenderer.IsRenderablePng(png))
      return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "The file is not a PNG image of a usable signature size.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, RequiredRoles: ["Partner"], InternalOnly: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var now = DateTimeOffset.UtcNow;
    foreach (var old in await db.SignatureSpecimens.Where(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId && x.RevokedAt == null).ToListAsync(ct))
      old.RevokedAt = now;
    var specimen = new SignatureSpecimen
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, UserId = actor.UserId, PngContent = png, Sha256 = Hashing.Sha256Hex(png),
      WidthPixels = size.Width, HeightPixels = size.Height, RegisteredAt = now
    };
    db.SignatureSpecimens.Add(specimen);
    await db.SaveChangesAsync(ct);
    return CommandResult<Guid>.Ok(specimen.Id);
  }

  /// <summary>
  /// The deciding Engagement Partner signs the current report. The signature image and seal are always applied; when
  /// the host supplies a report-signing certificate the PDF is also certificate-signed (ADR-0016), and a required or
  /// configured certificate that cannot be used blocks signing instead of falling back to the image alone.
  /// </summary>
  public static async Task<CommandResult<Guid>> SignIndependentReportAsync(IAuditSphereDbContext db, ActorContext actor, Guid reportId, CancellationToken ct = default,
    IReportSigningCredentialSource? signing = null)
  {
    var report = await db.AuditDeliverables.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reportId && x.FirmId == actor.FirmId &&
      x.Kind == DeliverableKinds.IndependentAuditorsReport && x.SignedFromDeliverableId == null, ct);
    if (report is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizePartnerAsync(db, actor, report.EngagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, report.EngagementId, ct);
    auth = await AuthorizePartnerAsync(db, actor, report.EngagementId, ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, report.EngagementId, "sign the independent auditor's report", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // persist the recorded refused attempt before refusing
      return CommandResult<Guid>.Fail(writable.ErrorCode!, writable.Message!);
    }
    // The current critical set is rechecked at signing: a critical confirmation without its returned and
    // independently evaluated response blocks the signature even after alternative-only closure or a
    // later criticality reassessment (STE-REM-08).
    var unreturnedCritical = (await ConfirmationRowsAsync(db, actor.FirmId, report.EngagementId, ct)).Where(c => c.Critical && !c.ReturnedEvaluatedResponse).ToList();
    if (unreturnedCritical.Count > 0)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
        $"{unreturnedCritical.Count} critical confirmation(s) remain without a returned and independently evaluated response; the report cannot be signed. Issue the holding letter and obtain the response first.");
    if (!await IsCurrentAsync(db, actor, report, ct)) return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale, "This report version is no longer current; generate it again.");
    var opinion = await CurrentOpinionAsync(db, actor, report.EngagementId, ct);
    if (opinion is null || opinion.DecidedByUserId != actor.UserId)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Only the Partner who decided the opinion signs the report.");
    if (await db.SignatureApplications.AnyAsync(x => x.FirmId == actor.FirmId && x.SourceDeliverableId == report.Id, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict, "This report version is already signed.");
    var eqr = await db.EqrCases.AsNoTracking().FirstOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == report.EngagementId, ct);
    if (eqr is not null)
    {
      var concurrence = await CurrentEqrDecisionAsync(db, actor.FirmId, eqr, ct);
      if (eqr.Status != "CONCURRED" || concurrence is null || concurrence.Status != "CONCURRED")
        return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked,
          $"Engagement quality review (EQR) status is {eqr.Status}; a current retained concurrence is required before signing the independent auditor's report.");
      if (!EqrDecisionMatchesReportBasis(concurrence, report))
        return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
          "The EQR concurrence was recorded against different completion or report evidence; re-review the current basis before signing.");
    }
    var gate = await ClientGateAsync(db, actor, report.EngagementId, ct);
    if (gate is not null) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, gate);
    var specimen = await db.SignatureSpecimens.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.UserId == actor.UserId && x.RevokedAt == null, ct);
    if (specimen is null) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Register your PNG signature first.");
    var seal = await db.FirmSealSpecimens.AsNoTracking().Where(x => x.FirmId == actor.FirmId).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
    if (seal is null) return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Register the approved firm seal before signing the final report.");
    var partner = await db.Users.AsNoTracking().SingleAsync(x => x.Id == actor.UserId, ct);
    var facts = await FactsAsync(db, actor, report.EngagementId, ct);
    var sections = OpinionSections(opinion, facts.Client, facts.PeriodEnd).Append(new DocumentSection("Responsibilities",
      ["Management is responsible for the preparation of the financial statements. Our responsibility is to express an opinion on them based on our audit."])).ToList();
    var credential = ReportCertificateSigning.Resolve(signing, DateTimeOffset.UtcNow);
    if (!credential.Succeeded) return CommandResult<Guid>.Fail(credential.ErrorCode!, credential.Message!);
    using var certificate = credential.Value;
    var evidence = certificate is null ? null : ReportCertificateSigning.Evidence(certificate);
    var signed = await StoreAsync(db, actor, report.EngagementId, DeliverableKinds.IndependentAuditorsReport, report.InputDigest,
      new { SignedFrom = report.Id, Specimen = specimen.Sha256, Seal = seal.Id, SealHash = seal.Sha256, CertificateThumbprintSha256 = evidence?.ThumbprintSha256 },
      facts.Client, sections, "Engagement Partner", new DeliverableSignature(specimen.PngContent, specimen.WidthPixels, specimen.HeightPixels, partner.DisplayName, "Engagement Partner",
        DateOnly.FromDateTime(DateTime.UtcNow)), ct, signedFrom: report, firmSeal: seal.PngContent, certificate: certificate,
      signingReason: $"Independent auditor's report signed by {partner.DisplayName}, Engagement Partner");
    if (!signed.Succeeded) return signed;
    var signedDoc = await db.AuditDeliverables.SingleAsync(x => x.Id == signed.Value, ct);
    await AuditSphereOps.Application.Records.FileFreezeService.ScheduleAsync(db, signedDoc, signedDoc.CreatedAt, ct);
    db.SignatureApplications.Add(new SignatureApplication
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, EngagementId = report.EngagementId, SpecimenId = specimen.Id, SourceDeliverableId = report.Id,
      SignedDeliverableId = signed.Value, SignedByUserId = actor.UserId, SignedAt = DateTimeOffset.UtcNow,
      SignatureKind = evidence is null ? ReportSignatureKinds.Visual : ReportSignatureKinds.Certificate,
      CertificateSubject = evidence?.Subject, CertificateIssuer = evidence?.Issuer, CertificateSerialNumber = evidence?.SerialNumber,
      CertificateThumbprintSha256 = evidence?.ThumbprintSha256, CertificateNotAfter = evidence?.NotAfter
    });
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return signed;
  }

  public static async Task<CommandResult<EqrReviewBasis>> GetEqrReviewBasisAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var auth = await AuthorizeAsync(db, actor, engagementId, ["Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<EqrReviewBasis>.Fail(auth.ErrorCode!, auth.Message!);
    if (db.Database.CurrentTransaction is not null)
      return CommandResult<EqrReviewBasis>.Fail(ErrorCodes.GateBlocked, "EQR review requires an independent read snapshot.");
    EqrReviewBasis basis;
    await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      auth = await AuthorizeAsync(db, actor, engagementId, ["Partner", "Administrator"], ct);
      if (!auth.Succeeded) return CommandResult<EqrReviewBasis>.Fail(auth.ErrorCode!, auth.Message!);
      if (await db.EngagementStaffAssignments.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId &&
          x.EngagementId == engagementId && x.UserId == actor.UserId && x.RevokedAt == null &&
          x.StaffingLevel == Domain.Practice.StaffingLevels.EngagementPartner, ct))
        return CommandResult<EqrReviewBasis>.Fail(ErrorCodes.ScopeDenied, "The Engagement Partner cannot perform the independent Engagement Quality Review.");
      var eqr = await db.EqrCases.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct);
      if (eqr is not null && eqr.EqrPartnerUserId != Guid.Empty && eqr.EqrPartnerUserId != actor.UserId &&
          !(await AuthorizeAsync(db, actor, engagementId, ["Administrator"], ct)).Succeeded)
        return CommandResult<EqrReviewBasis>.Fail(ErrorCodes.ScopeDenied, "Only the assigned EQR Partner or Administrator can review this case.");
      var facts = await ExpectedDigestAsync(db, actor, engagementId, DeliverableKinds.IndependentAuditorsReport, ct);
      var report = await db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
          x.Kind == DeliverableKinds.IndependentAuditorsReport && x.SignedFromDeliverableId == null)
        .OrderByDescending(x => x.Version).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
      basis = new(eqr?.Revision ?? 0, facts, report?.Id, report?.ContentSha256);
      await tx.CommitAsync(ct);
    }
    auth = await AuthorizeAsync(db, actor, engagementId, ["Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<EqrReviewBasis>.Fail(auth.ErrorCode!, auth.Message!);
    var currentCase = await db.EqrCases.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct);
    if (await db.EngagementStaffAssignments.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId &&
          x.EngagementId == engagementId && x.UserId == actor.UserId && x.RevokedAt == null &&
          x.StaffingLevel == Domain.Practice.StaffingLevels.EngagementPartner, ct) ||
        (currentCase is not null && currentCase.EqrPartnerUserId != Guid.Empty && currentCase.EqrPartnerUserId != actor.UserId &&
          !(await AuthorizeAsync(db, actor, engagementId, ["Administrator"], ct)).Succeeded))
      return CommandResult<EqrReviewBasis>.Fail(ErrorCodes.ScopeDenied, "EQR review access changed.");
    return CommandResult<EqrReviewBasis>.Ok(basis);
  }

  public static async Task<CommandResult<Guid>> RecordEqrDecisionAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, RecordEqrDecisionRequest request,
    CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    var status = (request.Status ?? string.Empty).Trim().ToUpperInvariant();
    if (status is not ("CONCURRED" or "CHANGES_REQUESTED" or "IN_PROGRESS"))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Invalid EQR status decision.");
    if (!Guid.TryParseExact(request.RequestKey?.Trim(), "D", out var requestKey) || requestKey == Guid.Empty)
      return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "A canonical request identity is required.");
    if (request.ExpectedCaseRevision < 0)
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale, "The expected EQR case revision is invalid.");
    var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
    if (notes is { Length: > 8000 })
      return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "EQR notes are too long.");

    var auth = await AuthorizeAsync(db, actor, engagementId, ["Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);

    var isEngagementPartner = await db.EngagementStaffAssignments.AsNoTracking().AnyAsync(x =>
      x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.UserId == actor.UserId &&
      x.RevokedAt == null && x.StaffingLevel == Domain.Practice.StaffingLevels.EngagementPartner, ct);
    if (isEngagementPartner)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "The Engagement Partner cannot perform the independent Engagement Quality Review.");

    static bool Sha(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    if (!Sha(request.ExpectedFactsDigest) || (request.ExpectedReportDeliverableId.HasValue != (request.ExpectedReportSha256 is not null)) ||
        (request.ExpectedReportDeliverableId == Guid.Empty) || (request.ExpectedReportSha256 is not null && !Sha(request.ExpectedReportSha256)))
      return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "The exact reviewed evidence basis is required.");

    if (status == "CONCURRED" && !request.FindingsDiscussed)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Findings must be discussed before EQR concurrence.");
    if (status == "CONCURRED" && (!request.ExpectedReportDeliverableId.HasValue || request.ExpectedReportSha256 is null))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "A current unsigned independent auditor's report is required before EQR concurrence.");
    if (status == "CHANGES_REQUESTED" && notes is null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "Explain the required changes.");

    if (db.Database.CurrentTransaction is not null)
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "EQR decisions require an independent serializable transaction.");
    var digest = Hashing.Sha256Hex(JsonSerializer.Serialize(new { Namespace = "eqr-decision-v1", actor.FirmId, engagementId }));
    var lockKey = unchecked((long)Convert.ToUInt64(digest[..16], 16));
    // Wait for the engagement decision lock before opening the serializable transaction.
    // At SERIALIZABLE, the first SELECT fixes the transaction snapshot; waiting for an
    // xact lock inside the transaction could therefore authorize against pre-wait grants.
    await using var decisionLock = await AcquireEqrDecisionLockAsync(db, lockKey, ct);
    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
    auth = await AuthorizeAsync(db, actor, engagementId, ["Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    if (await db.EngagementStaffAssignments.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId &&
        x.EngagementId == engagementId && x.UserId == actor.UserId && x.RevokedAt == null &&
        x.StaffingLevel == Domain.Practice.StaffingLevels.EngagementPartner, ct))
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "The Engagement Partner cannot perform the independent Engagement Quality Review.");

    var assigned = await db.EqrCases.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct);
    if (assigned is not null && assigned.EqrPartnerUserId != Guid.Empty && assigned.EqrPartnerUserId != actor.UserId &&
        !(await AuthorizeAsync(db, actor, engagementId, ["Administrator"], ct)).Succeeded)
      return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Only the assigned EQR Partner or Administrator can record the EQR decision.");

    // An exact replay returns the original retained decision even after later
    // decisions advanced the case; a reused identity with changed intent conflicts.
    // The prefix distinguishes requests that actually supplied a reviewed basis from legacy provenance.
    var rawKey = requestKey.ToString("D");
    var reviewedKey = "v2:" + rawKey;
    var replay = await db.EqrDecisions.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.EngagementId == engagementId && (x.RequestKey == rawKey || x.RequestKey == reviewedKey), ct);
    if (replay is not null)
    {
      if (replay.RequestKey != reviewedKey || replay.DecidedByUserId != actor.UserId || replay.Status != status ||
          replay.Notes != notes || replay.FindingsDiscussed != request.FindingsDiscussed ||
          replay.Revision - 1 != request.ExpectedCaseRevision || replay.ReviewedFactsDigest != request.ExpectedFactsDigest ||
          replay.ReviewedReportDeliverableId != request.ExpectedReportDeliverableId || replay.ReviewedReportSha256 != request.ExpectedReportSha256)
        return CommandResult<Guid>.Fail(ErrorCodes.IdempotencyConflict,
          "This EQR request identity is already bound to a different decision intent.");
      if (tx is not null) await tx.CommitAsync(ct);
      return CommandResult<Guid>.Ok(replay.Id);
    }

    // Replay above is read-only; new professional decisions must respect the engagement freeze and holds.
    var writable = await FileFreezeService.RequireWritableAsync(db, actor, engagementId, "record EQR decision", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // retain the frozen-write refusal
      return CommandResult<Guid>.Fail(writable.ErrorCode!, writable.Message!);
    }
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor,
      new AuthorizationRequest(actor.FirmId, EngagementId: engagementId, RequiredRoles: ["Partner", "Administrator"],
        InternalOnly: true, RequireProfessionalWork: true), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);

    var reviewedFactsDigest = await ExpectedDigestAsync(db, actor, engagementId, DeliverableKinds.IndependentAuditorsReport, ct);
    var reviewedReport = await db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.EngagementId == engagementId && x.Kind == DeliverableKinds.IndependentAuditorsReport &&
        x.SignedFromDeliverableId == null)
      .OrderByDescending(x => x.Version).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    if (reviewedFactsDigest != request.ExpectedFactsDigest || reviewedReport?.Id != request.ExpectedReportDeliverableId ||
        reviewedReport?.ContentSha256 != request.ExpectedReportSha256)
      return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale, "The reviewed EQR evidence changed; review the current basis before deciding.");
    var eqr = await db.EqrCases.FromSqlInterpolated($"""
      SELECT * FROM eqr_cases WHERE firm_id = {actor.FirmId} AND engagement_id = {engagementId} FOR UPDATE
      """).SingleOrDefaultAsync(ct);
    if (eqr is null)
    {
      if (request.ExpectedCaseRevision != 0)
        return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
          "No EQR case exists at the expected revision; refresh before deciding.");
      var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == engagementId, ct);
      if (engagement is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Engagement unavailable.");
      eqr = new EqrCase
      {
        Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = engagement.PracticeClientId,
        EngagementId = engagementId, EqrPartnerUserId = actor.UserId, CreatedAt = DateTimeOffset.UtcNow,
        Revision = 0, CurrentDecisionRevision = 0
      };
      db.EqrCases.Add(eqr);
    }
    else
    {
      if (request.ExpectedCaseRevision != eqr.Revision)
        return CommandResult<Guid>.Fail(ErrorCodes.GenerationStale,
          "The EQR case changed after review; refresh and record the decision again.");
      if (eqr.EqrPartnerUserId != Guid.Empty && eqr.EqrPartnerUserId != actor.UserId &&
          !(await AuthorizeAsync(db, actor, engagementId, ["Administrator"], ct)).Succeeded)
        return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied,
          "Only the assigned EQR Partner or Administrator can record the EQR decision.");
    }

    var decision = new EqrDecision
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = eqr.ClientId, EngagementId = engagementId,
      EqrCaseId = eqr.Id, Revision = eqr.Revision + 1, Status = status, Notes = notes,
      FindingsDiscussed = request.FindingsDiscussed, DecidedByUserId = actor.UserId, DecidedAt = DateTimeOffset.UtcNow,
      ReviewedFactsDigest = reviewedFactsDigest, ReviewedReportDeliverableId = reviewedReport?.Id,
      ReviewedReportSha256 = reviewedReport?.ContentSha256, RequestKey = reviewedKey,
      PreviousDecisionId = eqr.CurrentDecisionId
    };
    db.EqrDecisions.Add(decision);
    eqr.Status = status;
    eqr.Notes = notes;
    eqr.FindingsDiscussed = request.FindingsDiscussed;
    eqr.Revision = decision.Revision;
    eqr.CurrentDecisionId = decision.Id;
    eqr.CurrentDecisionRevision = decision.Revision;
    if (status == "CONCURRED")
    {
      eqr.ConcurrenceDate = DateOnly.FromDateTime(DateTime.UtcNow);
      eqr.CompletedAt = DateTimeOffset.UtcNow;
    }
    else
    {
      eqr.ConcurrenceDate = null;
      eqr.CompletedAt = null;
    }

    await db.SaveChangesAsync(ct);
    if (tx is not null) await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(decision.Id);
  }

  internal static bool EqrDecisionMatchesReportBasis(EqrDecision decision, DeliverableMeta report) =>
    decision.ReviewedFactsDigest == report.InputDigest &&
    decision.ReviewedReportDeliverableId == report.Id && decision.ReviewedReportSha256 == report.ContentSha256;

  internal static bool EqrDecisionMatchesReportBasis(EqrDecision decision, AuditDeliverable report) =>
    decision.ReviewedFactsDigest == report.InputDigest &&
    decision.ReviewedReportDeliverableId == report.Id && decision.ReviewedReportSha256 == report.ContentSha256;

  private sealed class EqrDecisionLockLease(IAuditSphereDbContext db, long lockKey) : IAsyncDisposable
  {
    public async ValueTask DisposeAsync()
    {
      try
      {
        var released = await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({lockKey}) AS \"Value\"")
          .SingleAsync(CancellationToken.None);
        if (!released) throw new InvalidOperationException("The EQR decision advisory lock was not held by its owning connection.");
      }
      finally
      {
        await db.Database.CloseConnectionAsync();
      }
    }
  }

  private static async Task<EqrDecisionLockLease> AcquireEqrDecisionLockAsync(
    IAuditSphereDbContext db, long lockKey, CancellationToken ct)
  {
    await db.Database.OpenConnectionAsync(ct);
    try
    {
      await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock({lockKey})", ct);
      return new EqrDecisionLockLease(db, lockKey);
    }
    catch
    {
      // Cancellation can race with lock acquisition: the server may have acquired the
      // session lock even though the client did not receive the command result.
      try
      {
        await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({lockKey}) AS \"Value\"")
          .SingleAsync(CancellationToken.None);
      }
      catch { /* Closing the connection below remains the final cleanup boundary. */ }
      await db.Database.CloseConnectionAsync();
      throw;
    }
  }

  internal static async Task<EqrDecision?> CurrentEqrDecisionAsync(IAuditSphereDbContext db, Guid firmId, EqrCase eqr,
    CancellationToken ct)
  {
    if (eqr.CurrentDecisionId is not { } decisionId || eqr.Revision < 1 ||
        eqr.CurrentDecisionRevision != eqr.Revision)
      return null;
    return await db.EqrDecisions.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == firmId &&
      x.ClientId == eqr.ClientId && x.EngagementId == eqr.EngagementId && x.EqrCaseId == eqr.Id &&
      x.Id == decisionId && x.Revision == eqr.CurrentDecisionRevision, ct);
  }

  // ── Client review cycle (4.1-02) ──────────────────────────────────────────────────────────────────

  public static async Task<CommandResult<Guid>> ShareWithClientAsync(IAuditSphereDbContext db, ActorContext actor, Guid deliverableId, CancellationToken ct = default)
  {
    var deliverable = await db.AuditDeliverables.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deliverableId && x.FirmId == actor.FirmId, ct);
    if (deliverable is null || deliverable.Kind is DeliverableKinds.SummaryReviewMemorandum) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeAsync(db, actor, deliverable.EngagementId, ["Manager", "Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, deliverable.EngagementId, ct);
    auth = await AuthorizeAsync(db, actor, deliverable.EngagementId, ["Manager", "Partner", "Administrator"], ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, deliverable.EngagementId, "share a deliverable with the client", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return CommandResult<Guid>.Fail(writable.ErrorCode!, writable.Message!);
    }
    var existing = await db.ClientDeliverableReviews.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.DeliverableId == deliverableId, ct);
    if (existing is not null) return CommandResult<Guid>.Ok(existing.Id);
    var review = new ClientDeliverableReview
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = deliverable.ClientId, EngagementId = deliverable.EngagementId, DeliverableId = deliverableId,
      SharedByUserId = actor.UserId, SharedAt = DateTimeOffset.UtcNow
    };
    db.ClientDeliverableReviews.Add(review);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(review.Id);
  }

  public static async Task<CommandResult<Guid>> CommentAsync(IAuditSphereDbContext db, ActorContext actor, Guid reviewId, Guid requestId, string body, CancellationToken ct = default)
  {
    if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(body) || body.Length > 4000) return CommandResult<Guid>.Fail(ErrorCodes.AuditPlanning.Invalid, "A comment and request identity are required.");
    var canonicalBody = body.Trim();
    var requestHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonicalBody))).ToLowerInvariant();
    var review = await db.ClientDeliverableReviews.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reviewId && x.FirmId == actor.FirmId, ct);
    if (review is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var fromClient = actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase);
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, review.ClientId, review.EngagementId,
      fromClient ? ["ClientUser"] : ReaderRoles, InternalOnly: !fromClient), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    var prior = await db.ClientDeliverableComments.AsNoTracking().SingleOrDefaultAsync(x =>
      x.FirmId == actor.FirmId && x.AuthorUserId == actor.UserId && x.RequestId == requestId, ct);
    if (prior is not null)
      return prior.ReviewId == reviewId && prior.RequestSha256 == requestHash
        ? CommandResult<Guid>.Ok(prior.Id)
        : CommandResult<Guid>.Fail("idempotency.conflict", "This request identity was already used for different comment content or target.");
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, review.EngagementId, ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, review.ClientId, review.EngagementId,
      fromClient ? ["ClientUser"] : ReaderRoles, InternalOnly: !fromClient), ct);
    if (!auth.Succeeded) return CommandResult<Guid>.Fail(auth.ErrorCode!, auth.Message!);
    review = await db.ClientDeliverableReviews.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reviewId && x.FirmId == actor.FirmId, ct);
    if (review is null) return CommandResult<Guid>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, review.EngagementId, "comment on a shared deliverable", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return CommandResult<Guid>.Fail(writable.ErrorCode!, writable.Message!);
    }
    if (review.AcknowledgedAt is not null) return CommandResult<Guid>.Fail(ErrorCodes.ProtectedState, "The document was already acknowledged.");
    var comment = new ClientDeliverableComment { Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ReviewId = reviewId, Body = canonicalBody, AuthorUserId = actor.UserId, FromClient = fromClient, CreatedAt = DateTimeOffset.UtcNow, RequestId = requestId, RequestSha256 = requestHash };
    db.ClientDeliverableComments.Add(comment);
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult<Guid>.Ok(comment.Id);
  }

  public static async Task<CommandResult> ResolveCommentAsync(IAuditSphereDbContext db, ActorContext actor, Guid commentId, string resolution, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(resolution)) return CommandResult.Fail(ErrorCodes.AuditPlanning.Invalid, "Explain how the comment was resolved.");
    var comment = await db.ClientDeliverableComments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == commentId && x.FirmId == actor.FirmId, ct);
    if (comment is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var review = await db.ClientDeliverableReviews.AsNoTracking().SingleAsync(x => x.Id == comment.ReviewId, ct);
    var auth = await AuthorizeAsync(db, actor, review.EngagementId, PreparerRoles, ct);
    if (!auth.Succeeded) return auth;
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, review.EngagementId, ct);
    auth = await AuthorizeAsync(db, actor, review.EngagementId, PreparerRoles, ct);
    if (!auth.Succeeded) return auth;
    comment = await db.ClientDeliverableComments.SingleOrDefaultAsync(x => x.Id == commentId && x.FirmId == actor.FirmId, ct);
    if (comment is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    review = await db.ClientDeliverableReviews.AsNoTracking().SingleOrDefaultAsync(x => x.Id == comment.ReviewId && x.FirmId == actor.FirmId, ct);
    if (review is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, review.EngagementId, "resolve a deliverable comment", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return writable;
    }
    if (comment.ResolvedAt is not null) return CommandResult.Ok();
    comment.ResolvedAt = DateTimeOffset.UtcNow;
    comment.ResolvedByUserId = actor.UserId;
    comment.Resolution = resolution.Trim();
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  /// <summary>Client management acknowledges the exact shared version (its SHA-256 is recorded).</summary>
  public static async Task<CommandResult> AcknowledgeAsync(IAuditSphereDbContext db, ActorContext actor, Guid reviewId, string sha256, CancellationToken ct = default)
  {
    var selected = await db.ClientDeliverableReviews.AsNoTracking().SingleOrDefaultAsync(x => x.Id == reviewId && x.FirmId == actor.FirmId, ct);
    if (selected is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, selected.ClientId, selected.EngagementId, ["ClientUser"]), ct);
    if (!auth.Succeeded) return auth;
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, selected.EngagementId, ct);
    auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, selected.ClientId, selected.EngagementId, ["ClientUser"]), ct);
    if (!auth.Succeeded) return auth;
    var review = await db.ClientDeliverableReviews.SingleOrDefaultAsync(x => x.Id == reviewId && x.FirmId == actor.FirmId, ct);
    if (review is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, review.EngagementId, "acknowledge a shared deliverable", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return writable;
    }
    var deliverable = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == review.DeliverableId, ct);
    if (!string.Equals(deliverable.ContentSha256, sha256?.Trim(), StringComparison.OrdinalIgnoreCase))
      return CommandResult.Fail(ErrorCodes.GenerationStale, "The acknowledged document does not match the shared version.");
    if (await db.ClientDeliverableComments.AnyAsync(x => x.ReviewId == reviewId && x.ResolvedAt == null, ct))
      return CommandResult.Fail(ErrorCodes.GateBlocked, "Open comments must be resolved before acknowledgement.");
    if (review.AcknowledgedAt is not null) return CommandResult.Ok();
    review.AcknowledgedAt = DateTimeOffset.UtcNow;
    review.AcknowledgedByUserId = actor.UserId;
    review.AcknowledgedSha256 = deliverable.ContentSha256;
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  /// <summary>Signing gate: the latest representation letter acknowledged by the client, and no open client comments on any shared deliverable.</summary>
  private static async Task<string?> ClientGateAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct)
  {
    var firmId = actor.FirmId;
    var letter = await db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == firmId && x.EngagementId == engagementId && x.Kind == DeliverableKinds.RepresentationLetter)
      .OrderByDescending(x => x.Version)
      .Select(x => new DeliverableMeta(x.Id, x.FirmId, x.ClientId, x.EngagementId, x.Kind, x.Version,
        x.InputDigest, x.InputSummaryJson, x.SignedFromDeliverableId, x.ContentSha256, x.CreatedByUserId, x.CreatedAt))
      .FirstOrDefaultAsync(ct);
    if (letter is null) return "Generate the management representation letter and have client management acknowledge it first.";
    if (!await IsCurrentForAuthorizedScopeAsync(db, actor, letter, ct)) return "The representation letter is stale; generate and obtain a signed current version.";
    var ack = await db.ClientDeliverableReviews.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == firmId && x.DeliverableId == letter.Id, ct);
    if (ack?.AcknowledgedSha256 != letter.ContentSha256) return "Client management has not acknowledged the current representation letter.";
    if (!await db.SignedRepresentationLetters.AnyAsync(x => x.FirmId == firmId && x.DeliverableId == letter.Id &&
        x.DeliverableSha256 == letter.ContentSha256 && db.RepresentationLetterVerifications.Any(v => v.FirmId == firmId && v.SignedLetterId == x.Id), ct))
      return "Upload the management-signed PDF of the current representation letter and have the Engagement Partner verify its signature and completeness.";
    var reviewIds = db.ClientDeliverableReviews.Where(x => x.FirmId == firmId && x.EngagementId == engagementId).Select(x => x.Id);
    return await db.ClientDeliverableComments.AnyAsync(x => reviewIds.Contains(x.ReviewId) && x.ResolvedAt == null, ct)
      ? "Resolve the client's open comments on the shared drafts first." : null;
  }

  // ── Confirmations dashboard and criticality (3.4-01) ──────────────────────────────────────────────

  public static async Task<CommandResult> SetConfirmationCriticalityAsync(IAuditSphereDbContext db, ActorContext actor, Guid caseId, bool critical, string rationale, CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(rationale) || rationale.Length > 4000)
      return CommandResult.Fail(ErrorCodes.AuditPlanning.Invalid, "Explain why the confirmation is (or is not) critical to the report in 4000 characters or fewer.");
    var confirmation = await db.AuditConfirmationCases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId && x.FirmId == actor.FirmId, ct);
    if (confirmation is null) return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var auth = await AuthorizeAsync(db, actor, confirmation.EngagementId, ["Manager", "Partner", "Administrator"], ct);
    if (!auth.Succeeded) return auth;
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    await LockDeliverableEngagementAsync(db, actor.FirmId, confirmation.EngagementId, ct);
    auth = await AuthorizeAsync(db, actor, confirmation.EngagementId, ["Manager", "Partner", "Administrator"], ct);
    if (!auth.Succeeded) return auth;
    var writable = await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(db, actor, confirmation.EngagementId, "set confirmation criticality", ct);
    if (!writable.Succeeded)
    {
      await tx.CommitAsync(ct); // preserve the recorded refused attempt before refusing
      return writable;
    }
    db.ConfirmationCriticalities.Add(new ConfirmationCriticality
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ConfirmationCaseId = caseId, Critical = critical, Rationale = rationale.Trim(), SetByUserId = actor.UserId, SetAt = DateTimeOffset.UtcNow
    });
    await db.SaveChangesAsync(ct);
    await tx.CommitAsync(ct);
    return CommandResult.Ok();
  }

  public static Task<CommandResult<IReadOnlyList<ConfirmationDashboardRow>>> ConfirmationDashboardAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default) =>
    ConfirmationDashboardCoreAsync(db, actor, engagementId, null, ct);

  // Deterministic observation seam only; public commands still record real dispatch time.
  internal static Task<CommandResult<IReadOnlyList<ConfirmationDashboardRow>>> ConfirmationDashboardAtAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, DateTimeOffset asOf, CancellationToken ct = default) =>
    ConfirmationDashboardCoreAsync(db, actor, engagementId, asOf, ct);

  private static async Task<CommandResult<IReadOnlyList<ConfirmationDashboardRow>>> ConfirmationDashboardCoreAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, DateTimeOffset? asOf, CancellationToken ct)
  {
    var auth = await AuthorizeAsync(db, actor, engagementId, ReaderRoles, ct);
    return auth.Succeeded
      ? CommandResult<IReadOnlyList<ConfirmationDashboardRow>>.Ok(await ConfirmationRowsAsync(db, actor.FirmId, engagementId, ct, asOf))
      : CommandResult<IReadOnlyList<ConfirmationDashboardRow>>.Fail(auth.ErrorCode!, auth.Message!);
  }

  /// <summary>Monitoring is derived from recorded status and dispatch time; external response capture stays with the approved channel.</summary>
  private static async Task<List<ConfirmationDashboardRow>> ConfirmationRowsAsync(IAuditSphereDbContext db, Guid firmId, Guid engagementId, CancellationToken ct, DateTimeOffset? asOf = null)
  {
    var cases = await db.AuditConfirmationCases.AsNoTracking().Where(x => x.FirmId == firmId && x.EngagementId == engagementId).OrderBy(x => x.AreaCode).ThenBy(x => x.Respondent).ToListAsync(ct);
    var ids = cases.Select(x => x.Id).ToArray();
    var criticality = (await db.ConfirmationCriticalities.AsNoTracking().Where(x => ids.Contains(x.ConfirmationCaseId)).ToListAsync(ct))
      .GroupBy(x => x.ConfirmationCaseId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.SetAt).First());
    var responses = await db.AuditConfirmationResponses.AsNoTracking().Where(x => ids.Contains(x.ConfirmationCaseId)).ToListAsync(ct);
    var now = asOf ?? DateTimeOffset.UtcNow;
    return cases.Select(c =>
    {
      int? days = c.DispatchedAt is { } sent ? (int)(now - sent).TotalDays : null;
      var monitoring = c.Status switch
      {
        AuditConfirmationStatuses.Closed => "CLOSED",
        AuditConfirmationStatuses.ResponseReceived => "RESPONSE_RECEIVED",
        AuditConfirmationStatuses.AlternativeRequired or AuditConfirmationStatuses.NoResponse => "ALTERNATIVE_PROCEDURES",
        AuditConfirmationStatuses.Dispatched when days >= AlternativeProcedureDays => "ALTERNATIVE_PROCEDURES_DUE",
        AuditConfirmationStatuses.Dispatched when days >= FollowUpDays => "FOLLOW_UP_DUE",
        AuditConfirmationStatuses.Dispatched => "AWAITING_RESPONSE",
        _ => "NOT_DISPATCHED"
      };
      var c2 = criticality.GetValueOrDefault(c.Id);
      // Returned-response evidence, independent evaluation, criticality and workflow closure are
      // distinct facts (STE-REM-08): the flag is true only for the current response revision that was
      // returned (Agreed/Difference) and independently evaluated by another reviewer.
      var latestResponse = responses.Where(x => x.ConfirmationCaseId == c.Id).OrderByDescending(x => x.Revision).FirstOrDefault();
      var returnedEvaluated = latestResponse is not null &&
        latestResponse.Decision is AuditConfirmationDecisions.Agreed or AuditConfirmationDecisions.Difference &&
        latestResponse.ReviewedByUserId is not null && latestResponse.ReviewedAt is not null &&
        latestResponse.ReviewedByUserId != latestResponse.CreatedByUserId;
      return new ConfirmationDashboardRow(c.Id, TypeLabel(c.AreaCode), c.Respondent, c.BookedAmount, c.Currency, c.Status, monitoring, days, c2?.Critical ?? false, c2?.Rationale, returnedEvaluated);
    }).ToList();
  }

  private static string TypeLabel(string area) => area.ToUpperInvariant() switch
  {
    var a when a.Contains("BANK") || a.Contains("CASH") => "Bank",
    var a when a.Contains("RECEIV") || a.Contains("DEBTOR") || a.Contains("AR") => "Debtor",
    var a when a.Contains("INVENT") || a.Contains("STOCK") => "Inventory",
    var a when a.Contains("PAYAB") || a.Contains("CREDITOR") => "Creditor",
    var a when a.Contains("LEGAL") => "Legal",
    _ => area
  };

  // ── Downloads and client view ─────────────────────────────────────────────────────────────────────

  /// <summary>Staff on the engagement may download any deliverable; a client user only one shared with their client and engagement.</summary>
  public static async Task<CommandResult<AuditDeliverable>> GetForDownloadAsync(IAuditSphereDbContext db, ActorContext actor, Guid deliverableId, CancellationToken ct = default)
  {
    var deliverable = await db.AuditDeliverables.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deliverableId && x.FirmId == actor.FirmId, ct);
    if (deliverable is null) return CommandResult<AuditDeliverable>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    if (actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase))
    {
      var shared = await db.ClientDeliverableReviews.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId && x.DeliverableId == deliverableId, ct);
      var auth = shared ? await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, deliverable.ClientId, deliverable.EngagementId, ["ClientUser"]), ct)
        : CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
      return auth.Succeeded ? CommandResult<AuditDeliverable>.Ok(deliverable) : CommandResult<AuditDeliverable>.Fail(auth.ErrorCode!, auth.Message!);
    }
    var staff = await AuthorizeAsync(db, actor, deliverable.EngagementId, ReaderRoles, ct);
    return staff.Succeeded ? CommandResult<AuditDeliverable>.Ok(deliverable) : CommandResult<AuditDeliverable>.Fail(staff.ErrorCode!, staff.Message!);
  }

  public sealed record SharedDeliverableView(Guid ReviewId, Guid DeliverableId, string Kind, string Title, int Version, string ContentSha256, DateTimeOffset SharedAt,
    DateTimeOffset? AcknowledgedAt, IReadOnlyList<ClientDeliverableComment> Comments);

  /// <summary>Deliverables shared with the client for one engagement, for either side of the review loop.</summary>
  public static async Task<IReadOnlyList<SharedDeliverableView>> SharedAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == engagementId && x.FirmId == actor.FirmId, ct);
    if (engagement is null) return [];
    var client = actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase);
    var auth = await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagementId,
      client ? ["ClientUser"] : ReaderRoles, InternalOnly: !client), ct);
    if (!auth.Succeeded) return [];
    var shared = await (
      from review in db.ClientDeliverableReviews.AsNoTracking()
      join deliverable in db.AuditDeliverables.AsNoTracking()
        on new { review.FirmId, review.ClientId, review.EngagementId, DeliverableId = review.DeliverableId }
        equals new { deliverable.FirmId, deliverable.ClientId, deliverable.EngagementId, DeliverableId = deliverable.Id }
      where review.FirmId == actor.FirmId && review.ClientId == engagement.PracticeClientId && review.EngagementId == engagementId
      orderby review.SharedAt descending
      select new
      {
        Review = review,
        DeliverableId = deliverable.Id,
        deliverable.Kind,
        deliverable.Version,
        deliverable.ContentSha256
      }).ToListAsync(ct);
    var reviewIds = shared.Select(x => x.Review.Id).ToArray();
    var comments = await db.ClientDeliverableComments.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && reviewIds.Contains(x.ReviewId)).OrderBy(x => x.CreatedAt).ToListAsync(ct);
    return shared.Select(x => new SharedDeliverableView(x.Review.Id, x.DeliverableId, x.Kind, DeliverableKinds.Title(x.Kind),
      x.Version, x.ContentSha256, x.Review.SharedAt, x.Review.AcknowledgedAt,
      comments.Where(c => c.ReviewId == x.Review.Id).ToList())).ToList();
  }

  // ── Listing and plumbing ──────────────────────────────────────────────────────────────────────────

  private sealed record DeliverableListRow(Guid Id, string Kind, int Version,
    string InputDigest, Guid? SignedFromDeliverableId, string ContentSha256, DateTimeOffset CreatedAt);

  public static async Task<IReadOnlyList<DeliverableView>> ListAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    if (!(await AuthorizeAsync(db, actor, engagementId, ReaderRoles, ct)).Succeeded) return [];
    var rows = await db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId)
      .OrderBy(x => x.Kind).ThenByDescending(x => x.Version).ThenByDescending(x => x.CreatedAt)
      .Select(x => new DeliverableListRow(x.Id, x.Kind, x.Version,
        x.InputDigest, x.SignedFromDeliverableId, x.ContentSha256, x.CreatedAt)).ToListAsync(ct);
    var signedIds = rows.Where(x => x.SignedFromDeliverableId is not null).Select(x => x.Id).ToList();
    var applications = await db.SignatureApplications.AsNoTracking().Where(x => x.FirmId == actor.FirmId && signedIds.Contains(x.SignedDeliverableId))
      .ToDictionaryAsync(x => x.SignedDeliverableId, ct);

    // This request already holds every deliverable for the exact authorized engagement. Reuse that bounded
    // metadata projection for source links and latest versions, and calculate the shared factual digest once.
    var rowsById = rows.ToDictionary(x => x.Id);
    var latestVersions = rows.Where(x => x.SignedFromDeliverableId is null)
      .GroupBy(x => x.Kind, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Max(row => row.Version), StringComparer.Ordinal);
    var currentKinds = rows.Where(x => x.SignedFromDeliverableId is null && x.Kind != DeliverableKinds.HoldingLetter &&
        latestVersions[x.Kind] == x.Version)
      .Select(x => x.Kind).Distinct(StringComparer.Ordinal).ToArray();
    var expectedDigests = new Dictionary<string, string>(StringComparer.Ordinal);
    if (currentKinds.Length > 0)
    {
      var facts = FactsDigest(await FactsAsync(db, actor, engagementId, ct));
      AuditOpinionDecision? opinion = null;
      if (currentKinds.Contains(DeliverableKinds.IndependentAuditorsReport, StringComparer.Ordinal))
        opinion = await CurrentOpinionForAuthorizedScopeAsync(db, actor, engagementId, ct);
      foreach (var kind in currentKinds)
        expectedDigests[kind] = kind == DeliverableKinds.IndependentAuditorsReport
          ? Digest(new { facts, Opinion = opinion?.Id })
          : facts;
    }

    var currentById = new Dictionary<Guid, bool>();
    var checking = new HashSet<Guid>();
    bool IsCurrent(DeliverableListRow row)
    {
      if (currentById.TryGetValue(row.Id, out var cached)) return cached;
      if (!checking.Add(row.Id)) return false;
      var current = row.SignedFromDeliverableId is { } sourceId
        ? rowsById.TryGetValue(sourceId, out var source) && IsCurrent(source)
        : latestVersions.TryGetValue(row.Kind, out var latest) && latest == row.Version &&
          expectedDigests.TryGetValue(row.Kind, out var expected) && row.InputDigest == expected;
      checking.Remove(row.Id);
      currentById[row.Id] = current;
      return current;
    }

    var result = new List<DeliverableView>();
    foreach (var row in rows)
    {
      applications.TryGetValue(row.Id, out var application);
      result.Add(new(row.Id, row.Kind, DeliverableKinds.Title(row.Kind), row.Version, row.SignedFromDeliverableId is not null,
        row.Kind == DeliverableKinds.HoldingLetter || IsCurrent(row), row.ContentSha256, row.CreatedAt,
        application?.SignatureKind ?? ReportSignatureKinds.None, application?.CertificateSubject));
    }
    return result;
  }

  /// <summary>
  /// Re-checks the stored signed report against its own certificate signature and against the certificate recorded at
  /// signing. It reports whether the bytes are unchanged; it does not assess whether the certificate is trusted.
  /// </summary>
  public static async Task<CommandResult<ReportSignatureCheck>> VerifyReportSignatureAsync(IAuditSphereDbContext db, ActorContext actor, Guid deliverableId, CancellationToken ct = default)
  {
    var report = await db.AuditDeliverables.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deliverableId && x.FirmId == actor.FirmId &&
      x.Kind == DeliverableKinds.IndependentAuditorsReport && x.SignedFromDeliverableId != null, ct);
    if (report is null || !(await AuthorizeAsync(db, actor, report.EngagementId, ReaderRoles, ct)).Succeeded)
      return CommandResult<ReportSignatureCheck>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    var application = await db.SignatureApplications.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.SignedDeliverableId == report.Id, ct);
    if (application is null) return CommandResult<ReportSignatureCheck>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
    return CommandResult<ReportSignatureCheck>.Ok(CheckReportSignature(report, application));
  }

  internal static ReportSignatureCheck CheckReportSignature(AuditDeliverable report, SignatureApplication application)
  {
    if (Hashing.Sha256Hex(report.Content) != report.ContentSha256)
      return new(application.SignatureKind, ReportSignatureStates.Altered, null, null, "The stored report no longer matches the hash recorded when it was issued.");
    var check = ReportSignatureVerifier.Verify(report.Content);
    if (application.SignatureKind != ReportSignatureKinds.Certificate)
      return new(application.SignatureKind, ReportSignatureStates.NotCertificateSigned, null, null,
        "This report carries the signature image and firm seal only. It matches its recorded hash, but the document itself is not tamper-evident.");
    if (check.State == ReportSignatureStates.Valid && check.ThumbprintSha256 != application.CertificateThumbprintSha256)
      return new(application.SignatureKind, ReportSignatureStates.Altered, check.Subject, check.ThumbprintSha256,
        "The report is signed by a different certificate from the one recorded when the Partner signed.");
    return new(application.SignatureKind, check.State, check.Subject ?? application.CertificateSubject, check.ThumbprintSha256, check.Message);
  }

  public static async Task<PartnerCompletionClearance?> CurrentClearanceAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default) =>
    (await AuthorizeAsync(db, actor, engagementId, ReaderRoles, ct)).Succeeded ? await CurrentClearanceForAuthorizedScopeAsync(db, actor, engagementId, ct) : null;

  /// <summary>Checks the latest unsigned SRM against current authorized facts using its metadata.</summary>
  internal static async Task<bool> HasCurrentSummaryReviewMemorandumAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    if (!(await AuthorizeAsync(db, actor, engagementId, ReaderRoles, ct)).Succeeded) return false;
    var latest = await db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.EngagementId == engagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum && x.SignedFromDeliverableId == null)
      .OrderByDescending(x => x.Version).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
      .Select(x => new DeliverableMeta(x.Id, x.FirmId, x.ClientId, x.EngagementId, x.Kind, x.Version,
        x.InputDigest, x.InputSummaryJson, x.SignedFromDeliverableId, x.ContentSha256, x.CreatedByUserId, x.CreatedAt))
      .FirstOrDefaultAsync(ct);
    return latest is not null && await IsCurrentAsync(db, actor, latest, ct);
  }

  public static async Task<AuditOpinionDecision?> CurrentOpinionAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default) =>
    (await AuthorizeAsync(db, actor, engagementId, ReaderRoles, ct)).Succeeded ? await CurrentOpinionForAuthorizedScopeAsync(db, actor, engagementId, ct) : null;

  private static async Task<PartnerCompletionClearance?> CurrentClearanceForAuthorizedScopeAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct)
  {
    var clearance = await db.PartnerCompletionClearances.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId).OrderByDescending(x => x.ClearedAt).FirstOrDefaultAsync(ct);
    if (clearance is null) return null;
    var srm = await db.AuditDeliverables.AsNoTracking().Where(x => x.Id == clearance.SummaryReviewMemorandumId &&
      x.FirmId == actor.FirmId && x.EngagementId == engagementId)
      .Select(x => new DeliverableMeta(x.Id, x.FirmId, x.ClientId, x.EngagementId, x.Kind, x.Version,
        x.InputDigest, x.InputSummaryJson, x.SignedFromDeliverableId, x.ContentSha256, x.CreatedByUserId, x.CreatedAt))
      .SingleOrDefaultAsync(ct);
    return srm is not null && await IsCurrentForAuthorizedScopeAsync(db, actor, srm, ct) ? clearance : null;
  }

  private static async Task<AuditOpinionDecision?> CurrentOpinionForAuthorizedScopeAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var clearance = await CurrentClearanceForAuthorizedScopeAsync(db, actor, engagementId, ct);
    return clearance is null ? null : await db.AuditOpinionDecisions.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.PartnerClearanceId == clearance.Id)
      .OrderByDescending(x => x.DecidedAt).FirstOrDefaultAsync(ct);
  }

  private static async Task<CommandResult<Guid>> StoreAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, string kind, string digest, object summary,
    string client, IReadOnlyList<DocumentSection> sections, string? signatureLabel, DeliverableSignature? signature, CancellationToken ct, AuditDeliverable? signedFrom = null, byte[]? firmSeal = null,
    System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null, string? signingReason = null)
  {
    var engagement = await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == engagementId && x.FirmId == actor.FirmId, ct);
    var firm = await db.FirmCommercialProfiles.AsNoTracking().Where(x => x.FirmId == actor.FirmId).OrderByDescending(x => x.Version).Select(x => x.LegalName).FirstOrDefaultAsync(ct);
    var version = signedFrom?.Version ?? (await db.AuditDeliverables.Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId && x.Kind == kind && x.SignedFromDeliverableId == null)
      .MaxAsync(x => (int?)x.Version, ct) ?? 0) + 1;
    var reference = $"{kind[..3]}-{engagement.PeriodEnd}-v{version}{(signedFrom is null ? "" : "-SIGNED")}";
    var model = new AuditDeliverableModel(firm ?? "Audit firm", DeliverableKinds.Title(kind), reference, DateOnly.FromDateTime(DateTime.UtcNow),
      kind == DeliverableKinds.RepresentationLetter ? "The auditors" : $"Those charged with governance, {client}", sections, signatureLabel, signature, firmSeal);
    var finalPdf = signedFrom != null && kind == DeliverableKinds.IndependentAuditorsReport;
    var certified = finalPdf && certificate is not null;
    var content = certified ? await AuditDeliverableRenderer.RenderCertificateSignedPdfAsync(model, certificate!, signingReason ?? model.Title)
      : finalPdf ? AuditDeliverableRenderer.RenderPdf(model) : AuditDeliverableRenderer.RenderDocx(model);
    // Never store a report as certificate-signed unless its own signature verifies against the certificate just used.
    if (certified && ReportSignatureVerifier.Verify(content) is var check &&
        (check.State != ReportSignatureStates.Valid || check.ThumbprintSha256 != ReportCertificateSigning.ThumbprintSha256(certificate!)))
      return CommandResult<Guid>.Fail(ErrorCodes.GateBlocked, "The certificate signature could not be verified after signing; the report was not issued.");
    var deliverable = new AuditDeliverable
    {
      Id = Guid.CreateVersion7(), FirmId = actor.FirmId, ClientId = engagement.PracticeClientId, EngagementId = engagementId, Kind = kind, Version = version,
      TemplateVersion = certified ? "AUDIT-SIGNED-PDF-v2-CERT" : finalPdf ? "AUDIT-SIGNED-PDF-v1" : AuditDeliverableRenderer.TemplateVersion, InputDigest = digest, InputSummaryJson = JsonSerializer.Serialize(summary),
      FileName = $"{reference}.{(finalPdf ? "pdf" : "docx")}", ContentType = finalPdf ? "application/pdf" : AuditDeliverableRenderer.DocxContentType, Content = content, ContentSha256 = Hashing.Sha256Hex(content),
      SignedFromDeliverableId = signedFrom?.Id, CreatedByUserId = actor.UserId, CreatedAt = DateTimeOffset.UtcNow
    };
    db.AuditDeliverables.Add(deliverable);
    await db.SaveChangesAsync(ct);
    return CommandResult<Guid>.Ok(deliverable.Id);
  }

  private static async Task<CommandResult> AuthorizeAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, string[] roles, CancellationToken ct)
  {
    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x => x.Id == engagementId && x.FirmId == actor.FirmId, ct);
    return engagement is null
      ? CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.")
      : await AuthorizationDecision.AuthorizeAsync(db, actor, new AuthorizationRequest(actor.FirmId, engagement.PracticeClientId, engagementId, roles, InternalOnly: true), ct);
  }

  /// <summary>
  /// Only the engagement's staffed Engagement Partner may clear, decide the opinion, sign and assemble the bundle (STE 4.4.1).
  /// An engagement with no current Engagement Partner fails closed: the Partner role alone is never enough (ADR-0017).
  /// </summary>
  private static async Task<CommandResult> AuthorizePartnerAsync(IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct)
  {
    var auth = await AuthorizeAsync(db, actor, engagementId, ["Partner"], ct);
    if (!auth.Succeeded) return auth;
    var partner = await db.EngagementStaffAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
      x.RevokedAt == null && x.StaffingLevel == StaffingLevels.EngagementPartner, ct);
    if (partner is null)
      return CommandResult.Fail(ErrorCodes.GateBlocked,
        "Staff an Engagement Partner on this engagement first. Only the staffed Engagement Partner can clear, decide the opinion and sign.");
    return partner.UserId == actor.UserId
      ? CommandResult.Ok()
      : CommandResult.Fail(ErrorCodes.ScopeDenied, "Only the staffed Engagement Partner can clear, decide the opinion and sign.");
  }
}
