using System.Data;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Documents;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Search;

/// <summary>One search hit: a record or page the actor can open right now, with a real application route.</summary>
public sealed record GlobalSearchHit(string Kind, string Title, string Detail, string Href);

public sealed record GlobalSearchResult(string Term, IReadOnlyList<GlobalSearchHit> Hits, bool Truncated);

/// <summary>
/// Bounded staff navigation search. Record hits apply the authorization of their destination routes.
/// Evidence results use locally retained metadata and leave file content and provider access to the owning workspace.
/// </summary>
public static partial class GlobalSearchQuery
{
  private sealed record PendingSearchHit(
    GlobalSearchHit Hit,
    AuthorizationRequest? Authorization = null,
    Guid? InvoiceId = null,
    (Guid DocumentId, int Version)? LibraryVersion = null);

  public const int MinimumTermLength = 2;
  public const int MaximumTermLength = 100;
  private const int PerKind = 6;
  private const int Candidates = 25;

  public const string Coverage =
    "Searches authorized practice records, technical guidance, workpapers, financial packages, accepted PBC filenames and recorded evidence references. Search covers metadata only. Emails and file contents are excluded.";

  public static class Kinds
  {
    public const string Client = "Client";
    public const string Engagement = "Engagement";
    public const string PbcRequest = "PBC request";
    public const string Lead = "Lead";
    public const string Invoice = "Invoice";
    public const string Library = "Technical library";
    public const string Page = "Page";
    public const string Document = "PBC document";
    public const string Workpaper = "Workpaper";
    public const string Package = "Financial package";
    public const string Evidence = "Evidence reference";
  }

  // The same role sets the destination routes authorize with.
  private static readonly string[] ClientRoles = ["Administrator", "Partner", "Manager", "Senior", "Staff", "CommercialManager", "EngagementLeader", "RelationshipManager"];
  private static readonly string[] EngagementRoles = ["Administrator", "Partner", "Manager", "Senior", "Staff", "EngagementLeader", "Auditor"];
  private static readonly string[] PbcRoles = PbcInboxWorkspaceQuery.StaffRoles;
  private static readonly string[] CommercialRoles = ["Administrator", "Partner", "Manager", "RelationshipManager"];
  private static readonly string[] FinanceRoles = ["FinanceManager", "FinanceReviewer"];

  private static readonly (string Title, string Href, string Keywords)[] Pages =
  [
    ("Portfolio", "/app", "home overview dashboard clients"),
    ("Practice leads", "/app/practice/leads", "crm opportunities proposals"),
    ("Commercial settings", "/app/practice/commercial-settings", "letterhead approval matrix discount quotation"),
    ("Practice time & tasks", "/app/practice/time", "timesheet tasks budget"),
    ("Firm finance", "/app/finance", "ledger invoices receipts billing"),
    ("Client accounting workspace", "/app/accounting", "periods books chart"),
    ("Accounting evidence queue", "/app/accounting/evidence", "reconciliation evidence"),
    ("COA and mappings", "/app/accounting/mappings", "chart of accounts taxonomy"),
    ("Adjustment journals", "/app/accounting/journals", "adjustments aje"),
    ("Audit differences", "/app/accounting/differences", "misstatements"),
    ("Audit file review", "/app/accounting/reviews", "financial package reviews statements"),
    ("Period roll-forward", "/app/accounting/rollforward", "opening balances"),
    ("Period restatements", "/app/accounting/restatements", "ias 8"),
    ("Currency remeasurement", "/app/accounting/remeasurement", "fx foreign exchange"),
    ("Group consolidation", "/app/consolidation", "group eliminations fx translation"),
    ("Audit program library", "/app/audit/library", "procedures program"),
    ("Operations", "/app/operations", "durable operations worker"),
    ("Firm administration", "/app/administration", "users roles access microsoft 365"),
    ("Project task progress", "/app/administration/project-progress", "progress tasks"),
  ];

  public static async Task<CommandResult<GlobalSearchResult>> SearchAsync(
    IAuditSphereDbContext db, ActorContext actor, string? term, CancellationToken ct = default)
  {
    var text = (term ?? string.Empty).Trim();
    if (text.Length < MinimumTermLength)
      return CommandResult<GlobalSearchResult>.Ok(new(text, [], false));
    if (text.Length > MaximumTermLength) text = text[..MaximumTermLength];

    // Staff-only surface: client identities and stale or disabled sessions get no results at all.
    var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == actor.UserId && x.FirmId == actor.FirmId, ct);
    if (user is null || user.Disabled || user.SessionEpoch != actor.SessionEpoch ||
        user.UserKind.Equals("Client", StringComparison.OrdinalIgnoreCase) ||
        actor.Roles.Contains("ClientUser", StringComparer.OrdinalIgnoreCase))
      return CommandResult<GlobalSearchResult>.Fail(ErrorCodes.ScopeDenied, "Access denied.");

