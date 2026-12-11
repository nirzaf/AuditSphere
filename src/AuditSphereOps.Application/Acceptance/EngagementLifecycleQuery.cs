using System.Globalization;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Completion;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Records;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Acceptance;

public static class CanonicalEngagementStages
{
  public const string LeadIngestion = "LEAD_INGESTION";
  public const string ProposalGeneration = "PROPOSAL_GENERATION";
  public const string DualKeyPending = "DUAL_KEY_PENDING";
  public const string AdvanceBilling = "ADVANCE_BILLING";
  public const string PortalActivePlanning = "PORTAL_ACTIVE_PLANNING";
  public const string FieldworkExecution = "FIELDWORK_EXECUTION";
  public const string ManagerialReview = "MANAGERIAL_REVIEW";
  public const string PartnerApproval = "PARTNER_APPROVAL";
  public const string DeliverableRelease = "DELIVERABLE_RELEASE";
  public const string ComplianceCountdown = "COMPLIANCE_COUNTDOWN";
  public const string ArchivedReadOnly = "ARCHIVED_READ_ONLY";
}

/// <summary>Optional guidance for one existing blocker; its index refers to the same report's blocker list.</summary>
public sealed record EngagementLifecycleBlockerDetail(
  int BlockerIndex, string Code, string Cause, string ResponsibleRole, string Guidance);

public sealed record EngagementLifecycleSummary(
  string CanonicalStage,
  string StageLabel,
  int StageIndex,
  IReadOnlyList<string> BlockedReasons,
  string ResponsibleRole,
  string DeepLink,
  int? ComplianceCountdownDays,
  bool IsArchived,
  bool IsLegacyUnverified,
  string? ComplianceWarning = null,
  string? LocalArchiveState = null,
  string? ProviderProtectionState = null,
  IReadOnlyList<EngagementLifecycleBlockerDetail>? BlockerDetails = null);

public sealed record EngagementLifecycleReport(
  Guid EngagementId,
  Guid ClientId,
  string ClientName,
  string ServiceRoute,
  EngagementLifecycleSummary Summary,
  DateTimeOffset EvaluatedAtUtc);

/// <summary>
/// AS-COMP-02 Canonical eleven-state business lifecycle projection. Evaluates current authoritative
/// database records across commercial, governance, audit fieldwork, deliverables, and archive boundaries
/// to project truthful progression, actionable blockers, responsible roles, and deep links without
/// manual status mutation.
/// </summary>
public static class EngagementLifecycleQuery
{
  private static readonly string[] Roles = ["Administrator", "Partner", "Manager", "Senior", "Staff", "Auditor", "EngagementLeader", "RelationshipManager", "CommercialManager", "FinanceManager"];
  private static readonly string[] DetailRoles = ["Administrator", "Partner", "Manager", "SeniorManager"];
  internal const string RestrictedBlockers = "Some engagement readiness details are restricted to firm-wide management.";

  internal static AuthorizationRequest ReadRequest(ActorContext actor, Guid engagementId) =>
    new(actor.FirmId, EngagementId: engagementId, RequiredRoles: Roles, InternalOnly: true);

  internal static AuthorizationRequest DetailRequest(ActorContext actor, Guid engagementId) =>
    new(actor.FirmId, EngagementId: engagementId, RequiredRoles: DetailRoles, InternalOnly: true, RequireFirmWide: true);

