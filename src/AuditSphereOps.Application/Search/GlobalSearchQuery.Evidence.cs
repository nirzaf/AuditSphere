using System.Data;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Accounting;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Engagements;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Search;

public static partial class GlobalSearchQuery
{
  private sealed record EvidenceCandidate(Guid ClientId, Guid EngagementId, string[] Roles, GlobalSearchHit Hit);

  private static async Task<bool> AddEvidenceHitsAsync(IAuditSphereDbContext db, ActorContext actor, string term,
    Func<string[], (bool FirmWide, List<Guid> ClientIds, List<Guid> EngagementIds)> scopeFor,
    List<GlobalSearchHit> hits, CancellationToken ct)
  {
    var firm = actor.FirmId;
    var found = new List<EvidenceCandidate>();
    var exact = Guid.TryParse(term, out var parsed) ? (Guid?)parsed : null;
    // Each category uses the role family of its detail page, and bounds SQL before materializing metadata.
    IQueryable<Engagement> Visible((bool FirmWide, List<Guid> ClientIds, List<Guid> EngagementIds) scope) =>
      db.Engagements.AsNoTracking().Where(e => e.FirmId == firm &&
        (scope.FirmWide || scope.ClientIds.Contains(e.PracticeClientId) || scope.EngagementIds.Contains(e.Id)));
    static bool HasScope((bool FirmWide, List<Guid> ClientIds, List<Guid> EngagementIds) scope) =>
      scope.FirmWide || scope.ClientIds.Count > 0 || scope.EngagementIds.Count > 0;

    var documentScope = scopeFor(PbcRoles);
    if (HasScope(documentScope))
    {
      var documents = await (from item in db.PbcAcceptanceReceipts.AsNoTracking()
        join request in db.PbcRequests.AsNoTracking()
          on new { item.FirmId, item.ClientId, item.EngagementId, Id = item.PbcRequestId }
          equals new { request.FirmId, request.ClientId, request.EngagementId, request.Id }
        join engagement in Visible(documentScope)
          on new { item.FirmId, item.EngagementId, item.ClientId }
          equals new { engagement.FirmId, EngagementId = engagement.Id, ClientId = engagement.PracticeClientId }
        join client in db.PracticeClients.AsNoTracking() on new { item.FirmId, Id = item.ClientId } equals new { client.FirmId, client.Id }
        where item.FirmId == firm && (item.PbcUploadIntentId == exact || item.FileName.ToLower().Contains(term))
        orderby item.AcceptedAt descending, item.Id descending
        select new { item.ClientId, item.EngagementId, item.FileName, request.Area, client.LegalName })
        .Take(Candidates).ToListAsync(ct);
      found.AddRange(documents.Select(d => new EvidenceCandidate(d.ClientId, d.EngagementId, PbcRoles,
        new(Kinds.Document, Trim(d.FileName, 100), $"{d.LegalName} · Accepted PBC document · {d.Area}",
          $"/app/engagements/{d.EngagementId:D}/pbc"))));
    }

    var workpaperRoles = AuditPlanningService.PlanningRoles;
    var workpaperScope = scopeFor(workpaperRoles);
    if (HasScope(workpaperScope))
    {
      var papers = await (from paper in db.Workpapers.AsNoTracking()
        join engagement in Visible(workpaperScope)
          on new { paper.FirmId, paper.EngagementId, paper.ClientId }
          equals new { engagement.FirmId, EngagementId = engagement.Id, ClientId = engagement.PracticeClientId }
        join client in db.PracticeClients.AsNoTracking() on new { paper.FirmId, Id = paper.ClientId } equals new { client.FirmId, client.Id }
        where paper.FirmId == firm && (paper.Id == exact || paper.Index.ToLower().Contains(term) || paper.Title.ToLower().Contains(term))
        orderby paper.Index, paper.Id
        select new { paper.Id, paper.ClientId, paper.EngagementId, paper.Index, paper.Title, paper.Status, client.LegalName })
        .Take(Candidates).ToListAsync(ct);
      found.AddRange(papers.Select(p => new EvidenceCandidate(p.ClientId, p.EngagementId, workpaperRoles,
        new(Kinds.Workpaper, Trim($"{p.Index} · {p.Title}", 110), $"{p.LegalName} · {p.Status}", $"/app/audit/workpapers/{p.Id:D}"))));
    }

    var packageRoles = FinancialPackageWorkspaceQuery.Roles;
    var packageScope = scopeFor(packageRoles);
    if (HasScope(packageScope))
    {
      var packages = await (from package in db.FinancialPackages.AsNoTracking()
        join engagement in Visible(packageScope)
          on new { package.FirmId, package.EngagementId, package.ClientId }
          equals new { engagement.FirmId, EngagementId = engagement.Id, ClientId = engagement.PracticeClientId }
        join client in db.PracticeClients.AsNoTracking() on new { package.FirmId, Id = package.ClientId } equals new { client.FirmId, client.Id }
        where package.FirmId == firm && (package.Id == exact || package.Framework.ToLower().Contains(term) ||
          package.PeriodStart.Contains(term) || package.PeriodEnd.Contains(term) || client.LegalName.ToLower().Contains(term))
        orderby package.PeriodEnd descending, package.CreatedAt descending, package.Id descending
        select new { package.Id, package.ClientId, package.EngagementId, package.Framework, package.PeriodStart, package.PeriodEnd,
          package.Status, client.LegalName })
        .Take(Candidates).ToListAsync(ct);
      found.AddRange(packages.Select(p => new EvidenceCandidate(p.ClientId, p.EngagementId, packageRoles,
        new(Kinds.Package, Trim($"{p.LegalName} · {p.Framework}", 110),
          $"{Period(p.PeriodStart, p.PeriodEnd)} · {p.Status}", $"/app/accounting/packages/{p.Id:D}"))));
    }

    var evidenceRoles = AccountingAnalysisReviewQuery.Roles;
    var evidenceScope = scopeFor(evidenceRoles);
    if (db is IClientAccountingDbContext accounting && HasScope(evidenceScope))
    {
      // A recorded reference can contain a private provider path. Search filters by it, and the result names the
      // owning local evidence record. The source screen alone owns disclosure of the reference itself.
      var references = await (from evidence in accounting.SpecialistAccountingSchedules.AsNoTracking()
        join engagement in Visible(evidenceScope)
          on new { evidence.FirmId, evidence.EngagementId, evidence.ClientId }
          equals new { engagement.FirmId, EngagementId = engagement.Id, ClientId = engagement.PracticeClientId }
        join period in accounting.ClientReportingPeriods.AsNoTracking()
          on new { evidence.FirmId, evidence.ClientId, PeriodId = evidence.PeriodId }
          equals new { period.FirmId, period.ClientId, PeriodId = period.Id }
        join client in db.PracticeClients.AsNoTracking() on new { evidence.FirmId, Id = evidence.ClientId } equals new { client.FirmId, client.Id }
        where evidence.FirmId == firm && evidence.EvidenceReference != "" &&
          (evidence.Id == exact || evidence.EvidenceReference.ToLower().Contains(term))
        orderby evidence.CreatedAt descending, evidence.Id descending
        select new { evidence.Id, evidence.ClientId, evidence.EngagementId, evidence.Area, period.PeriodCode, client.LegalName })
        .Take(Candidates).ToListAsync(ct);
      found.AddRange(references.Select(e => new EvidenceCandidate(e.ClientId, e.EngagementId, evidenceRoles,
        new(Kinds.Evidence, $"{e.Area} evidence reference",
          $"{e.LegalName} · {e.PeriodCode}", $"/app/accounting/evidence/SPECIALIST/{e.Id:D}"))));
    }

    if (found.Count == 0 || AuthorizationDecision.HasCallerTransaction(db)) return false;
    var requests = found.Select(item => new AuthorizationRequest(firm, item.ClientId, item.EngagementId, item.Roles, InternalOnly: true)).ToArray();
    AuthorizationDecision.ReadSnapshot current;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      current = await AuthorizationDecision.CaptureReadSnapshotAsync(db, actor, requests, ct);
      await snapshot.CommitAsync(ct);
    }
    var authorized = current.Evaluate(DateTimeOffset.UtcNow);
    var truncated = false;
    foreach (var group in found.Where((_, index) => authorized[index].Succeeded).GroupBy(item => item.Hit.Kind, StringComparer.Ordinal))
    {
      var page = group.Take(PerKind + 1).ToArray();
      truncated |= page.Length > PerKind;
      hits.AddRange(page.Take(PerKind).Select(item => item.Hit));
    }
    return truncated;
  }
}