    var now = DateTimeOffset.UtcNow;
    var grants = await db.RoleGrants.AsNoTracking()
      .Where(g => g.UserId == actor.UserId && g.FirmId == actor.FirmId && g.RevokedAt == null && (g.ExpiresAt == null || g.ExpiresAt > now))
      .Select(g => new { g.Role, g.ClientId, g.EngagementId })
      .ToListAsync(ct);
    if (grants.Count == 0)
      return CommandResult<GlobalSearchResult>.Ok(new(text, [], false));
    // Candidate scope per result kind comes only from grants whose role opens that kind's route, so an unrelated
    // firm-wide grant cannot crowd authorized records out of the bounded candidate set.
    (bool FirmWide, List<Guid> ClientIds, List<Guid> EngagementIds) ScopeFor(string[] roles)
    {
      var relevant = grants.Where(g => roles.Contains(g.Role, StringComparer.OrdinalIgnoreCase)).ToList();
      return (relevant.Any(g => g.ClientId is null && g.EngagementId is null),
        relevant.Where(g => g.ClientId.HasValue && g.EngagementId is null).Select(g => g.ClientId!.Value).Distinct().ToList(),
        relevant.Where(g => g.EngagementId.HasValue).Select(g => g.EngagementId!.Value).Distinct().ToList());
    }
    var lowered = text.ToLowerInvariant();
    var hits = new List<PendingSearchHit>();

    // Candidate sets use the actor's current role scopes; final disclosure is gated by one batched snapshot below.
    var (firmWide, clientIds, _) = ScopeFor(ClientRoles);
    var clients = await db.PracticeClients.AsNoTracking()
      .Where(c => c.FirmId == actor.FirmId && (firmWide || clientIds.Contains(c.Id)) &&
        (c.LegalName.ToLower().Contains(lowered) || (c.CommercialName != null && c.CommercialName.ToLower().Contains(lowered)) ||
         (c.RegistrationNumber != null && c.RegistrationNumber.ToLower().Contains(lowered))))
      .OrderBy(c => c.LegalName).ThenBy(c => c.Id).Take(Candidates)
      .Select(c => new
      {
        c.Id, c.LegalName, c.CommercialName, c.Status,
        IsArchived = db.ClientLifecycleEvents.AsNoTracking().Where(e => e.FirmId == c.FirmId && e.ClientId == c.Id)
          .OrderByDescending(e => e.Revision).Select(e => e.EventKind == ClientLifecycleEventKinds.Archived).FirstOrDefault()
      })
      .ToListAsync(ct);
    AddRoleCandidates(hits, clients, c => new AuthorizationRequest(actor.FirmId, c.Id,
        RequiredRoles: ClientRoles, InternalOnly: true),
      c => new(Kinds.Client, c.LegalName, $"{(c.IsArchived ? "Archived client" : "Client")} · {(string.IsNullOrWhiteSpace(c.CommercialName) ? c.Status : $"Trading as {c.CommercialName} · {c.Status}")}",
        $"/app/clients/{c.Id:D}"));

    // Engagements match on their own service route or their client's name.
    (firmWide, clientIds, var engagementIds) = ScopeFor(EngagementRoles);
    var engagements = await (
        from e in db.Engagements.AsNoTracking()
        join c in db.PracticeClients.AsNoTracking() on new { e.FirmId, Id = e.PracticeClientId } equals new { c.FirmId, c.Id }
        where e.FirmId == actor.FirmId && (firmWide || engagementIds.Contains(e.Id) || clientIds.Contains(e.PracticeClientId)) &&
          (c.LegalName.ToLower().Contains(lowered) || e.ServiceRoute.ToLower().Contains(lowered))
        orderby c.LegalName, e.PeriodEnd descending, e.Id
        select new { e.Id, e.ServiceRoute, e.PeriodStart, e.PeriodEnd, e.Status, ClientName = c.LegalName })
      .Take(Candidates).ToListAsync(ct);
    AddRoleCandidates(hits, engagements, e => new AuthorizationRequest(actor.FirmId,
        EngagementId: e.Id, RequiredRoles: EngagementRoles, InternalOnly: true),
      e => new(Kinds.Engagement, $"{e.ClientName} — {Blank(e.ServiceRoute, "Engagement")}",
        $"{Period(e.PeriodStart, e.PeriodEnd)} · {e.Status}", $"/app/engagements/{e.Id:D}"));

