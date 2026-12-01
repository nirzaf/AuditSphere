using System.Data;
using System.Globalization;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record ClientProgressFilter(string Search, string ClientState, string? Service, string? PeriodFrom, string? PeriodTo);
public sealed record PortfolioClientProgressRow(Guid ClientId, string ClientName, bool IsArchived, int VisibleEngagementCount,
  bool CanOpenClient, IReadOnlyList<EngagementProgressView> EngagementPreview, bool HasMoreEngagements);
public sealed record PortfolioClientProgressPage(ClientProgressFilter Filter, int Page, int PageSize, int TotalClients,
  int TotalVisibleEngagements, int? ZeroVisibleEngagementClients, DateTimeOffset EvaluatedAtUtc,
  IReadOnlyList<string> ServiceOptions, IReadOnlyList<PortfolioClientProgressRow> Items);
public sealed record ClientProgressEngagementPage(Guid ClientId, ClientProgressFilter Filter, int Page, int PageSize,
  int TotalVisibleEngagements, DateTimeOffset EvaluatedAtUtc, IReadOnlyList<EngagementProgressView> Items);

public static partial class PortfolioQuery
{
  private const int ClientPreviewSize = 3;
  private const int ProgressServiceOptionLimit = 100;

  public static async Task<CommandResult<PortfolioClientProgressPage>> ClientProgressAsync(
    IAuditSphereDbContext db, ActorContext actor, ClientProgressFilter input, int page = 0, int pageSize = ProgressPageSize,
    CancellationToken ct = default)
  {
    var filter = NormalizeProgressFilter(input, page, pageSize);
    if (filter is null) return InvalidProgressRequest<PortfolioClientProgressPage>();
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<PortfolioClientProgressPage>.Fail(ErrorCodes.GateBlocked, "Progress requires an independent read snapshot.");

    Scope scope;
    List<PortfolioClient> rows;
    IReadOnlyList<EngagementProgressQuery.ProgressSnapshot> previews;
    List<AuthorizationRequest> finalRequests;
    HashSet<Guid> openClients;
    List<string> serviceOptions;
    int totalClients, totalEngagements;
    int? zeroEngagements;
    var evaluatedAt = DateTimeOffset.UtcNow;

    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var current = await ScopeAsync(db, actor, ct, EngagementProgressQuery.ReadRoles, caseInsensitiveRoles: true);
      if (current is null) return DeniedProgress<PortfolioClientProgressPage>();
      scope = current;
      var visible = VisibleEngagements(db, actor, scope);
      serviceOptions = await ProgressServicesAsync(visible, ct);
      if (filter.Service is not null && !serviceOptions.Contains(filter.Service, StringComparer.Ordinal) &&
          !await visible.AnyAsync(e => e.ServiceRoute == filter.Service, ct))
        return InvalidProgressRequest<PortfolioClientProgressPage>();

      var engagements = MatchingProgressEngagements(db, actor, visible, filter);
      var clients = MatchingProgressClients(db, actor, scope, filter, engagements);
      totalClients = await clients.CountAsync(ct);
      totalEngagements = await engagements.CountAsync(e => clients.Any(c => c.Id == e.ClientId), ct);
      zeroEngagements = HasEngagementFilter(filter) ? null :
        await clients.CountAsync(c => !engagements.Any(e => e.ClientId == c.Id), ct);
      rows = await clients.OrderBy(c => c.LegalName).ThenBy(c => c.Id).Skip(page * pageSize).Take(pageSize)
        .Select(c => new PortfolioClient(c.Id, c.LegalName, engagements.Count(e => e.ClientId == c.Id), c.IsArchived))
        .ToListAsync(ct);
      var ids = rows.Select(c => c.Id).ToArray();
      var candidates = await db.PracticeClients.AsNoTracking()
        .Where(c => c.FirmId == actor.FirmId && ids.Contains(c.Id))
        .SelectMany(c => engagements.Where(e => e.ClientId == c.Id)
          .OrderByDescending(e => e.PeriodEnd != null).ThenByDescending(e => e.PeriodEnd).ThenBy(e => e.Id)
          .Take(ClientPreviewSize))
        .OrderBy(c => c.ClientId).ThenByDescending(c => c.PeriodEnd != null).ThenByDescending(c => c.PeriodEnd).ThenBy(c => c.Id)
        .Select(c => c.Engagement).ToListAsync(ct);
      previews = await EngagementProgressQuery.BuildAsync(db, actor, candidates, includeSteps: false, ct);

      finalRequests = [.. scope.Requests];
      openClients = [];
      var clientAuthority = await AuthorizationDecision.LoadBatchAuthorizationSnapshotAsync(db, actor, ids, null,
        includeGrantTargets: false, ct);
      foreach (var row in rows)
      {
        var request = WorkspaceQuery.ContextClientReadRequest(actor, row.Id);
        if (!clientAuthority.Authorize(actor, request, DateTimeOffset.UtcNow).Succeeded) continue;
        openClients.Add(row.Id);
        finalRequests.Add(request);
      }
      await snapshot.CommitAsync(ct);
    }

