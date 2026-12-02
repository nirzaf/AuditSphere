using System.Data;
using System.Globalization;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Documents;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Audit;

public sealed record AuditInvestigationItem(Guid SourceId, string SourceKind, string Subject, string Observation, string NextStep);
public sealed record AuditInvestigationGroup(string Category, bool IsPartial, IReadOnlyList<AuditInvestigationItem> Items);
public sealed record AuditInvestigationPage(Guid EngagementId, bool CanOpenGeneralLedger, IReadOnlyList<AuditInvestigationGroup> Groups);

public static partial class AuditFieldworkWorkspaceQuery
{
  private const int InvestigationPageSize = 10;
  private const int InvestigationEvaluationLimit = 24;

  /// <summary>Shows bounded source-linked suggestions from recorded evidence. It creates no audit decisions or findings.</summary>
  public static async Task<CommandResult<AuditInvestigationPage>> InvestigationsAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, bool workflowEnabled, CancellationToken ct = default)
  {
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<AuditInvestigationPage>.Fail(ErrorCodes.GateBlocked, "Investigation suggestions require an independent read.");
    var firm = actor.FirmId;
    var usedAuthority = new List<AuthorizationRequest>();
    var groups = new List<AuditInvestigationGroup>();
    Guid client;
    bool canOpenGeneralLedger;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var scope = await AuthorizeAsync(db, actor, engagementId, ct);
      if (!scope.Auth.Succeeded) return CommandResult<AuditInvestigationPage>.Fail(scope.Auth.ErrorCode!, scope.Auth.Message!);
      client = scope.Engagement!.PracticeClientId;
      var accountingRead = new AuthorizationRequest(firm, client, engagementId, AccountingAnalysisReviewQuery.Roles, InternalOnly: true);
      var taskRead = new AuthorizationRequest(firm, client, engagementId, WorkflowTaskEvidenceQuery.ReadRoles, InternalOnly: true);
      var findingsRead = new AuthorizationRequest(firm, client, engagementId, ReviewPointCommandWorkspace.DispositionRoles, InternalOnly: true);
      var generalLedgerRead = new AuthorizationRequest(firm, client, engagementId, GeneralLedgerQuery.ReadRoles, InternalOnly: true);
      var authorizations = await AuthorizationDecision.AuthorizeReadSnapshotAsync(db, actor, [accountingRead, taskRead, findingsRead, generalLedgerRead], ct);
      canOpenGeneralLedger = authorizations[3].Succeeded;
      if (canOpenGeneralLedger) usedAuthority.Add(generalLedgerRead);
      if (authorizations[0].Succeeded && db is IClientAccountingDbContext accounting)
      {
        usedAuthority.Add(accountingRead);
        groups.Add(await JournalInvestigationsAsync(accounting, firm, client, engagementId, ct));
        groups.Add(await MovementInvestigationsAsync(accounting, firm, client, engagementId, ct));
      }
      if (workflowEnabled && authorizations[1].Succeeded)
      {
        usedAuthority.Add(taskRead);
        groups.Add(await EvidenceInvestigationsAsync(db, firm, client, engagementId, ct));
      }
      if (authorizations[2].Succeeded)
      {
        usedAuthority.Add(findingsRead);
        groups.Add(await ReviewInvestigationsAsync(db, firm, client, engagementId, ct));
      }
      await snapshot.CommitAsync(ct);
    }

    AuthorizationDecision.ReadSnapshot current;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var scope = await AuthorizeAsync(db, actor, engagementId, ct);
      if (!scope.Auth.Succeeded) return CommandResult<AuditInvestigationPage>.Fail(scope.Auth.ErrorCode!, scope.Auth.Message!);
      if (scope.Engagement!.PracticeClientId != client)
        return CommandResult<AuditInvestigationPage>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
      usedAuthority.Add(new(firm, client, engagementId, FieldworkReadRoles, InternalOnly: true));
      current = await AuthorizationDecision.CaptureReadSnapshotAsync(db, actor, usedAuthority, ct);
      await snapshot.CommitAsync(ct);
    }
    return current.Evaluate(DateTimeOffset.UtcNow).All(result => result.Succeeded)
      ? CommandResult<AuditInvestigationPage>.Ok(new(engagementId, canOpenGeneralLedger, groups))
      : CommandResult<AuditInvestigationPage>.Fail(ErrorCodes.ScopeDenied, "Access denied.");
  }

  private static async Task<AuditInvestigationGroup> JournalInvestigationsAsync(IClientAccountingDbContext db,
    Guid firm, Guid client, Guid engagement, CancellationToken ct)
  {
    var flags = await (from flag in db.JournalRiskFlags.AsNoTracking()
      join batch in db.SourceImportBatches.AsNoTracking()
        on new { flag.FirmId, flag.ClientId, flag.EngagementId, Id = flag.ImportBatchId }
        equals new { batch.FirmId, batch.ClientId, batch.EngagementId, batch.Id }
      join journal in db.GeneralLedgerTransactions.AsNoTracking()
        on new { flag.FirmId, flag.ClientId, flag.EngagementId, flag.ImportBatchId, Id = flag.TransactionId }
        equals new { journal.FirmId, journal.ClientId, journal.EngagementId, journal.ImportBatchId, journal.Id }
      join period in db.ClientReportingPeriods.AsNoTracking()
        on new { batch.FirmId, batch.ClientId, Id = batch.PeriodId } equals new { period.FirmId, period.ClientId, period.Id }
      where flag.FirmId == firm && flag.ClientId == client && flag.EngagementId == engagement && flag.Status == "OPEN" &&
        batch.SourceKind == "GL" && batch.Status == "SEALED" && batch.Currency == period.Currency && journal.Currency == period.Currency
      orderby flag.Score descending, journal.PostingDate descending, flag.Id
      select new { flag.Id, flag.RuleCode, journal.StableJournalId, journal.PostingDate })
      .Take(InvestigationPageSize + 1).ToListAsync(ct);
    return new("TRANSACTIONS", flags.Count > InvestigationPageSize, flags.Take(InvestigationPageSize).Select(flag =>
      new AuditInvestigationItem(flag.Id, "JOURNAL_RISK", $"Journal {flag.StableJournalId}",
        $"Retained indicator: {flag.RuleCode.Replace('_', ' ').ToLowerInvariant()} · {flag.PostingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
        "Verify the exact journal and corroborating evidence before relying on this indicator.")).ToArray());
  }

  private static async Task<AuditInvestigationGroup> MovementInvestigationsAsync(IClientAccountingDbContext db,
    Guid firm, Guid client, Guid engagement, CancellationToken ct)
  {
    var candidates = await (from review in db.AnalyticalReviews.AsNoTracking()
      join current in db.ClientSafetyStates.AsNoTracking() on new { review.FirmId, Id = review.ClientId } equals new { current.FirmId, current.Id }
      join period in db.ClientReportingPeriods.AsNoTracking()
        on new { review.FirmId, review.ClientId, Id = review.PeriodId } equals new { period.FirmId, period.ClientId, period.Id }
      where review.FirmId == firm && review.ClientId == client && review.EngagementId == engagement &&
        review.InputGeneration == current.InputGeneration && review.InputGeneration > 0 && review.Status != "STALE" &&
        review.Status != "INSUFFICIENT_DATA" && review.Currency == period.Currency && review.Ratio != null && review.Ratio != 0 &&
        (review.ComparisonPeriodId == null || db.ClientReportingPeriods.Any(comparison =>
          comparison.FirmId == firm && comparison.ClientId == client && comparison.Id == review.ComparisonPeriodId && comparison.Currency == period.Currency))
      orderby Math.Abs(review.Ratio!.Value) descending, review.CreatedAt descending, review.Id
      select review).Take(InvestigationEvaluationLimit + 1).ToListAsync(ct);
    var movements = candidates.Take(InvestigationEvaluationLimit).Where(AccountingAnalysisReviewQuery.ReplayMatches)
      .Take(InvestigationPageSize + 1).ToArray();
    return new("MOVEMENTS", candidates.Count > InvestigationEvaluationLimit || movements.Length > InvestigationPageSize,
      movements.Take(InvestigationPageSize).Select(review => new AuditInvestigationItem(review.Id, "ANALYTICAL", review.Measure,
        $"{review.Currency} {ExactAmount(review.PriorAmount)} to {ExactAmount(review.CurrentAmount)} ({review.Ratio!.Value.ToString("0.####%", CultureInfo.InvariantCulture)})",
        "Review the retained comparison basis and corroborate the change with period evidence.")).ToArray());
  }

  private static string ExactAmount(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

  private static async Task<AuditInvestigationGroup> EvidenceInvestigationsAsync(IAuditSphereDbContext db,
    Guid firm, Guid client, Guid engagement, CancellationToken ct)
  {
    var currentRules = WorkflowTaskEvidenceQuery.Heads(db, firm).Where(rule => rule.State == WorkflowEvidenceRuleStates.Required);
    var candidates = await (from binding in db.WorkflowTaskBindings.AsNoTracking()
      join task in db.WorkTasks.AsNoTracking() on new { binding.FirmId, ClientId = (Guid?)binding.ClientId, EngagementId = (Guid?)binding.EngagementId, Id = binding.WorkTaskId }
        equals new { task.FirmId, task.ClientId, task.EngagementId, task.Id }
      let waitingForPbc = binding.PbcRequestId.HasValue
        ? !db.PbcRequests.Any(request => request.Id == binding.PbcRequestId && request.FirmId == firm && request.ClientId == client &&
          request.EngagementId == engagement && (request.State == PbcStates.Accepted || request.State == PbcStates.Closed))
        : db.WorkflowTemplateSteps.Any(step => step.FirmId == firm && step.Id == binding.TemplateStepId &&
          step.TemplateRevisionId == binding.TemplateRevisionId && step.PbcObjective != null)
      where binding.FirmId == firm && binding.ClientId == client && binding.EngagementId == engagement && binding.SupersededAt == null &&
        (task.Status == PracticeTimeStates.TaskOpen || task.Status == PracticeTimeStates.TaskInProgress) &&
        (waitingForPbc || currentRules.Any(rule => rule.WorkflowTaskBindingId == binding.Id && rule.ClientId == client && rule.EngagementId == engagement))
      orderby task.DueDate == null, task.DueDate, task.Id
      select new { Binding = binding, task.Title, WaitingForPbc = waitingForPbc })
      .Take(InvestigationEvaluationLimit + 1).ToListAsync(ct);
    var bounded = candidates.Take(InvestigationEvaluationLimit).ToArray();
    var applicable = await WorkflowTaskApplicabilityQuery.EffectiveManyAsync(db, firm, bounded.Select(row => row.Binding).ToArray(), ct);
    var open = bounded.Where(row => !applicable.GetValueOrDefault(row.Binding.Id)).ToArray();
    var evaluated = await WorkflowTaskEvidenceQuery.EvaluateManyAsync(db, firm, open.Select(row => row.Binding).ToArray(), ct);
    var items = new List<AuditInvestigationItem>();
    foreach (var row in open)
    {
      var unmet = (evaluated.GetValueOrDefault(row.Binding.Id) ?? []).Where(rule => rule.State == WorkflowEvidenceRuleStates.Required && !rule.Satisfied).ToArray();
      var count = unmet.Length + (row.WaitingForPbc && !unmet.Any(rule => rule.Kind == WorkflowEvidenceKinds.AcceptedPbc) ? 1 : 0);
      if (count == 0) continue;
      items.Add(new(row.Binding.WorkTaskId, "TASK", row.Title,
        count == 1 ? "One evidence prerequisite is outstanding." : $"{count} evidence prerequisites are outstanding.",
        "Open the task to see the missing or stale evidence and the existing review requirements."));
    }
    return new("EVIDENCE", candidates.Count > InvestigationEvaluationLimit || items.Count > InvestigationPageSize,
      items.Take(InvestigationPageSize).ToArray());
  }

  private static async Task<AuditInvestigationGroup> ReviewInvestigationsAsync(IAuditSphereDbContext db,
    Guid firm, Guid client, Guid engagement, CancellationToken ct)
  {
    var findings = db.Findings.AsNoTracking().Where(finding => finding.FirmId == firm && finding.ClientId == client &&
      finding.EngagementId == engagement && finding.Status == FindingStatuses.Open)
      .Select(finding => new { finding.Id, Kind = "FINDING", Subject = finding.FindingType, Date = finding.CreatedAt, IsBlocking = false });
    var points = db.ReviewPoints.AsNoTracking().Where(point => point.FirmId == firm && point.ClientId == client &&
      point.EngagementId == engagement && !point.Cleared)
      .Select(point => new { point.Id, Kind = "REVIEW_POINT", Subject = point.TargetKind, Date = point.RaisedAt, IsBlocking = point.Significant });
    var rows = await findings.Concat(points).OrderByDescending(row => row.IsBlocking).ThenBy(row => row.Date).ThenBy(row => row.Id)
      .Take(InvestigationPageSize + 1).ToListAsync(ct);
    return new("REVIEWS", rows.Count > InvestigationPageSize, rows.Take(InvestigationPageSize).Select(row =>
      row.Kind == "FINDING" ? new AuditInvestigationItem(row.Id, row.Kind, row.Subject, "Open finding",
        "Inspect the finding and gather the evidence needed for an authorized response.") :
        new(row.Id, row.Kind, $"Review point · {row.Subject}", row.IsBlocking ? "Significant review point remains open" : "Open review point",
          "Inspect the exact source and discuss the disposition with the authorized reviewer.")).ToArray());
  }
}