    (firmWide, clientIds, engagementIds) = ScopeFor(PbcRoles);
    var requests = await (
        from r in db.PbcRequests.AsNoTracking()
        join c in db.PracticeClients.AsNoTracking() on new { r.FirmId, Id = r.ClientId } equals new { c.FirmId, c.Id }
        where r.FirmId == actor.FirmId && (firmWide || engagementIds.Contains(r.EngagementId) || clientIds.Contains(r.ClientId)) &&
          (r.Objective.ToLower().Contains(lowered) || r.Area.ToLower().Contains(lowered) || c.LegalName.ToLower().Contains(lowered))
        orderby r.UpdatedAt descending, r.Id descending
        select new { r.Id, r.ClientId, r.EngagementId, r.Objective, r.Area, r.State, ClientName = c.LegalName })
      .Take(Candidates).ToListAsync(ct);
    AddRoleCandidates(hits, requests, r => new AuthorizationRequest(actor.FirmId, r.ClientId, r.EngagementId,
        RequiredRoles: PbcRoles, InternalOnly: true),
      r => new(Kinds.PbcRequest, Trim(r.Objective, 90), $"{r.ClientName} · {Blank(r.Area, "PBC")} · {r.State}",
        $"/app/engagements/{r.EngagementId:D}/pbc"));

    // Leads are firm-level commercial records: the leads route requires a firm-wide commercial grant.
    if (ScopeFor(CommercialRoles).FirmWide)
    {
      var leads = await db.Leads.AsNoTracking()
        .Where(l => l.FirmId == actor.FirmId && (l.Name.ToLower().Contains(lowered) ||
          (l.PrimaryContactName != null && l.PrimaryContactName.ToLower().Contains(lowered))))
        .OrderBy(l => l.Name).ThenBy(l => l.Id).Take(Candidates)
        .Select(l => new { l.Id, l.Name, l.Status, l.Source })
        .ToListAsync(ct);
      AddRoleCandidates(hits, leads, _ => new AuthorizationRequest(actor.FirmId, RequiredRoles: CommercialRoles,
        InternalOnly: true, RequireFirmWide: true),
        l => new(Kinds.Lead, l.Name, $"Lead · {l.Status} · {l.Source}", "/app/practice/leads"));
    }

    (firmWide, clientIds, _) = ScopeFor(FinanceRoles);
    var invoiceOversight = !firmWide && (await AdministratorOversightReadAuthorization.AuthorizeAsync(db, actor, ct)).Succeeded;
    if (invoiceOversight) firmWide = true; // Same audited invoice-read family; never a finance command grant.
    var invoices = await (
        from i in db.Invoices.AsNoTracking()
        join a in db.BillingAccounts.AsNoTracking() on new { i.FirmId, Id = i.BillingAccountId } equals new { a.FirmId, a.Id }
        join c in db.PracticeClients.AsNoTracking() on new { a.FirmId, Id = a.PracticeClientId } equals new { c.FirmId, c.Id }
        where i.FirmId == actor.FirmId && (firmWide || clientIds.Contains(a.PracticeClientId)) &&
          (i.InvoiceNumber.ToLower().Contains(lowered) || c.LegalName.ToLower().Contains(lowered))
        orderby i.CreatedAt descending, i.Id descending
        select new { i.Id, i.InvoiceNumber, i.Status, i.Total, i.Currency, ClientName = c.LegalName })
      .Take(Candidates).ToListAsync(ct);
    var authorizedInvoiceCandidates = 0;
    foreach (var invoice in invoices)
    {
      if (!await BillingService.CanOpenInvoiceAsync(db, actor, invoice.Id, ct)) continue;
      hits.Add(new PendingSearchHit(
        new(Kinds.Invoice, invoice.InvoiceNumber, $"{invoice.ClientName} · {invoice.Status} · {invoice.Total:N2} {invoice.Currency}".TrimEnd(),
          $"/app/practice/invoices/{invoice.Id:D}"), InvoiceId: invoice.Id));
      if (++authorizedInvoiceCandidates == PerKind + 1) break;
    }