    var authorized = await FinalClientProgressAsync(db, actor, finalRequests, previews, ct);
    if (!authorized.Succeeded) return DeniedProgress<PortfolioClientProgressPage>();
    // Preserve the exact bounded preview ordering selected by the query.
    var summaries = authorized.Value!.ToLookup(e => e.ClientId);
    var items = rows.Select(c =>
    {
      var matches = summaries[c.Id].ToArray();
      return new PortfolioClientProgressRow(c.Id, c.Name, c.IsArchived, c.Engagements,
        openClients.Contains(c.Id), matches, c.Engagements > matches.Length);
    }).ToArray();
    if (items.Any(c => c.EngagementPreview.Count != Math.Min(ClientPreviewSize, c.VisibleEngagementCount)))
      return DeniedProgress<PortfolioClientProgressPage>();
    return CommandResult<PortfolioClientProgressPage>.Ok(new(filter, page, pageSize, totalClients, totalEngagements,
      zeroEngagements, evaluatedAt, serviceOptions, items));
  }

  public static async Task<CommandResult<ClientProgressEngagementPage>> ClientProgressEngagementsAsync(
    IAuditSphereDbContext db, ActorContext actor, Guid clientId, ClientProgressFilter input, int page = 0,
    int pageSize = ProgressPageSize, CancellationToken ct = default)
  {
    var filter = NormalizeProgressFilter(input, page, pageSize);
    if (filter is null || clientId == Guid.Empty) return InvalidProgressRequest<ClientProgressEngagementPage>();
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<ClientProgressEngagementPage>.Fail(ErrorCodes.GateBlocked, "Progress requires an independent read snapshot.");

    Scope scope;
    IReadOnlyList<EngagementProgressQuery.ProgressSnapshot> summaries;
    int total;
    var evaluatedAt = DateTimeOffset.UtcNow;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var current = await ScopeAsync(db, actor, ct, EngagementProgressQuery.ReadRoles, caseInsensitiveRoles: true);
      if (current is null || !await VisibleClients(db, actor, current).AnyAsync(c => c.Id == clientId, ct))
        return DeniedProgress<ClientProgressEngagementPage>();
      scope = current;
      var visible = VisibleEngagements(db, actor, scope);
      if (filter.Service is not null && !await visible.AnyAsync(e => e.ServiceRoute == filter.Service, ct))
        return InvalidProgressRequest<ClientProgressEngagementPage>();
      var engagements = MatchingProgressEngagements(db, actor, visible, filter);
      var clientMatch = MatchingProgressClients(db, actor, scope, filter, engagements).Where(c => c.Id == clientId);
      var matching = engagements.Where(e => e.ClientId == clientId && clientMatch.Any());
      total = await matching.CountAsync(ct);
      var candidates = await matching.OrderByDescending(e => e.PeriodEnd != null).ThenByDescending(e => e.PeriodEnd)
        .ThenBy(e => e.Id).Skip(page * pageSize).Take(pageSize).Select(e => e.Engagement).ToListAsync(ct);
      summaries = await EngagementProgressQuery.BuildAsync(db, actor, candidates, includeSteps: false, ct);
      await snapshot.CommitAsync(ct);
    }

    var authorized = await FinalClientProgressAsync(db, actor, scope.Requests, summaries, ct);
    return authorized.Succeeded
      ? CommandResult<ClientProgressEngagementPage>.Ok(new(clientId, filter, page, pageSize, total, evaluatedAt, authorized.Value!))
      : DeniedProgress<ClientProgressEngagementPage>();
  }

  private static async Task<CommandResult<IReadOnlyList<EngagementProgressView>>> FinalClientProgressAsync(
    IAuditSphereDbContext db, ActorContext actor, List<AuthorizationRequest> requests,
    IReadOnlyList<EngagementProgressQuery.ProgressSnapshot> summaries, CancellationToken ct)
  {
    AuthorizationDecision.ReadSnapshot authority;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      authority = await EngagementProgressQuery.CaptureSnapshotsAsync(db, actor, summaries, requests, ct);
      await snapshot.CommitAsync(ct);
    }
    return EngagementProgressQuery.AuthorizeSnapshots(authority, summaries, requests.Count);
  }

  private sealed class ProgressClientCandidate
  {
    public required Guid Id { get; init; }
    public required string LegalName { get; init; }
    public required bool IsArchived { get; init; }
  }

  private sealed class ProgressEngagementCandidate
  {
    public required Guid Id { get; init; }
    public required Guid ClientId { get; init; }
    public string? PeriodEnd { get; init; }
    public required Engagement Engagement { get; init; }
  }
  private sealed record ProgressPeriod(Guid Id, string? Start, string? End);

  private static IQueryable<ProgressClientCandidate> MatchingProgressClients(IAuditSphereDbContext db, ActorContext actor,
    Scope scope, ClientProgressFilter filter, IQueryable<ProgressEngagementCandidate> engagements)
  {
    var clients = VisibleClients(db, actor, scope);
    if (filter.Search.Length != 0)
    {
      var term = filter.Search.ToLowerInvariant();
      clients = Guid.TryParseExact(term, "D", out var id)
        ? clients.Where(c => c.Id == id || c.LegalName.ToLower().Contains(term))
        : clients.Where(c => c.LegalName.ToLower().Contains(term));
    }
    if (HasEngagementFilter(filter)) clients = clients.Where(c => engagements.Any(e => e.ClientId == c.Id));
    var states = clients.Select(c => new ProgressClientCandidate
    {
      Id = c.Id,
      LegalName = c.LegalName,
      IsArchived = db.ClientLifecycleEvents.AsNoTracking().Where(e => e.FirmId == c.FirmId && e.ClientId == c.Id)
        .OrderByDescending(e => e.Revision).Select(e => e.EventKind == ClientLifecycleEventKinds.Archived).FirstOrDefault()
    });
    return filter.ClientState switch
    {
      "current" => states.Where(c => !c.IsArchived),
      "archived" => states.Where(c => c.IsArchived),
      _ => states
    };
  }

  private static IQueryable<ProgressEngagementCandidate> MatchingProgressEngagements(IAuditSphereDbContext db, ActorContext actor,
    IQueryable<Engagement> visible, ClientProgressFilter filter)
  {
    if (filter.Service is { } service) visible = visible.Where(e => e.ServiceRoute == service);
    // Engagement periods are retained strings. PostgreSQL validates the complete Gregorian date
    // without throwing on malformed historical records. Invalid periods sort after valid periods
    // and do not enter any overlap filter.
    var periods = db.Database.SqlQuery<ProgressPeriod>($$"""
      SELECT id AS "Id", CASE WHEN valid_period THEN period_start COLLATE "C" END AS "Start",
        CASE WHEN valid_period THEN period_end COLLATE "C" END AS "End"
      FROM (
        SELECT id, period_start, period_end,
          period_start ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
          AND period_end ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
          AND pg_input_is_valid(period_start, 'date') AND pg_input_is_valid(period_end, 'date')
          AND period_start COLLATE "C" <= period_end COLLATE "C" AS valid_period
        FROM engagements WHERE firm_id = {{actor.FirmId}}
      ) AS period
      """);
    if (filter.PeriodFrom is { } from) periods = periods.Where(p => p.End != null && p.End.CompareTo(from) >= 0);
    if (filter.PeriodTo is { } to) periods = periods.Where(p => p.Start != null && p.Start.CompareTo(to) <= 0);
    return from engagement in visible
      join period in periods on engagement.Id equals period.Id
      select new ProgressEngagementCandidate
      {
        Id = engagement.Id,
        ClientId = engagement.PracticeClientId,
        PeriodEnd = period.End,
        Engagement = engagement
      };
  }

  private static Task<List<string>> ProgressServicesAsync(IQueryable<Engagement> visible, CancellationToken ct) =>
    visible.Select(e => e.ServiceRoute).Where(s => s.Length >= 2 && s.Length <= 50)
      .Distinct().OrderBy(s => s).Take(ProgressServiceOptionLimit).ToListAsync(ct);

  private static ClientProgressFilter? NormalizeProgressFilter(ClientProgressFilter input, int page, int size)
  {
    if (page is < 0 or > 10000 || size != ProgressPageSize || input.Search.Length > 100 ||
        input.Search.Any(char.IsControl) || input.ClientState is not ("current" or "archived" or "all") ||
        input.Service is { } service && (service.Length is < 2 or > 50 || service != service.Trim() || service.Any(char.IsControl)) ||
        !ValidProgressDate(input.PeriodFrom) || !ValidProgressDate(input.PeriodTo) ||
        input.PeriodFrom is not null && input.PeriodTo is not null && string.CompareOrdinal(input.PeriodFrom, input.PeriodTo) > 0)
      return null;
    return input with { Search = input.Search.Trim() };
  }

  private static bool ValidProgressDate(string? value) =>
    value is null || DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

  private static bool HasEngagementFilter(ClientProgressFilter filter) =>
    filter.Service is not null || filter.PeriodFrom is not null || filter.PeriodTo is not null;

  private static CommandResult<T> InvalidProgressRequest<T>() =>
    CommandResult<T>.Fail("request.invalid", "Choose a valid client progress filter and page.");

  private static CommandResult<T> DeniedProgress<T>() =>
    CommandResult<T>.Fail(ErrorCodes.ScopeDenied, "Client progress unavailable in your current scope.");
}
