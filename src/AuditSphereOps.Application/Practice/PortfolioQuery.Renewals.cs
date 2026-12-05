using System.Data;
using System.Globalization;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Application.Practice;

public sealed record RenewalFee(string Amount, string Currency);
public sealed record RenewalRow(Guid ClientId, string ClientName, Guid SourceEngagementId, string ServiceRoute,
  string SourcePeriodStart, string SourcePeriodEnd, string NextPeriodStart, string NextPeriodEnd,
  string Status, RenewalFee? PriorFee);
public sealed record RenewalCounts(int Overdue, int DueToday, int Upcoming, int Exists, int Overlap);
public sealed record RenewalPage(string Search, string Status, int Page, int PageSize, int Total,
  DateOnly AsOfDate, DateOnly ThroughDate, bool CanReadPriorFees, RenewalCounts Counts, IReadOnlyList<RenewalRow> Items);

public static partial class PortfolioQuery
{
  private const int RenewalPageSize = 25;
  private const int RenewalLookaheadDays = 90;

  public static async Task<CommandResult<RenewalPage>> RenewalsAsync(IAuditSphereDbContext db, ActorContext actor,
    string search, string status, int page, CancellationToken ct = default)
  {
    if (search.Length > 100 || search.Any(char.IsControl) || page is < 0 or > 10000 ||
        status is not ("all" or "OVERDUE" or "DUE_TODAY" or "UPCOMING" or "EXISTS" or "OVERLAP"))
      return CommandResult<RenewalPage>.Fail("request.invalid", "Invalid annual renewal filters.");
    if (AuthorizationDecision.HasCallerTransaction(db))
      return CommandResult<RenewalPage>.Fail(ErrorCodes.GateBlocked, "Annual renewals require an independent read snapshot.");

    search = search.Trim();
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var through = today.AddDays(RenewalLookaheadDays);
    var todayIso = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var feeRequest = FeeAgreementService.CommercialReadRequest(actor);
    List<AuthorizationRequest> authority;
    RenewalPage result;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      var roles = EngagementCreationWorkspace.DraftRoles;
      var scope = await ScopeAsync(db, actor, ct, roles, caseInsensitiveRoles: true);
      // Renewal rows reason about all periods of a client and link to the client-scoped preparation command.
      // An engagement grant cannot establish that a successor is missing.
      if (scope is null || !scope.FirmWide && scope.Clients.Length == 0) return RenewalsDenied();
      scope = scope with { Engagements = [] };
      authority = scope.Requests.Where(r => r.EngagementId is null).ToList();
      var canReadFees = (await AuthorizationDecision.AuthorizeAsync(db, actor, feeRequest, ct)).Succeeded;
      if (canReadFees) authority.Add(feeRequest);

      var clients = VisibleClients(db, actor, scope).Where(c => db.ClientSafetyStates.Any(s => s.FirmId == c.FirmId && s.Id == c.Id) &&
        !db.ClientLifecycleEvents.Where(e => e.FirmId == c.FirmId && e.ClientId == c.Id).OrderByDescending(e => e.Revision)
          .Select(e => e.EventKind == ClientLifecycleEventKinds.Archived).FirstOrDefault());
      if (search.Length != 0)
      {
        var term = search.ToLowerInvariant();
        clients = Guid.TryParseExact(term, "D", out var clientId)
          ? clients.Where(c => c.Id == clientId || c.LegalName.ToLower().Contains(term))
          : clients.Where(c => c.LegalName.ToLower().Contains(term));
      }

      var engagements = db.Engagements.AsNoTracking().Where(e => e.FirmId == actor.FirmId);
      var validPeriods = ValidRenewalEngagementPeriods(db, actor.FirmId);
      var candidates = from period in AnnualRenewalPeriods(db, actor.FirmId, scope, through)
        join client in clients on period.ClientId equals client.Id
        join source in engagements on period.SourceId equals source.Id
        let exists = validPeriods.Any(e => e.ClientId == client.Id && e.ServiceRoute == source.ServiceRoute &&
          e.PeriodStart == period.NextStart && e.PeriodEnd == period.NextEnd)
        let overlaps = validPeriods.Any(e => e.ClientId == client.Id && e.ServiceRoute == source.ServiceRoute &&
          string.Compare(e.PeriodStart, period.NextEnd) <= 0 && string.Compare(e.PeriodEnd, period.NextStart) >= 0)
        select new
        {
          ClientId = client.Id, ClientName = client.LegalName, Source = source, Period = period,
          Status = exists ? "EXISTS" : overlaps ? "OVERLAP" : string.Compare(period.NextStart, todayIso) < 0 ? "OVERDUE" :
            period.NextStart == todayIso ? "DUE_TODAY" : "UPCOMING"
        };
      var counts = await candidates.GroupBy(r => r.Status).Select(g => new { Status = g.Key, Count = g.Count() })
        .ToDictionaryAsync(x => x.Status, x => x.Count, ct);
      var total = status == "all" ? counts.Values.Sum() : counts.GetValueOrDefault(status);
      var filtered = status == "all" ? candidates : candidates.Where(r => r.Status == status);
      var rows = await filtered.OrderBy(r => r.Period.NextStart).ThenBy(r => r.ClientName).ThenBy(r => r.Source.Id)
        .Skip(page * RenewalPageSize).Take(RenewalPageSize).ToListAsync(ct);
      var fees = canReadFees ? await PriorRenewalFeesAsync(db, actor.FirmId, rows.Select(r => r.Source.Id).ToArray(), ct) : [];
      var items = new List<RenewalRow>(rows.Count);
      foreach (var row in rows)
      {
        var fields = AnnualEngagementPreparationWorkspace.Suggest(row.Source);
        if (fields is null || fields.PeriodStart != row.Period.NextStart || fields.PeriodEnd != row.Period.NextEnd)
          return CommandResult<RenewalPage>.Fail(ErrorCodes.GateBlocked, "Annual source periods require reconciliation.");
        authority.Add(new(actor.FirmId, row.ClientId, row.Source.Id, roles, InternalOnly: true));
        items.Add(new(row.ClientId, row.ClientName, row.Source.Id, fields.ServiceRoute, row.Source.PeriodStart,
          row.Source.PeriodEnd, fields.PeriodStart, fields.PeriodEnd, row.Status, fees.GetValueOrDefault(row.Source.Id)));
      }
      result = new(search, status, page, RenewalPageSize, total, today, through, canReadFees,
        new(counts.GetValueOrDefault("OVERDUE"), counts.GetValueOrDefault("DUE_TODAY"), counts.GetValueOrDefault("UPCOMING"),
          counts.GetValueOrDefault("EXISTS"), counts.GetValueOrDefault("OVERLAP")), items);
      await snapshot.CommitAsync(ct);
    }