    // Technical library: published versions the actor's audience allows; each hit names its version.
    var library = await TechnicalLibraryService.SearchAsync(db, actor, text, ct);
    hits.AddRange(library.Take(PerKind + 1).Select(h => new PendingSearchHit(
      new(Kinds.Library, $"{h.Code} — {h.Title}", $"{h.Category} · v{h.Version} · {Trim(h.Snippet, 90)}", $"/app/library/{h.DocumentId:D}"),
      LibraryVersion: (h.DocumentId, h.Version))));

    // Pages are navigation, not data: each route still authorizes its own content when opened.
    var pages = Pages.Where(p => p.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
        p.Keywords.Contains(text, StringComparison.OrdinalIgnoreCase))
      .Take(PerKind + 1).ToArray();
    hits.AddRange(pages.Select(p => new PendingSearchHit(new(Kinds.Page, p.Title, "Page", p.Href))));

    await AddEvidenceHitsAsync(db, actor, lowered, ScopeFor, hits, ct);
    return CommandResult<GlobalSearchResult>.Ok(await AuthorizeAndLimitHitsAsync(db, actor, text, hits, ct));
  }

  private static void AddRoleCandidates<T>(List<PendingSearchHit> hits, IReadOnlyList<T> candidates,
    Func<T, AuthorizationRequest> authorization, Func<T, GlobalSearchHit> project)
  {
    foreach (var candidate in candidates)
      hits.Add(new PendingSearchHit(project(candidate), authorization(candidate)));
  }

  private static async Task<GlobalSearchResult> AuthorizeAndLimitHitsAsync(IAuditSphereDbContext db, ActorContext actor,
    string term, IReadOnlyList<PendingSearchHit> pending, CancellationToken ct)
  {
    var requestIndexes = pending.Select((item, index) => (item, index))
      .Where(pair => pair.item.Authorization is not null).ToArray();
    var callerTransaction = AuthorizationDecision.HasCallerTransaction(db);
    IReadOnlyList<CommandResult> authorizationResults = [];
    if (requestIndexes.Length > 0)
    {
      if (callerTransaction)
        authorizationResults = requestIndexes.Select(_ => CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.")).ToArray();
      else
      {
        AuthorizationDecision.ReadSnapshot snapshot;
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
        {
          snapshot = await AuthorizationDecision.CaptureReadSnapshotAsync(db, actor,
            requestIndexes.Select(pair => pair.item.Authorization!).ToArray(), ct);
          await tx.CommitAsync(ct);
        }
        authorizationResults = snapshot.Evaluate(DateTimeOffset.UtcNow);
      }
    }

    var authorizationByIndex = requestIndexes.Select((pair, index) => (pair.index, result: authorizationResults[index]))
      .ToDictionary(pair => pair.index, pair => pair.result);
    HashSet<(Guid DocumentId, int Version)>? currentLibraryVersions = null;
    if (!callerTransaction && pending.Any(item => item.LibraryVersion.HasValue))
      currentLibraryVersions = (await TechnicalLibraryService.SearchAsync(db, actor, term, ct))
        .Select(hit => (hit.DocumentId, hit.Version)).ToHashSet();

    var visible = new List<GlobalSearchHit>();
    var counts = new Dictionary<string, int>(StringComparer.Ordinal);
    var truncated = false;
    for (var index = 0; index < pending.Count; index++)
    {
      var item = pending[index];
      if (authorizationByIndex.TryGetValue(index, out var authorization) && !authorization.Succeeded) continue;
      if (item.InvoiceId is { } invoiceId)
      {
        if (callerTransaction || !await BillingService.CanOpenInvoiceAsync(db, actor, invoiceId, ct)) continue;
      }
      if (item.LibraryVersion is { } version &&
          (currentLibraryVersions is null || !currentLibraryVersions.Contains(version))) continue;

      var count = counts.GetValueOrDefault(item.Hit.Kind);
      if (count == PerKind)
      {
        truncated = true;
        continue;
      }
      counts[item.Hit.Kind] = count + 1;
      visible.Add(item.Hit);
    }
    return new GlobalSearchResult(term, visible, truncated);
  }

  private static string Blank(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
  private static string Period(string start, string end) =>
    string.IsNullOrWhiteSpace(start) && string.IsNullOrWhiteSpace(end) ? "Period not set" : $"{start} to {end}";
  private static string Trim(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";
}