  internal static Task<CommandResult> AuthorizeReadAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct) =>
    AuthorizationDecision.AuthorizeAsync(db, actor, ReadRequest(actor, engagementId), ct);

  internal static Task<CommandResult> AuthorizeDetailedBlockersAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct) =>
    AuthorizationDecision.AuthorizeAsync(db, actor, DetailRequest(actor, engagementId), ct);

  internal static Task<EngagementProjectionAuthorization> AuthorizeProjectionAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid clientId, Guid engagementId, AuthorizationRequest? action, string? staffingLevel, CancellationToken ct) =>
    AuthorizationDecision.AuthorizeEngagementProjectionAsync(db, actor, clientId, engagementId,
      ReadRequest(actor, engagementId), DetailRequest(actor, engagementId), action, staffingLevel, ct);

  internal static Task<AuthorizationDecision.EngagementSnapshot> CaptureProjectionAsync(IAuditSphereDbContext db,
    ActorContext actor, Guid clientId, Guid engagementId, AuthorizationRequest? action, string? staffingLevel, CancellationToken ct) =>
    AuthorizationDecision.CaptureEngagementProjectionAsync(db, actor, clientId, engagementId,
      ReadRequest(actor, engagementId), DetailRequest(actor, engagementId), action, staffingLevel, ct);

  internal static async Task<Dictionary<Guid, (EngagementLifecycleSummary Summary, bool IncludesVisibleHolds)>> GetForProgressAsync(
    IAuditSphereDbContext db, ActorContext actor, IReadOnlyList<(Engagement Engagement, string ClientName)> records, CancellationToken ct)
  {
    var summaries = new Dictionary<Guid, (EngagementLifecycleSummary, bool)>();
    if (records.Count == 0) return summaries;

    var requests = new List<AuthorizationRequest>(records.Count * 2);
    foreach (var (engagement, _) in records)
    {
      requests.Add(ReadRequest(actor, engagement.Id) with { ClientId = engagement.PracticeClientId });
      requests.Add(DetailRequest(actor, engagement.Id) with { ClientId = engagement.PracticeClientId });
    }
    var decisions = await AuthorizationDecision.AuthorizeReadSnapshotAsync(db, actor, requests, ct);
    for (var index = 0; index < records.Count; index++)
    {
      var (engagement, clientName) = records[index];
      if (engagement.FirmId != actor.FirmId || !decisions[index * 2].Succeeded) continue;
      var includesVisibleHolds = false;
      var result = await BuildReportAsync(db, actor, engagement, clientName, decisions[index * 2 + 1].Succeeded,
        value => includesVisibleHolds = value, ct);
      if (result.Succeeded && result.Value is { } report)
        summaries.Add(engagement.Id, (report.Summary, includesVisibleHolds));
    }
    return summaries;
  }

  public static async Task<CommandResult<EngagementLifecycleReport>> GetAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid engagementId, CancellationToken ct = default)
  {
    var auth = await AuthorizeReadAsync(db, actor, engagementId, ct);
    if (!auth.Succeeded) return CommandResult<EngagementLifecycleReport>.Fail(auth.ErrorCode!, auth.Message!);

    var engagement = await db.Engagements.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == engagementId, ct);
    if (engagement is null) return CommandResult<EngagementLifecycleReport>.Fail(ErrorCodes.ScopeDenied, "Engagement unavailable.");

    var client = await db.PracticeClients.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.Id == engagement.PracticeClientId, ct);
    if (client is null) return CommandResult<EngagementLifecycleReport>.Fail(ErrorCodes.ScopeDenied, "Client unavailable.");

    var detailAuthorization = await AuthorizeDetailedBlockersAsync(db, actor, engagementId, ct);
    return await BuildReportAsync(db, actor, engagement, client.LegalName, detailAuthorization.Succeeded, null, ct);
  }

  private static async Task<CommandResult<EngagementLifecycleReport>> BuildReportAsync(
    IAuditSphereDbContext db, ActorContext actor, Engagement engagement, string clientName, bool canViewDetailedBlockers,
    Action<bool>? reportVisibleHolds, CancellationToken ct)
  {
    var engagementId = engagement.Id;
    var clientId = engagement.PracticeClientId;
    var now = DateTimeOffset.UtcNow;

    async Task<CommandResult<EngagementLifecycleReport>> ProjectAsync(EngagementLifecycleSummary summary, bool includesHolds = false)
    {
      var currentRead = await AuthorizeReadAsync(db, actor, engagementId, ct);
      if (!currentRead.Succeeded) return CommandResult<EngagementLifecycleReport>.Fail(currentRead.ErrorCode!, currentRead.Message!);
      var final = await AuthorizeProjectionAsync(db, actor, clientId, engagementId, null, null, ct);
      if (!final.Read.Succeeded) return CommandResult<EngagementLifecycleReport>.Fail(final.Read.ErrorCode!, final.Read.Message!);
      var detailStillAuthorized = canViewDetailedBlockers && final.CanViewDetails;
      if (!detailStillAuthorized && summary.BlockedReasons.Count > 0)
        summary = summary with { BlockedReasons = [RestrictedBlockers], BlockerDetails = null };
      reportVisibleHolds?.Invoke(includesHolds && detailStillAuthorized);
      return Success(engagement, clientName, summary, now);
    }

    // 11. Archived Read-Only & 10. Compliance Countdown. The countdown is anchored to the Partner's report-signature date
    // (the same anchor as FileFreezeService). The file is archived only when the local freeze has committed; elapsed time
    // alone never archives it, and an active document lock is a working lock, not an archive.
    var freeze = await db.EngagementFileFreezes.AsNoTracking().FirstOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct);
    if (freeze is { State: FileFreezeStates.Frozen })
    {
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.ArchivedReadOnly, "Archived (Read-Only)", 11, [],
        "None", $"/app/engagements/{engagementId}/archive", 0, true, false, ComplianceWarningFor(freeze),
        freeze.State, freeze.ExternalReadOnly));
    }

    var holds = await db.EngagementHolds.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId && !x.Released)
      .Select(x => x.Reason).ToListAsync(ct);

    var release = await db.Releases.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId &&
        db.ReleaseCandidates.Any(candidate => candidate.FirmId == x.FirmId && candidate.Id == x.ReleaseCandidateId &&
          candidate.TargetKind == ReleaseTargetKinds.FinancialPackage))
      .OrderByDescending(x => x.ReleasedAt).ThenByDescending(x => x.Id)
      .Select(x => new { x.Id, x.PinnedArtifactId, x.PinnedCompositionId, x.PinnedCompositionManifestDigest })
      .FirstOrDefaultAsync(ct);
    var signedReports = db.AuditDeliverables.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.EngagementId == engagementId && x.Kind == DeliverableKinds.IndependentAuditorsReport && x.SignedFromDeliverableId != null);
    var signedReportId = freeze is null
      ? await signedReports.OrderByDescending(x => x.Version).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
        .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct)
      : await signedReports.Where(x => x.ClientId == clientId && x.Id == freeze.ReportDeliverableId)
        .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
    var completionLink = $"/app/engagements/{engagementId}/completion";

    if (freeze is not null)
    {
      var remaining = freeze.State == FileFreezeStates.Scheduled
        ? Math.Max(0, (int)Math.Ceiling((freeze.DueAt - now).TotalDays)) : (int?)null;
      var deliveredBundle = release is null || signedReportId is null || release.PinnedArtifactId is null
        ? null
        : await db.CommercialDeliverableBundles.AsNoTracking().Where(x => x.FirmId == actor.FirmId && x.ClientId == clientId &&
            x.EngagementId == engagementId && x.SignedReportId == signedReportId && x.FinancialPackageReleaseId == release.Id &&
            x.FinancialPackageArtifactId == release.PinnedArtifactId && x.FinancialStatementCompositionId == release.PinnedCompositionId &&
            x.CompositionManifestDigest == release.PinnedCompositionManifestDigest)
          .OrderByDescending(x => x.AssembledAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
      // Persisted bundles are listed and downloadable through the client portal. This proves availability, not that a client
      // opened or downloaded the bundle; the portal has no separate receipt for either action.
      var bundleAvailableToClient = deliveredBundle is { Content.Length: > 0 } &&
        Hashing.Sha256Hex(deliveredBundle.Content) == deliveredBundle.ContentSha256 &&
        Hashing.Sha256Hex(deliveredBundle.ManifestJson) == deliveredBundle.ManifestSha256;
      var countdownBlocked = new List<string>();
      var countdownDetails = new List<EngagementLifecycleBlockerDetail>();
      if (holds.Count > 0) countdownBlocked.AddRange(holds.Select(h => $"Open hold: {h}"));
      if (!bundleAvailableToClient)
      {
        if (deliveredBundle is null)
          AddGuidedBlocker(countdownBlocked, countdownDetails, "FINAL_BUNDLE_NOT_AVAILABLE",
            "The current signed report and financial release are not yet assembled as a final bundle available in the client portal.",
            "Engagement Partner",
            "Waiting for the authorized Engagement Partner to assemble the current bundle through the existing completion workflow; this projection does not release it.");
        else
          AddGuidedBlocker(countdownBlocked, countdownDetails, "FINAL_BUNDLE_INTEGRITY_FAILED",
            "The final client bundle failed its stored-byte or manifest integrity check and is not treated as delivered.",
            "Unknown",
            "No safe delivery action is offered here. Keep the bundle undelivered and use the existing authorized integrity review; this projection does not replace or release bytes.");
      }
      if (freeze.State == FileFreezeStates.Scheduled && now >= freeze.DueAt)
        AddGuidedBlocker(countdownBlocked, countdownDetails, "LOCAL_FREEZE_NOT_COMMITTED",
          "The freeze is due but has not committed; the file is not archived until the local freeze succeeds.",
          "Background freeze worker",
          "No manual archive action is offered by this projection. Wait for the existing local freeze worker to commit before treating the file as archived.");
      var phaseDelivered = PostSignatureStage(freeze.State == FileFreezeStates.Scheduled, bundleAvailableToClient) ==
        CanonicalEngagementStages.ComplianceCountdown;
      return await ProjectAsync(new EngagementLifecycleSummary(
        PostSignatureStage(freeze.State == FileFreezeStates.Scheduled, bundleAvailableToClient),
        phaseDelivered ? "Compliance Countdown" : "Deliverable Release", phaseDelivered ? 10 : 9, countdownBlocked,
        "EngagementPartner", completionLink, remaining, false, false, ComplianceWarningFor(freeze),
        freeze.State, freeze.ExternalReadOnly,
        BlockerDetails: countdownDetails.Count == 0 ? null : countdownDetails), includesHolds: holds.Count > 0);
    }

    if (release is not null || signedReportId is not null)
    {
      var releaseBlockers = new List<string>();
      var releaseDetails = new List<EngagementLifecycleBlockerDetail>();
      if (signedReportId is null)
        AddGuidedBlocker(releaseBlockers, releaseDetails, "PARTNER_REPORT_SIGNATURE_REQUIRED",
          "The compliance countdown starts when the Partner signs the Independent Auditor's Report.",
          "Engagement Partner",
          "Waiting for the authorized Engagement Partner to sign the current report. This projection neither creates a signature nor starts the countdown.");
      else
        AddGuidedBlocker(releaseBlockers, releaseDetails, "LOCAL_COMPLIANCE_FREEZE_MISSING",
          "The signed report has no scheduled local compliance freeze; review the signature and archive workflow.",
          "Unknown",
          "No archive action is offered from this projection. Keep the file unarchived until the existing authorized workflow records a valid local freeze.");
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.DeliverableRelease, "Deliverable Release", 9, releaseBlockers,
        "EngagementPartner", completionLink, null, false, false, BlockerDetails: releaseDetails));
    }

    // 9. Deliverable Release & 8. Partner Approval
    var partnerClearance = await AuditDeliverableService.CurrentClearanceAsync(db, actor, engagementId, ct);

    // Manager handover (STE lifecycle 7 -> 8): Partner Approval begins once current manager-reviewed evidence,
    // a current SRM and the completion prerequisites are clear. Partner clearance remains a separate outstanding action.
    var results = db.AuditProcedureResults.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.ClientId == clientId && x.EngagementId == engagementId);
    var reviews = db.AuditProcedureReviews.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.ClientId == clientId && x.EngagementId == engagementId);
    // Rework follows the stored pointer. Submission also requires that pointer to be the latest revision.
    var rows = await (from procedure in db.AuditProcedures.AsNoTracking()
      where procedure.FirmId == actor.FirmId && procedure.ClientId == clientId && procedure.EngagementId == engagementId
      from result in results.Where(r => r.AuditProcedureId == procedure.Id && r.Revision == procedure.CurrentResultRevision)
        .DefaultIfEmpty()
      select new
      {
        Procedure = procedure,
        PointedStatus = result == null ? null : result.Status,
        LatestRevision = results.Where(r => r.AuditProcedureId == procedure.Id)
          .OrderByDescending(r => r.Revision).Select(r => (long?)r.Revision).FirstOrDefault(),
        ReviewDecision = reviews.Where(r => result != null && r.AuditProcedureResultId == result.Id &&
            r.ResultRevision == procedure.CurrentResultRevision)
          .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Select(r => r.Decision).FirstOrDefault()
      }).ToListAsync(ct);
    var procedures = rows.Select(row => row.Procedure).ToList();
    var applicability = await AuditProgramService.EffectiveApplicabilityStatusesAsync(db, actor.FirmId, clientId,
      engagementId, procedures, ct);
    var procedureProgress = rows.Select(row => (row.Procedure, row.PointedStatus,
      IsSubmitted: IsCurrentProcedureSubmittedForReview(row.Procedure, row.LatestRevision, row.PointedStatus,
        row.ReviewDecision, applicability.GetValueOrDefault(row.Procedure.Id) == AuditApplicabilityStatuses.NotApplicableApproved)))
      .ToArray();
    var allSubmittedForReview = procedures.Count > 0 && procedureProgress.All(x => x.IsSubmitted);

    var managerReview = allSubmittedForReview || partnerClearance is not null;
    var hasCurrentMemorandum = await AuditDeliverableService.HasCurrentSummaryReviewMemorandumAsync(db, actor, engagementId, ct);
    var handoverBlockers = new List<string>();
    var handoverDetails = new List<EngagementLifecycleBlockerDetail>();
    // Without a current memorandum Partner handover is blocked. Only Manager review
    // displays the full blocker list when that prerequisite is missing.
    if (managerReview || hasCurrentMemorandum)
    {
      var openReviewNotes = await (from note in db.ProcedureReviewNotes.AsNoTracking()
        where note.FirmId == actor.FirmId && note.EngagementId == engagementId
        let latestEvent = db.ProcedureReviewNoteEvents.AsNoTracking()
          .Where(e => e.FirmId == actor.FirmId && e.NoteId == note.Id)
          .OrderByDescending(e => e.CreatedAt).FirstOrDefault()
        where latestEvent == null || latestEvent.Kind != ReviewNoteEventKinds.Resolved
        select note.Id).CountAsync(ct);
      if (openReviewNotes > 0)
        AddGuidedBlocker(handoverBlockers, handoverDetails, "OPEN_REVIEW_NOTES_REQUIRE_RESOLUTION",
          $"{openReviewNotes} open review note(s) require resolution", "Preparer and authorized reviewer",
          "Waiting for the preparer to respond and an authorized reviewer to resolve each open thread. This projection does not respond to or resolve notes.");
      var completion = await AuditFieldworkService.EvaluateCompletionForAuthorizedScopeAsync(db, actor.FirmId, clientId, engagementId, ct);
      handoverBlockers.AddRange(completion.Succeeded
        ? completion.Value!.Blockers.Select(b => $"Completion gate: {b}")
        : ["Completion gate could not be evaluated for your role."]);
    }
    if (!hasCurrentMemorandum)
      AddGuidedBlocker(handoverBlockers, handoverDetails, "CURRENT_SRM_REQUIRED",
        "A current Summary Review Memorandum is required for Partner handover.", "Manager, Partner, or Administrator",
        "Waiting for an authorized Manager, Partner, or Administrator to prepare the current factual memorandum after review. It does not record Partner clearance or an audit opinion.");

    if (PartnerHandoverReady(handoverBlockers.Count))
    {
      var partnerBlocked = new List<string>();
      var partnerDetails = new List<EngagementLifecycleBlockerDetail>();
      if (holds.Count > 0) partnerBlocked.AddRange(holds.Select(h => $"Open hold: {h}"));
      if (partnerClearance is null)
        AddGuidedBlocker(partnerBlocked, partnerDetails, "PARTNER_CURRENT_SRM_CLEARANCE_REQUIRED",
          "Partner clearance of the current Summary Review Memorandum is pending.", "Engagement Partner",
          "Waiting for the authorized Engagement Partner to clear the exact current memorandum. This projection does not record clearance.");
      var opinion = await AuditDeliverableService.CurrentOpinionAsync(db, actor, engagementId, ct);
      if (opinion is null)
        AddGuidedBlocker(partnerBlocked, partnerDetails, "PARTNER_AUDIT_OPINION_REQUIRED",
          "Partner audit opinion decision pending", "Engagement Partner",
          "Waiting for an authorized Engagement Partner to make and record the professional opinion decision; this projection does not choose an opinion.");
      else
        AddGuidedBlocker(partnerBlocked, partnerDetails, "PARTNER_REPORT_SIGNATURE_REQUIRED",
          "Partner signature of the current Independent Auditor's Report pending", "Engagement Partner",
          "Waiting for the authorized Engagement Partner to sign the current report. This projection does not create or apply a signature.");
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.PartnerApproval, "Partner Approval & Signing", 8, partnerBlocked,
        "EngagementPartner", $"/app/engagements/{engagementId}/completion", null, false, false,
        BlockerDetails: partnerDetails.Count == 0 ? null : partnerDetails), includesHolds: holds.Count > 0);
    }

    if (managerReview)
    {
      var mgrBlocked = new List<string>();
      var mgrDetails = new List<EngagementLifecycleBlockerDetail>();
      if (holds.Count > 0) mgrBlocked.AddRange(holds.Select(h => $"Open hold: {h}"));
      var handoverBlockerOffset = mgrBlocked.Count;
      mgrBlocked.AddRange(handoverBlockers);
      mgrDetails.AddRange(handoverDetails.Select(detail => detail with
      {
        BlockerIndex = detail.BlockerIndex + handoverBlockerOffset
      }));
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.ManagerialReview, "Managerial Review", 7, mgrBlocked,
        "AuditManager", $"/app/engagements/{engagementId}/audit-fieldwork", null, false, false,
        BlockerDetails: mgrDetails.Count == 0 ? null : mgrDetails), includesHolds: holds.Count > 0);
    }

    // Planning approval means the CURRENT materiality is Partner-approved and not stale (STE 3.2), not merely calculated.
    var materiality = await MaterialityEngineService.GetLatestAsync(db, actor.FirmId, engagementId, ct);
    var planApproved = !engagement.ProfessionalWorkBlocked && (materiality is not null
      ? materiality.State == MaterialityCalculationStates.Approved
      : await IndependentlyApprovedLegacyMaterialityAsync(db, actor.FirmId, engagementId, ct));

    // An approval and an existing dataset are not a substitute for the accounting owner's
    // acceptance of the exact source. Keep the stage-5 evidence check in front of the
    // fieldwork shortcut so a pending, rejected, ambiguous or stale source cannot advance it.
    var activation = await db.EngagementActivations.AsNoTracking()
      .FirstOrDefaultAsync(x => x.FirmId == actor.FirmId && x.EngagementId == engagementId, ct);
    var trialBalance = activation is null
      ? null
      : await AssessTrialBalanceAcceptanceAsync(db, actor, engagement, materiality, ct);

    if (planApproved && procedures.Count > 0 && (activation is null || trialBalance!.Accepted))
    {
      var fwBlocked = new List<string>();
      if (holds.Count > 0) fwBlocked.AddRange(holds.Select(h => $"Open hold: {h}"));
      var pendingApplicability = procedures.Count(x => applicability.GetValueOrDefault(x.Id, x.ApplicabilityStatus) is
        AuditApplicabilityStatuses.Pending or AuditApplicabilityStatuses.NotApplicablePendingReview or
        AuditApplicabilityStatuses.NotApplicableUnverified);
      if (pendingApplicability > 0) fwBlocked.Add($"{pendingApplicability} procedure applicability decision(s) remain unresolved");
      var pendingCount = procedureProgress.Count(x => !x.IsSubmitted &&
        applicability.GetValueOrDefault(x.Procedure.Id, x.Procedure.ApplicabilityStatus) == AuditApplicabilityStatuses.Applicable);
      if (pendingCount > 0) fwBlocked.Add($"{pendingCount} substantive audit procedure(s) pending execution");
      var returnedCount = procedureProgress.Count(x =>
        applicability.GetValueOrDefault(x.Procedure.Id, x.Procedure.ApplicabilityStatus) == AuditApplicabilityStatuses.Applicable &&
        (x.Procedure.Status == AuditProcedureStatuses.ChangesRequired ||
         x.PointedStatus == AuditProcedureResultStatuses.ChangesRequired));
      if (returnedCount > 0) fwBlocked.Add($"{returnedCount} audit procedure(s) returned for preparer rework");
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.FieldworkExecution, "Fieldwork Execution", 6, fwBlocked,
        "SeniorAuditor", $"/app/engagements/{engagementId}/audit-fieldwork", null, false, false), includesHolds: holds.Count > 0);
    }

    // 5. Portal Active & Planning
    if (activation is not null)
    {
      var planBlocked = new List<string>();
      var planDetails = new List<EngagementLifecycleBlockerDetail>();
      if (holds.Count > 0) planBlocked.AddRange(holds.Select(h => $"Open hold: {h}"));
      if (trialBalance is not { Accepted: true })
        AddGuidedBlocker(planBlocked, planDetails, "TRIAL_BALANCE_INTAKE_ACCEPTANCE_REQUIRED",
          "Trial balance intake and acceptance required", "Authorized accounting preparer and reviewer",
          trialBalance?.Reason ?? "The exact accepted trial-balance context is unresolved.");
      if (!planApproved && materiality?.State == MaterialityCalculationStates.Stale)
        AddGuidedBlocker(planBlocked, planDetails, "MATERIALITY_STALE_REAPPROVAL_REQUIRED",
          "Materiality is stale: the mapping or trial balance changed. Recalculate and re-approve before planning can advance.",
          "Authorized planning role and Partner",
          "Waiting for an authorized planning role to recalculate from current inputs and a Partner to record current planning approval. This projection does neither.");
      else if (!planApproved)
        AddGuidedBlocker(planBlocked, planDetails, "MATERIALITY_CALCULATION_PARTNER_APPROVAL_REQUIRED",
          "Materiality calculation and formal Partner planning approval required", "Authorized planning role and Partner",
          "Waiting for an authorized planning role to calculate materiality and a Partner to separately record planning approval. This projection does not calculate or approve materiality.");
      if (engagement.ProfessionalWorkBlocked) planBlocked.Add("Engagement professional work is currently blocked");
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.PortalActivePlanning, "Portal Active & Planning", 5, planBlocked,
        "AuditManager", $"/app/engagements/{engagementId}/audit-plan", null, false, false,
        BlockerDetails: planDetails.Count == 0 ? null : planDetails), includesHolds: holds.Count > 0);
    }

    // 4. Advance Billing & 3. Dual-Key Pending. Both keys are read from the evidence the protected engagement-letter and
    // fee-agreement guards use: the newest non-pending Partner decision must be an unconditional Accepted decision at the
    // current client generation, and client acceptance must cite the exact dispatched offer. A stale, conditional or
    // declined key never advances the stage.
    var acceptance = await EngagementRiskEvidence.LatestAsync(db, actor.FirmId, engagement, ct);
    if (acceptance is not { Decision: "Accepted", DecidedByUserId: not null, DecidedAt: not null } ||
      acceptance.Generation != await DualKeyEvidence.InputGenerationAsync(db, actor.FirmId, engagement.PracticeClientId, ct)) acceptance = null;
    var proposal = await DualKeyEvidence.ResolveEngagementProposalAsync(db, actor.FirmId, engagementId,
      engagement.PracticeClientId, engagement.ServiceRoute, engagement.PeriodStart, engagement.PeriodEnd, ct);
    var commercialAccepted = proposal is { SentAt: not null } &&
      await DualKeyEvidence.CommercialAcceptanceStandsAsync(db, actor.FirmId, proposal, ct);

    if (acceptance is not null && proposal is not null && commercialAccepted)
    {
      var feeBlocked = new List<string>();
      var feeDetails = new List<EngagementLifecycleBlockerDetail>();
      if (holds.Count > 0) feeBlocked.AddRange(holds.Select(h => $"Open hold: {h}"));
      // Both keys are current; the stage still needs the authorized letter for that exact risk clearance and the linked fee agreement.
      var letterIssued = await db.CommercialDocuments.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId &&
        x.ProposalId == proposal.Id && x.Kind == CommercialDocumentKinds.EngagementLetter && x.AcceptanceDecisionId == acceptance.Id, ct);
      if (!letterIssued)
        AddGuidedBlocker(feeBlocked, feeDetails, "ENGAGEMENT_LETTER_REQUIRED",
          "Issue the Engagement Letter for the current accepted offer", "Firm-wide Partner",
          "Waiting for a current firm-wide Partner to generate the letter through the existing commercial-document workflow; this projection does not generate or sign it.");
      else if (!await AuditSphereOps.Application.Practice.EngagementLetterTermsService.HasCurrentAcceptanceAsync(
          db, actor.FirmId, proposal.Id, acceptance.Id, ct))
        AddGuidedBlocker(feeBlocked, feeDetails, "ENGAGEMENT_TERMS_ACCEPTANCE_REQUIRED",
          "Record separate client agreement to the exact Partner-authorized engagement letter", "Partner",
          "The current letter must be authorized, dispatched to the designated signatory, and accepted with source evidence before the engagement can be activated.");
      var agreement = await db.EngagementFeeAgreements.AsNoTracking()
        .SingleOrDefaultAsync(x => x.FirmId == actor.FirmId && x.ProposalId == proposal.Id, ct);
      if (agreement is null)
        AddGuidedBlocker(feeBlocked, feeDetails, "FEE_AGREEMENT_REQUIRED",
          "Create the fee agreement and its 50% advance milestone", "Firm-wide commercial role",
          "Waiting for an authorized firm-wide commercial role to create the reviewed agreement from the exact accepted offer and approved quotation; this projection creates no agreement or milestone.");
      else if (agreement.EngagementId != engagementId)
        AddGuidedBlocker(feeBlocked, feeDetails, "FEE_AGREEMENT_LINK_REQUIRED",
          "Link the fee agreement to this engagement", "Firm-wide commercial role",
          "Waiting for an authorized firm-wide commercial role to link the agreement to this engagement; this projection changes no link.");
      // Use the activation predicate: retained paid evidence plus the effect of approved allocation reversals.
      var advancePaid = agreement is not null && await AuditSphereOps.Application.Practice.FeeAgreementService.AdvanceCurrentlyPaidAsync(db, actor.FirmId, agreement.Id, ct);
      if (!advancePaid)
        AddGuidedBlocker(feeBlocked, feeDetails, "ADVANCE_PAYMENT_ALLOCATION_REQUIRED",
          "50% advance invoice payment allocation required to activate portal onboarding", "FinanceManager or FinanceReviewer",
          "Waiting for an authorized finance reviewer to record and apply the advance payment through the existing fee workflow; this projection records no payment or allocation.");
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.AdvanceBilling, "Advance Billing & Payment", 4, feeBlocked,
        "FinanceManager", $"/app/finance", null, false, false,
        BlockerDetails: feeDetails.Count == 0 ? null : feeDetails), includesHolds: holds.Count > 0);
    }

    if (proposal is { SentAt: not null, Status: CrmStates.ProposalSent or CrmStates.ProposalAccepted or CrmStates.ProposalDeclined })
    {
      var dualBlocked = new List<string>();
      var details = new List<EngagementLifecycleBlockerDetail>();
      if (acceptance is null)
        AddGuidedBlocker(dualBlocked, details, "PARTNER_RISK_ACCEPTANCE_REQUIRED",
          "Unconditional Partner risk acceptance decision required", "Partner",
          "Waiting for current unconditional Partner risk acceptance. An authorized Partner determines the appropriate next step.");
      if (proposal.Status == CrmStates.ProposalDeclined)
        AddGuidedBlocker(dualBlocked, details, "CLIENT_DECLINED_PROPOSAL",
          "The client declined the dispatched proposal; revise and resend or close the opportunity.", "Commercial roles",
          "Waiting for an authorized commercial role to decide whether to revise and dispatch a new offer or close the opportunity; this projection does not change proposal state.");
      else if (proposal.Status != CrmStates.ProposalAccepted)
        AddGuidedBlocker(dualBlocked, details, "CLIENT_COMMERCIAL_ACCEPTANCE_REQUIRED",
          "Client commercial acceptance of proposal required", "Dispatched client respondent",
          "Waiting for the client's response to the exact dispatched offer. Staff must record acceptance only from the existing source evidence; this projection records no response.");
      else if (!commercialAccepted)
        dualBlocked.Add("Client acceptance does not cite the current dispatched offer or quotation revision; re-record acceptance against the exact current offer.");
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.DualKeyPending, "Dual-Key Acceptance Pending", 3, dualBlocked,
        "EngagementPartner", $"/app/assessments/{engagement.PracticeClientId}", null, false, false,
        BlockerDetails: details.Count == 0 ? null : details));
    }

    // 1. Discovery and professional acceptance precede commercial proposal preparation. An engagement does
    // not carry an opportunity foreign key, so resolve only a single exact client/route/period candidate;
    // multiple candidates remain blocked rather than being selected by recency.
    var acceptanceOpportunities = await db.Opportunities.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
      x.AcceptanceClientId == clientId && x.ServiceRoute == engagement.ServiceRoute &&
      x.PeriodStart == engagement.PeriodStart && x.PeriodEnd == engagement.PeriodEnd &&
      x.Stage != CrmStates.OpportunityLost).Take(2).ToListAsync(ct);
    if (acceptanceOpportunities.Count != 1 ||
        !await OpportunityAcceptanceGate.IsCurrentUnconditionalAsync(db, actor.FirmId,
          acceptanceOpportunities[0].Id, ct))
    {
      var acceptanceBlockers = new List<string>();
      var acceptanceDetails = new List<EngagementLifecycleBlockerDetail>();
      var deepLink = "/app/practice/leads";
      if (acceptanceOpportunities.Count == 0)
        AddGuidedBlocker(acceptanceBlockers, acceptanceDetails, "DISCOVERY_OPPORTUNITY_REQUIRED",
          "A confirmed discovery opportunity for this client, service route, and reporting period is required before professional acceptance or commercial work.",
          "RelationshipManager",
          "Create or link the exact prospect and confirm its service, entity scope, and reporting period before starting the acceptance or continuance review.");
      else if (acceptanceOpportunities.Count > 1)
        AddGuidedBlocker(acceptanceBlockers, acceptanceDetails, "EXACT_ACCEPTANCE_SCOPE_REQUIRED",
          "More than one discovery opportunity matches this client, service route, and reporting period; resolve the exact scope before continuing.",
          "RelationshipManager",
          "Resolve the opportunity identity and entity scope in the commercial workspace. This projection does not choose a candidate by recency.");
      else
      {
        var opportunity = acceptanceOpportunities[0];
        deepLink = $"/app/clients/{clientId:D}/assessment?opportunityId={opportunity.Id:D}";
        AddGuidedBlocker(acceptanceBlockers, acceptanceDetails, "CURRENT_OPPORTUNITY_ACCEPTANCE_REQUIRED",
          "A current unconditional Partner acceptance or continuance decision for this exact opportunity is required before proposal or quotation preparation.",
          "Partner",
          "Complete the opportunity-bound CE or RV review, required evidence and specialist clearances, then record the independent Partner decision. Conditional, deferred, declined, or stale decisions do not unlock commercial work.");
      }
      return await ProjectAsync(new EngagementLifecycleSummary(
        CanonicalEngagementStages.LeadIngestion,
        acceptanceOpportunities.Count == 0 ? "Lead Discovery & Client Acceptance" : "Client Acceptance & Continuance",
        1, acceptanceBlockers, acceptanceOpportunities.Count == 0 || acceptanceOpportunities.Count > 1
          ? "RelationshipManager" : "Partner", deepLink, null, false, false,
        BlockerDetails: acceptanceDetails.Count == 0 ? null : acceptanceDetails));
    }

    // 2. Proposal Generation
    var proposalBlockers = new List<string>();
    var proposalDetails = new List<EngagementLifecycleBlockerDetail>();
    AddGuidedBlocker(proposalBlockers, proposalDetails, "COMMERCIAL_PROPOSAL_PREPARATION_REQUIRED",
      "Commercial proposal preparation and dispatch required", "Commercial roles",
      "Waiting for an authorized commercial role to prepare and dispatch the proposal through the existing workflow. This projection does not dispatch or record client acceptance.");
    return await ProjectAsync(new EngagementLifecycleSummary(
      CanonicalEngagementStages.ProposalGeneration, "Proposal Generation", 2,
      proposalBlockers,
      "CommercialManager", $"/app/clients/{engagement.PracticeClientId}", null, false, false,
      BlockerDetails: proposalDetails));
  }

  private static void AddGuidedBlocker(
    List<string> blockers,
    List<EngagementLifecycleBlockerDetail> details,
    string code,
    string cause,
    string responsibleRole,
    string guidance)
  {
    var index = blockers.Count;
    blockers.Add(cause);
    details.Add(new(index, code, cause, responsibleRole, guidance));
  }

  internal static bool IsCurrentProcedureSubmittedForReview(
    AuditProcedure procedure, long? latestRevision, string? pointedStatus, string? reviewDecision,
    bool currentNotApplicableApprovalVerified = false)
  {
    if (procedure.ApplicabilityStatus == AuditApplicabilityStatuses.NotApplicableApproved)
      return currentNotApplicableApprovalVerified;
    if (procedure.ApplicabilityStatus != AuditApplicabilityStatuses.Applicable || pointedStatus is null ||
        latestRevision != procedure.CurrentResultRevision || procedure.CurrentResultRevision <= 0)
      return false;
    if (procedure.Status == AuditProcedureStatuses.ChangesRequired ||
        pointedStatus == AuditProcedureResultStatuses.ChangesRequired ||
        reviewDecision == AuditProcedureReviewDecisions.ChangesRequired)
      return false;
    return (procedure.Status is AuditProcedureStatuses.Submitted or AuditProcedureStatuses.InReview or AuditProcedureStatuses.Reviewed) &&
      (pointedStatus is AuditProcedureResultStatuses.Submitted or AuditProcedureResultStatuses.Reviewed);
  }

  internal static string PostSignatureStage(bool freezeScheduled, bool exactBundleAvailable) =>
    freezeScheduled && exactBundleAvailable
      ? CanonicalEngagementStages.ComplianceCountdown
      : CanonicalEngagementStages.DeliverableRelease;

  internal static bool PartnerHandoverReady(int completionBlockerCount) => completionBlockerCount == 0;

  private sealed record TrialBalanceAcceptance(bool Accepted, string Reason);

  /// <summary>
  /// Stage 5 clears only for a current, independently accepted trial balance in one exact period/book/basis/currency context.
  /// An unresolved or ambiguous context is blocked rather than selecting the first dataset.
  /// </summary>
  private static async Task<TrialBalanceAcceptance> AssessTrialBalanceAcceptanceAsync(
    IAuditSphereDbContext db, ActorContext actor, Engagement engagement, MaterialityCalculationView? approvedMateriality, CancellationToken ct)
  {
    const string unresolved = "The exact accepted trial-balance context is unresolved; select the period, book and basis explicitly.";
    var periods = await db.ClientReportingPeriods.AsNoTracking()
      .Where(x => x.FirmId == actor.FirmId && x.ClientId == engagement.PracticeClientId).ToListAsync(ct);
    DateOnly.TryParse(engagement.PeriodStart, CultureInfo.InvariantCulture, out var start);
    DateOnly.TryParse(engagement.PeriodEnd, CultureInfo.InvariantCulture, out var end);
    var matchingPeriods = periods.Where(x => x.StartDate == start && x.EndDate == end).ToArray();
    if (matchingPeriods.Length == 0)
      return new(false, "The reporting period for trial-balance acceptance is not established.");
    if (db is not IClientAccountingDbContext accounting)
      return new(false, unresolved);

    if (approvedMateriality is { State: MaterialityCalculationStates.Approved } &&
        MaterialityCalculator.HasExplicitContextInputHash(approvedMateriality.Calculation))
    {
      var calculation = approvedMateriality.Calculation;
      var assessment = await db.MaterialityAssessments.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId &&
        x.ClientId == engagement.PracticeClientId && x.EngagementId == engagement.Id && x.Id == approvedMateriality.AssessmentId, ct);
      if (assessment is null || !await MaterialityEngineService.IsPartnerApprovedCurrentAsync(db, assessment, ct))
        return new(false, "The explicitly selected planning context lacks current independent Partner approval.");
      var source = await db.TrialBalanceDatasets.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId &&
        x.ClientId == engagement.PracticeClientId && x.EngagementId == engagement.Id && x.Id == calculation.DatasetId, ct);
      var mapping = await db.MappingVersions.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == actor.FirmId &&
        x.ClientId == engagement.PracticeClientId && x.EngagementId == engagement.Id && x.Id == calculation.MappingVersionId &&
        x.DatasetId == calculation.DatasetId && x.Status == AccountingPackageStates.MappingApproved && x.Version == calculation.MappingVersionNumber, ct);
      if (source is null || mapping is null || source.PeriodId is null || source.Id != calculation.DatasetId ||
          source.Currency != calculation.Currency || !matchingPeriods.Any(x => x.Id == source.PeriodId))
        return new(false, unresolved);
      var selectedPeriod = matchingPeriods.Single(x => x.Id == source.PeriodId);
      var selectedContext = await AccountingSourceAcceptanceService.GetSelectedTrialBalanceForPeriodAsync(accounting, actor,
        engagement.PracticeClientId, engagement.Id, selectedPeriod.Id, source.BookId, source.Basis, source.Currency, source.LegalEntityKey, ct);
      if (!selectedContext.Succeeded)
        return new(false, selectedContext.ErrorCode == ErrorCodes.ScopeDenied
          ? "The exact trial balance is unavailable in your current accounting authority."
          : selectedContext.Message ?? unresolved);
      if (selectedContext.Value is null || selectedContext.Value.TrialBalanceDatasetId != source.Id)
        return new(false, "The independently accepted source does not match the Partner-approved planning context.");
      if (!selectedContext.Value.IsCurrent)
        return new(false, selectedContext.Value.CurrentnessBlocker ?? "The accepted trial balance is no longer current.");
      return new(true, "The exact Partner-approved and independently accepted trial-balance context is current.");
    }

    if (matchingPeriods.Length != 1)
      return new(false, matchingPeriods.Length == 0
        ? "The reporting period for trial-balance acceptance is not established."
        : "Multiple reporting periods match this engagement; the exact accepted trial-balance context is ambiguous.");
    var period = matchingPeriods[0];
    var datasets = await db.TrialBalanceDatasets.AsNoTracking().Where(x => x.FirmId == actor.FirmId &&
        x.ClientId == engagement.PracticeClientId && x.EngagementId == engagement.Id && x.PeriodId == period.Id)
      .Select(x => new { x.BookId, x.Basis, x.Currency, x.LegalEntityKey }).ToListAsync(ct);
    var contexts = datasets.Select(x => new { x.BookId, x.Basis, x.Currency, x.LegalEntityKey }).Distinct().ToArray();
    if (contexts.Length != 1)
      return new(false, contexts.Length == 0
        ? "No trial balance is present for the exact reporting period."
        : "Multiple trial-balance books, bases, currencies or entities exist for this period; the exact accepted context must be selected.");
    var context = contexts[0];
    var selected = await AccountingSourceAcceptanceService.GetSelectedTrialBalanceForPeriodAsync(accounting, actor,
      engagement.PracticeClientId, engagement.Id, period.Id, context.BookId, context.Basis, context.Currency,
      context.LegalEntityKey, ct);
    if (!selected.Succeeded)
      return new(false, selected.ErrorCode == ErrorCodes.ScopeDenied
        ? "The exact trial balance is unavailable in your current accounting authority."
        : selected.Message ?? unresolved);
    if (selected.Value is null)
      return new(false, "No independently accepted trial balance exists for the exact period and context.");
    if (!selected.Value.IsCurrent)
      return new(false, selected.Value.CurrentnessBlocker ?? "The accepted trial balance is no longer current.");
    return new(true, "The exact sealed trial balance is independently accepted and current.");
  }

  /// <summary>
  /// A manually entered (pre-engine) materiality counts as approved only when its status is Approved and a separate Partner
  /// with a valid grant recorded the approval. A bare status flag never advances planning.
  /// </summary>
  private static async Task<bool> IndependentlyApprovedLegacyMaterialityAsync(IAuditSphereDbContext db, Guid firmId, Guid engagementId, CancellationToken ct)
  {
    var latest = await db.MaterialityAssessments.AsNoTracking()
      .Where(x => x.FirmId == firmId && x.EngagementId == engagementId)
      .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    return latest is { Status: MaterialityStatuses.Approved } && await MaterialityEngineService.HasIndependentPartnerApprovalAsync(db, latest, ct);
  }

  /// <summary>
  /// Local archive state is never presented as provider immutability: until a provider read-only state is observed, the
  /// lifecycle carries a compliance warning naming the provider status.
  /// </summary>
  private static string? ComplianceWarningFor(EngagementFileFreeze freeze) =>
    freeze.ExternalReadOnly == ExternalReadOnlyStates.Observed
      ? null
      : $"Provider protection state is {freeze.ExternalReadOnly}. AuditSphere does not claim provider immutability.";

  private static CommandResult<EngagementLifecycleReport> Success(
    Engagement engagement, string clientName, EngagementLifecycleSummary summary, DateTimeOffset now) =>
    CommandResult<EngagementLifecycleReport>.Ok(new(
      engagement.Id, engagement.PracticeClientId, clientName, engagement.ServiceRoute, summary, now));
}