    AuthorizationDecision.ReadSnapshot current;
    await using (var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
    {
      current = await AuthorizationDecision.CaptureReadSnapshotAsync(db, actor, authority, ct);
      await snapshot.CommitAsync(ct);
    }
    return current.Evaluate(DateTimeOffset.UtcNow).All(r => r.Succeeded)
      ? CommandResult<RenewalPage>.Ok(result) : RenewalsDenied();
  }

  private sealed record RenewalPeriod(Guid SourceId, Guid ClientId, string NextStart, string NextEnd);
  private sealed record RenewalEngagementPeriod(Guid Id, Guid ClientId, string ServiceRoute, string PeriodStart, string PeriodEnd);

  private static IQueryable<RenewalEngagementPeriod> ValidRenewalEngagementPeriods(IAuditSphereDbContext db, Guid firmId) =>
    db.Database.SqlQuery<RenewalEngagementPeriod>($$"""
      SELECT id AS "Id", practice_client_id AS "ClientId", service_route AS "ServiceRoute",
        period_start COLLATE "C" AS "PeriodStart", period_end COLLATE "C" AS "PeriodEnd"
      FROM engagements
      WHERE firm_id = {{firmId}}
        AND period_start ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
        AND period_end ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
        AND pg_input_is_valid(period_start, 'date')
        AND pg_input_is_valid(period_end, 'date')
        AND period_start COLLATE "C" <= period_end COLLATE "C"
      """);

  private static IQueryable<RenewalPeriod> AnnualRenewalPeriods(IAuditSphereDbContext db, Guid firmId, Scope scope, DateOnly through) =>
    db.Database.SqlQuery<RenewalPeriod>($$"""
      SELECT id AS "SourceId", practice_client_id AS "ClientId",
        to_char(period_end_date + 1, 'YYYY-MM-DD') AS "NextStart",
        to_char((period_end_date + 1 + interval '1 year')::date - 1, 'YYYY-MM-DD') AS "NextEnd"
      FROM (
        SELECT DISTINCT ON (practice_client_id, service_route) id, practice_client_id, period_end_date
        FROM (
          SELECT id, practice_client_id, service_route,
            CASE WHEN period_start ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' AND pg_input_is_valid(period_start, 'date') THEN period_start::date END AS period_start_date,
            CASE WHEN period_end ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' AND pg_input_is_valid(period_end, 'date') THEN period_end::date END AS period_end_date
          FROM engagements WHERE firm_id = {{firmId}} AND ({{scope.FirmWide}} OR practice_client_id = ANY ({{scope.Clients}}))
            AND length(service_route) BETWEEN 2 AND 50 AND service_route = btrim(service_route)
            AND length(btrim(service_profile_id)) BETWEEN 1 AND 100
        ) AS periods
        WHERE period_end_date < {{through}} AND period_end_date - period_start_date IN (364, 365)
        ORDER BY practice_client_id, service_route, period_end_date DESC, period_start_date DESC, id
      ) AS latest
      """);

  private static async Task<Dictionary<Guid, RenewalFee>> PriorRenewalFeesAsync(IAuditSphereDbContext db, Guid firmId,
    Guid[] sourceIds, CancellationToken ct)
  {
    // The owner serializes links and requires a single agreement per engagement. Treat ambiguous historical links as unavailable.
    var fees = await (from fee in db.EngagementFeeAgreements.AsNoTracking()
      join source in db.Engagements.AsNoTracking() on fee.EngagementId equals (Guid?)source.Id
      where fee.FirmId == firmId && source.FirmId == firmId && fee.PracticeClientId == source.PracticeClientId && sourceIds.Contains(source.Id)
      group fee by source.Id into linked
      where linked.Count() == 1
      select new { Id = linked.Key, Fee = linked.Max(f => f.AgreedFee), Currency = linked.Max(f => f.Currency) }).ToListAsync(ct);
    return fees.ToDictionary(f => f.Id, f => new RenewalFee(f.Fee.ToString(CultureInfo.InvariantCulture), f.Currency));
  }

  private static CommandResult<RenewalPage> RenewalsDenied() =>
    CommandResult<RenewalPage>.Fail(ErrorCodes.ScopeDenied, "Annual renewals require current client-wide or firm-wide engagement preparation access.");
}
