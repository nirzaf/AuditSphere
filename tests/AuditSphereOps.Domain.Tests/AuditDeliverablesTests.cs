using System.Data.Common;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Completion;
using AuditSphereOps.Application.Operations;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Application.Records;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Records;
using Microsoft.Extensions.Logging.Abstractions;
using AuditSphereOps.Domain.Accounting;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit.Abstractions;

namespace AuditSphereOps.Domain.Tests;

/// <summary>
/// STE package 5 with staffed role identities: anchored review notes and the Senior/Manager review hierarchy, the
/// Summary Review Memorandum and Partner clearance chain with staleness, the four opinions, the report trio, the
/// holding letter for a critical confirmation, the client comment and representation-letter loop, and PNG signing.
/// </summary>
[Trait("Profile", "Database")]
public sealed partial class AuditDeliverablesTests
{
  private readonly ITestOutputHelper _output;

  public AuditDeliverablesTests(ITestOutputHelper output) => _output = output;

  private static AppUser NewUser(Guid firmId, string name, string kind = "Staff") => new()
  {
    Id = Guid.NewGuid(), FirmId = firmId, Subject = name + Guid.NewGuid().ToString("N"), TenantId = "tenant-del", Email = $"{name}-{Guid.NewGuid():N}@example.test",
    DisplayName = name, UserKind = kind, CreatedAt = DateTimeOffset.UtcNow
  };

  private static async Task<World> SeedAsync(PgTestSchema pg, bool prepareHoldingRecipient = false)
  {
    var w = await SeedSupportedDeliverablesAsync(pg, prepareHoldingRecipient: prepareHoldingRecipient);
    var engagementId = w.EngagementId;
    // Completion prerequisites retain the independent review basis through the supported commands.
    await using var completionDb = new AuditSphereDbContext(pg.Options);
    var goingConcern = await AuditCompletionService.RecordGoingConcernAssessmentAsync(completionDb, w.A("senior", "Senior"),
      new(engagementId, null, new DateOnly(2027, 2, 1), new DateOnly(2028, 3, 31),
        "Reviewed", false, true, "QAR", "Forecast reviewed", ["synthetic-evidence:forecast"]));
    Assert.True(goingConcern.Succeeded, goingConcern.Message);
    var goingConcernReview = await AuditCompletionService.ReviewCompletionRecordAsync(completionDb, w.A("manager", "Manager"),
      "GOING_CONCERN", goingConcern.Value!.AssessmentId, goingConcern.Value.Revision);
    Assert.True(goingConcernReview.Succeeded, goingConcernReview.Message);
    var variance = await AuditCompletionService.RecordVarianceInvestigationAsync(completionDb, w.A("senior", "Senior"),
      new(engagementId, null, "Revenue", "FY2026", 100m, 105m, 10m, "QAR", null,
        ["synthetic-evidence:revenue-analysis"]));
    Assert.True(variance.Succeeded, variance.Message);
    var varianceReview = await AuditCompletionService.ReviewCompletionRecordAsync(completionDb, w.A("manager", "Manager"),
      "VARIANCE", variance.Value!.InvestigationId, variance.Value.Revision);
    Assert.True(varianceReview.Succeeded, varianceReview.Message);
    return w;
  }

  [Fact]
  public async Task DeliverableList_ProjectsMetadataAndSharesCurrentnessCalculation()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.A("manager", "Manager");
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      foreach (var kind in new[] { DeliverableKinds.AuditFindingsReport, DeliverableKinds.ManagementLetter,
                 DeliverableKinds.RepresentationLetter })
      {
        var generated = await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, kind);
        Assert.True(generated.Succeeded, $"{kind}: {generated.ErrorCode}: {generated.Message}");
      }
    }

    List<AuditDeliverable> deliverables;
    await using (var db = new AuditSphereDbContext(pg.Options))
      deliverables = await db.AuditDeliverables.AsNoTracking().Where(x => x.EngagementId == w.EngagementId)
        .OrderBy(x => x.Version).ToListAsync();
    Assert.Equal(3, deliverables.Count);
    var retainedContentBytes = deliverables.Sum(x => (long)x.Content.LongLength);

    var listReads = new DeliverableReadMeasurement();
    var listOptions = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(listReads).Options;
    IReadOnlyList<DeliverableView> listed;
    await using (var db = new AuditSphereDbContext(listOptions))
      listed = await AuditDeliverableService.ListAsync(db, manager, w.EngagementId);

    var currentReads = new DeliverableReadMeasurement();
    var currentOptions = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(currentReads).Options;
    bool current;
    await using (var db = new AuditSphereDbContext(currentOptions))
      current = await AuditDeliverableService.IsCurrentAsync(db, manager, deliverables[^1]);

    Assert.Equal(3, listed.Count);
    Assert.All(listed, row => Assert.True(row.Current, $"Generated {row.Kind} v{row.Version} should be current."));
    Assert.True(current);
    Assert.Equal(0, listReads.MaterializedContentBytes);
    Assert.True(listReads.ReaderCommands < 319,
      $"The 3-document list used {listReads.ReaderCommands} reader commands; the measured pre-change baseline was 319.");
    Assert.Equal(0, currentReads.MaterializedContentBytes);
    _output.WriteLine("PERF-DELIV-01: fixture={0} generated deliverables; retained content={1} bytes; " +
      "ListAsync reader commands={2}, materialized content={3} bytes; IsCurrentAsync reader commands={4}, materialized content={5} bytes.",
      deliverables.Count, retainedContentBytes, listReads.ReaderCommands, listReads.MaterializedContentBytes,
      currentReads.ReaderCommands, currentReads.MaterializedContentBytes);
  }

  private sealed class DeliverableReadMeasurement : DbCommandInterceptor, IMaterializationInterceptor
  {
    public int ReaderCommands { get; private set; }
    public long MaterializedContentBytes { get; private set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
      ReaderCommands++;
      return ValueTask.FromResult(result);
    }

    public object InitializedInstance(MaterializationInterceptionData materializationData, object entity)
    {
      if (entity is AuditDeliverable deliverable) MaterializedContentBytes += deliverable.Content.LongLength;
      return entity;
    }
  }

  [Fact]
  public async Task CompletionAndSrmRequireCurrentIndependentlyReviewedProcedureEvidence()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.A("manager", "Manager");
    var senior = w.A("senior", "Senior");
    var partner = w.A("partner", "Partner");
    await using var db = new AuditSphereDbContext(pg.Options);

    Assert.True((await AuditProgramService.ReviewResultAsync(db, senior,
      new(w.ResultId, AuditProcedureReviewDecisions.Reviewed, null))).Succeeded);
    Assert.True((await AuditFieldworkService.ApproveWorkprogramsAsync(db, manager,
      new(w.EngagementId, "Current independent review of the applicable workprogram."))).Succeeded);
    var current = await AuditFieldworkService.EvaluateCompletionForAuthorizedScopeAsync(db, w.FirmId, w.ClientId, w.EngagementId);
    Assert.DoesNotContain(current.Value!.Blockers, x => x.StartsWith($"procedure:{w.ProcedureCode}:", StringComparison.Ordinal));
    var firstSrm = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId &&
      x.Kind == DeliverableKinds.SummaryReviewMemorandum && x.SignedFromDeliverableId == null);

    await AdvanceCompletionInputThroughContactAsync(db, w);
    var stale = await AuditFieldworkService.EvaluateCompletionForAuthorizedScopeAsync(db, w.FirmId, w.ClientId, w.EngagementId);
    Assert.True(stale.Succeeded, stale.Message);
    Assert.Contains($"procedure:{w.ProcedureCode}:stale-generation", stale.Value!.Blockers);
    Assert.False(await AuditDeliverableService.IsCurrentAsync(db, manager, firstSrm));
    var listedStaleSrm = Assert.Single(await AuditDeliverableService.ListAsync(db, manager, w.EngagementId),
      x => x.Id == firstSrm.Id);
    Assert.False(listedStaleSrm.Current);

    var generated = await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId,
      "Regenerated memorandum records the current incomplete evidence after client inputs changed.");
    Assert.True(generated.Succeeded, $"{generated.ErrorCode}: {generated.Message}");
    var refreshedId = generated.Value;
    Assert.NotEqual(firstSrm.Id, refreshedId);
    var refreshed = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == refreshedId);
    Assert.True(await AuditDeliverableService.IsCurrentAsync(db, manager, refreshed),
      $"New SRM {refreshedId} is unexpectedly stale; retained digest {refreshed.InputDigest}.");
    var stillIncomplete = await AuditFieldworkService.EvaluateCompletionForAuthorizedScopeAsync(db, w.FirmId, w.ClientId, w.EngagementId);
    Assert.True(stillIncomplete.Succeeded, stillIncomplete.Message);
    Assert.Contains($"procedure:{w.ProcedureCode}:stale-generation", stillIncomplete.Value!.Blockers);
    var clearance = await AuditDeliverableService.PartnerClearAsync(db, partner, refreshedId,
      "Risk areas reviewed.", "Notes reviewed.");
    Assert.True(clearance.ErrorCode == ErrorCodes.GateBlocked,
      $"Expected {ErrorCodes.GateBlocked}; got {clearance.ErrorCode}: {clearance.Message}; SRM digest {refreshed.InputDigest}; blockers: {string.Join(", ", stillIncomplete.Value.Blockers)}");
    var retained = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == firstSrm.Id);
    Assert.Equal((firstSrm.InputDigest, firstSrm.ContentSha256, firstSrm.InputSummaryJson),
      (retained.InputDigest, retained.ContentSha256, retained.InputSummaryJson));
    Assert.Equal(firstSrm.Content, retained.Content);
  }

  [Fact]
  public async Task CompletionBlockersAndSrmCurrentnessIgnoreProcedureReadOrder()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var order = new CompletionProcedureReadOrder();
    var options = new DbContextOptionsBuilder<AuditSphereDbContext>(pg.Options).AddInterceptors(order).Options;
    await using var db = new AuditSphereDbContext(options);
    var manager = w.A("manager", "Manager");
    await AdvanceCompletionInputThroughContactAsync(db, w);
    var ascending = await AuditFieldworkService.EvaluateCompletionForAuthorizedScopeAsync(db, w.FirmId, w.ClientId, w.EngagementId);
    Assert.True(ascending.Succeeded, ascending.Message);
    Assert.Equal(164, ascending.Value!.Blockers.Count(x => x.StartsWith("applicability:", StringComparison.Ordinal)));
    Assert.Contains($"procedure:{w.ProcedureCode}:stale-generation", ascending.Value.Blockers);
    var generated = await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId,
      "Current incomplete evidence, compiled with ascending procedure reads.");
    Assert.True(generated.Succeeded, $"{generated.ErrorCode}: {generated.Message}");
    var srm = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == generated.Value);
    Assert.True(order.AscendingReads >= 2, "The evaluation and SRM compilation must both use the controlled procedure read order.");

    order.Descending = true;
    var descending = await AuditFieldworkService.EvaluateCompletionForAuthorizedScopeAsync(db, w.FirmId, w.ClientId, w.EngagementId);
    Assert.True(descending.Succeeded, descending.Message);
    Assert.Equal(ascending.Value.Blockers.ToArray(), descending.Value!.Blockers.ToArray());
    Assert.Equal(ascending.Value.Blockers.OrderBy(x => x, StringComparer.Ordinal).ToArray(), descending.Value.Blockers.ToArray());
    Assert.True(await AuditDeliverableService.IsCurrentAsync(db, manager, srm),
      $"Unchanged evidence must retain SRM currentness across opposite read orders; digest {srm.InputDigest}.");
    var clearance = await AuditDeliverableService.PartnerClearAsync(db, w.A("partner", "Partner"), srm.Id,
      "Risk areas reviewed.", "Notes reviewed.");
    Assert.True(clearance.ErrorCode == ErrorCodes.GateBlocked, $"{clearance.ErrorCode}: {clearance.Message}");
    Assert.True(order.DescendingReads >= 3, "Evaluation, currentness and clearance must use the opposite procedure read order.");
  }

  private static async Task AdvanceCompletionInputThroughContactAsync(AuditSphereDbContext db, World w)
  {
    var before = await db.ClientSafetyStates.AsNoTracking().Where(x => x.FirmId == w.FirmId && x.Id == w.ClientId)
      .Select(x => x.InputGeneration).SingleAsync();
    var contact = await PracticeCrmService.CreateClientContactAsync(db, w.A("partner", "Partner"),
      new(w.ClientId, "Synthetic completion contact", "completion-contact@example.test", "Finance contact",
        Primary: false, ExpectedSafetyGeneration: before));
    Assert.True(contact.Succeeded, $"{contact.ErrorCode}: {contact.Message}");
    var after = await db.ClientSafetyStates.AsNoTracking().Where(x => x.FirmId == w.FirmId && x.Id == w.ClientId)
      .Select(x => x.InputGeneration).SingleAsync();
    Assert.Equal(before + 1, after);
  }

  // Perturb only the unordered, full-scope procedure SELECT. No business rows or facts are changed.
  private sealed class CompletionProcedureReadOrder : DbCommandInterceptor
  {
    public bool Descending { get; set; }
    public int AscendingReads { get; private set; }
    public int DescendingReads { get; private set; }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
      CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
      if (command.CommandText.StartsWith("SELECT a.id,", StringComparison.Ordinal) &&
          command.CommandText.Contains("FROM audit_procedures AS a\nWHERE", StringComparison.Ordinal) &&
          command.CommandText.Contains("a.firm_id =", StringComparison.Ordinal) &&
          command.CommandText.Contains("a.client_id =", StringComparison.Ordinal) &&
          command.CommandText.Contains("a.engagement_id =", StringComparison.Ordinal) &&
          !command.CommandText.Contains("ORDER BY", StringComparison.Ordinal) &&
          !command.CommandText.Contains("LIMIT", StringComparison.Ordinal))
      {
        command.CommandText += "\nORDER BY a.source_procedure_id COLLATE \"C\" " + (Descending ? "DESC" : "ASC");
        if (Descending) DescendingReads++; else AscendingReads++;
      }
      return ValueTask.FromResult(result);
    }
  }

  [Fact]
  public async Task ReviewNoteParents_RejectCrossScopeLinksAndPreserveExactAnchors()
  {
    const string baseline = "20261029134026_CompletionDecisionParentScope";
    const string current = "20261030104042_ReviewNoteParentScope";
    await using var pg = await PgTestSchema.CreateAsync(baseline);
    var own = await SeedHistoricalScopeSpecimenAsync(pg);
    var foreign = await SeedHistoricalScopeSpecimenAsync(pg);
    Guid ownNote;
    Guid foreignNote;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      async Task<Guid> NativeThreadAsync(World world)
      {
        var added = await ReviewNotesService.AddNoteAsync(db, world.A("senior", "Senior"),
          new(world.ResultId, "WORK_PERFORMED", "25 invoices", "Explain the selected invoices."));
        Assert.True(added.Succeeded, added.Message);
        Assert.True((await ReviewNotesService.RespondAsync(db, world.A("associate", "Staff"), added.Value,
          "The selected source invoices are retained with this work.")).Succeeded);
        Assert.True((await ReviewNotesService.ResolveAsync(db, world.A("senior", "Senior"), added.Value,
          "The response addresses this exact excerpt.")).Succeeded);
        var view = Assert.Single(await ReviewNotesService.ListAsync(db, world.A("manager", "Manager"), world.ProcedureId));
        Assert.Equal((added.Value, 1L, "WORK_PERFORMED", "25 invoices", 9, false),
          (view.NoteId, view.ResultRevision, view.Field, view.Excerpt, view.StartOffset, view.Open));
        Assert.Equal(new[] { ReviewNoteEventKinds.Response, ReviewNoteEventKinds.Resolved }, view.Events.Select(x => x.Kind));
        var note = await db.ProcedureReviewNotes.AsNoTracking().SingleAsync(x => x.Id == added.Value);
        Assert.Equal((world.FirmId, world.ClientId, world.EngagementId, world.ProcedureId, world.ResultId),
          (note.FirmId, note.ClientId, note.EngagementId, note.ProcedureId, note.ResultId));
        var source = await db.AuditProcedureResults.AsNoTracking().SingleAsync(x => x.Id == world.ResultId);
        Assert.Equal("Selected 25 invoices around year end and agreed them to dispatch notes.", source.WorkPerformed);
        Assert.Equal(1L, source.Revision);
        var datasetIds = db.TrialBalanceDatasets.Where(x => x.FirmId == world.FirmId && x.EngagementId == world.EngagementId).Select(x => x.Id);
        Assert.Equal(new[] { -100m, 100m }, await db.TrialBalanceRows.Where(x => datasetIds.Contains(x.DatasetId)).OrderBy(x => x.Amount).Select(x => x.Amount).ToArrayAsync());
        return added.Value;
      }
      ownNote = await NativeThreadAsync(own);
      foreignNote = await NativeThreadAsync(foreign);
      Assert.Equal(ErrorCodes.ScopeDenied, (await ReviewNotesService.AddNoteAsync(db, own.A("senior", "Senior"),
        new(foreign.ResultId, "WORK_PERFORMED", "25 invoices", "Foreign attempt."))).ErrorCode);
      Assert.Equal(ErrorCodes.ScopeDenied, (await ReviewNotesService.RespondAsync(db, own.A("associate", "Staff"), foreignNote, "Foreign attempt.")).ErrorCode);
      Assert.Equal(ErrorCodes.ScopeDenied, (await ReviewNotesService.ResolveAsync(db, own.A("senior", "Senior"), foreignNote, "Foreign attempt.")).ErrorCode);
    }
    var otherClient = Guid.NewGuid();
    var siblingEngagement = Guid.NewGuid();
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.PracticeClients.Add(new PracticeClient { Id = otherClient, FirmId = own.FirmId, LegalName = "Other scope control", CreatedAt = DateTimeOffset.UtcNow });
      db.Engagements.Add(new Engagement { Id = siblingEngagement, FirmId = own.FirmId, PracticeClientId = own.ClientId, CreatedAt = DateTimeOffset.UtcNow });
      await db.SaveChangesAsync();
    }
    await using var connection = new NpgsqlConnection(pg.ConnectionString);
    await connection.OpenAsync();
    async Task<string[]> SnapshotAsync(NpgsqlTransaction? transaction = null, NpgsqlConnection? target = null)
    {
      var rows = new List<string>();
      foreach (var table in new[] { "trial_balance_datasets", "trial_balance_rows", "mapping_versions", "mapping_allocations",
        "audit_procedures", "audit_procedure_results", "audit_procedure_reviews", "procedure_review_notes",
        "procedure_review_note_events", "materiality_assessments", "practice_clients", "engagements" })
      {
        await using var command = new NpgsqlCommand($"SELECT COALESCE(jsonb_agg(to_jsonb(r) ORDER BY r.id), '[]'::jsonb)::text FROM {table} r", target ?? connection, transaction);
        rows.Add((string)(await command.ExecuteScalarAsync())!);
      }
      return rows.ToArray();
    }
    async Task<string[]> CatalogAsync(NpgsqlConnection? target = null)
    {
      await using var command = new NpgsqlCommand("""
        SELECT 'constraint:' || conname || ':' || pg_get_constraintdef(oid) || ':' || convalidated::text
        FROM pg_constraint WHERE connamespace=current_schema()::regnamespace
          AND conrelid IN ('procedure_review_notes'::regclass,'procedure_review_note_events'::regclass,'audit_procedure_results'::regclass)
        UNION ALL SELECT 'index:' || indexname || ':' || indexdef FROM pg_indexes WHERE schemaname=current_schema()
          AND tablename IN ('procedure_review_notes','procedure_review_note_events','audit_procedure_results') ORDER BY 1
        """, target ?? connection);
      var rows = new List<string>();
      await using var reader = await command.ExecuteReaderAsync();
      while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
      return rows.ToArray();
    }
    var before = await SnapshotAsync();
    var oldCatalog = await CatalogAsync(); // Actual legacy catalog captured BEFORE the first upgrade.
    Assert.Contains(oldCatalog, x => x.Contains("FOREIGN KEY (result_id)", StringComparison.Ordinal));
    Assert.Contains(oldCatalog, x => x.Contains("FOREIGN KEY (note_id)", StringComparison.Ordinal));
    await using (var migrationDb = new AuditSphereDbContext(pg.Options))
      await migrationDb.GetService<IMigrator>().MigrateAsync(current);
    Assert.Equal(before, await SnapshotAsync());
    var upgraded = await CatalogAsync();
    Assert.All(oldCatalog, row => Assert.Contains(row, upgraded));
    Guid templateEvent;
    await using (var db = new AuditSphereDbContext(pg.Options))
      templateEvent = await db.ProcedureReviewNoteEvents.Where(x => x.NoteId == ownNote && x.Kind == ReviewNoteEventKinds.Resolved).Select(x => x.Id).SingleAsync();
    var accepted = new List<string>();
    await using (var transaction = await connection.BeginTransactionAsync())
    {
      async Task<Guid> CloneAsync(string table, Guid source, Dictionary<string, object?> changes)
      {
        Assert.Contains(table, new[] { "procedure_review_notes", "procedure_review_note_events" });
        var id = Guid.CreateVersion7();
        var patch = new Dictionary<string, object?> { ["id"] = id, ["body"] = "Structural rollback scope control." };
        if (table == "procedure_review_note_events")
        {
          patch["kind"] = ReviewNoteEventKinds.Reopened;
          patch["created_at"] = DateTimeOffset.UtcNow.AddMinutes(1);
        }
        foreach (var item in changes) patch[item.Key] = item.Value;
        await using var command = new NpgsqlCommand($"""
          INSERT INTO {table} SELECT (jsonb_populate_record(NULL::{table}, to_jsonb(source) || CAST(@patch AS jsonb))).*
          FROM {table} source WHERE source.id=@source
          """, connection, transaction);
        command.Parameters.AddWithValue("patch", JsonSerializer.Serialize(patch));
        command.Parameters.AddWithValue("source", source);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        return id;
      }
      foreach (var (table, source) in new[] { ("procedure_review_notes", ownNote), ("procedure_review_note_events", templateEvent) })
      {
        await transaction.SaveAsync("valid_scope");
        var control = await CloneAsync(table, source, []);
        Assert.NotEqual(source, control);
        await transaction.RollbackAsync("valid_scope");
        Assert.Equal(before, await SnapshotAsync(transaction));
      }
      var probes = new (string Name, string Table, Guid Source, Dictionary<string, object?> Changes)[]
      {
        ("note foreign result parent only", "procedure_review_notes", ownNote, new() { ["result_id"] = foreign.ResultId }),
        ("note isolated child firm", "procedure_review_notes", ownNote, new() { ["firm_id"] = foreign.FirmId }),
        ("note isolated child client", "procedure_review_notes", ownNote, new() { ["client_id"] = otherClient }),
        ("note isolated child engagement", "procedure_review_notes", ownNote, new() { ["engagement_id"] = siblingEngagement }),
        ("event foreign note parent only", "procedure_review_note_events", templateEvent, new() { ["note_id"] = foreignNote }),
        ("event isolated child firm", "procedure_review_note_events", templateEvent, new() { ["firm_id"] = foreign.FirmId })
      };
      foreach (var probe in probes)
      {
        await transaction.SaveAsync("bad_scope");
        try
        {
          await CloneAsync(probe.Table, probe.Source, probe.Changes);
          var wrongThread = false;
          if (probe.Table == "procedure_review_note_events")
          {
            var world = probe.Name == "event foreign note parent only" ? foreign : own;
            await using var readDb = new AuditSphereDbContext(new DbContextOptionsBuilder<AuditSphereDbContext>().UseNpgsql(connection).Options);
            await readDb.Database.UseTransactionAsync(transaction);
            wrongThread = Assert.Single(await ReviewNotesService.ListAsync(readDb, world.A("manager", "Manager"), world.ProcedureId)).Open;
          }
          accepted.Add(probe.Name + (wrongThread ? " (wrong-scope event reopened the visible thread)" : ""));
        }
        catch (PostgresException ex) { Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState); }
        await transaction.RollbackAsync("bad_scope");
        Assert.Equal(before, await SnapshotAsync(transaction));
      }
      await transaction.RollbackAsync();
    }
    Assert.Equal(before, await SnapshotAsync());
    Assert.True(accepted.Count == 0, "Out-of-scope review-note links accepted: " + string.Join("; ", accepted));

    Assert.Contains(upgraded, x => x.StartsWith("constraint:fk_procedure_review_note_result_scope:", StringComparison.Ordinal) &&
      x.Contains("FOREIGN KEY (firm_id, client_id, engagement_id, result_id)", StringComparison.Ordinal) && x.Contains("ON DELETE RESTRICT:true", StringComparison.Ordinal));
    Assert.Contains(upgraded, x => x.StartsWith("constraint:fk_procedure_review_event_note_scope:", StringComparison.Ordinal) &&
      x.Contains("FOREIGN KEY (firm_id, note_id)", StringComparison.Ordinal) && x.Contains("ON DELETE RESTRICT:true", StringComparison.Ordinal));
    await using (var migrationDb = new AuditSphereDbContext(pg.Options))
    {
      var migrator = migrationDb.GetService<IMigrator>();
      var applied = (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray();
      Assert.Equal(current, applied[^1]);
      await migrator.MigrateAsync(baseline);
      var baselineIndex = Array.IndexOf(applied, baseline);
      Assert.True(baselineIndex >= 0);
      Assert.Equal(applied[..(baselineIndex + 1)], (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray());
      Assert.Equal(oldCatalog, await CatalogAsync());
      Assert.Equal(before, await SnapshotAsync());
      await migrator.MigrateAsync(current);
      Assert.Equal(applied, (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray());
      Assert.Equal(upgraded, await CatalogAsync());
      Assert.Equal(before, await SnapshotAsync());
    }

    // Isolate each retained invalid baseline: neither FK may hide the other's refusal.
    // Guarded notes/events are never deleted or rewritten to repair the test history.
    foreach (var eventProbe in new[] { false, true })
    {
      await using var invalidPg = await PgTestSchema.CreateAsync(baseline);
      var world = await SeedHistoricalScopeSpecimenAsync(invalidPg);
      var (foreignFirm, _, _) = await invalidPg.SeedScopeAsync();
      Guid source;
      await using (var db = new AuditSphereDbContext(invalidPg.Options))
      {
        var note = await ReviewNotesService.AddNoteAsync(db, world.A("senior", "Senior"),
          new(world.ResultId, "WORK_PERFORMED", "25 invoices", "Retained upgrade control."));
        Assert.True(note.Succeeded, note.Message);
        var response = await ReviewNotesService.RespondAsync(db, world.A("associate", "Staff"), note.Value,
          "Retained response to the exact excerpt.");
        Assert.True(response.Succeeded, response.Message);
        source = eventProbe
          ? await db.ProcedureReviewNoteEvents.Where(x => x.NoteId == note.Value).Select(x => x.Id).SingleAsync()
          : note.Value;
      }
      await using var invalidConnection = new NpgsqlConnection(invalidPg.ConnectionString);
      await invalidConnection.OpenAsync();
      var table = eventProbe ? "procedure_review_note_events" : "procedure_review_notes";
      await using (var insert = new NpgsqlCommand($"""
        INSERT INTO {table}
        SELECT (jsonb_populate_record(NULL::{table}, to_jsonb(r) || jsonb_build_object(
          'id', @id, 'firm_id', @firm))).* FROM {table} r WHERE r.id=@source
        """, invalidConnection))
      {
        insert.Parameters.AddWithValue("id", Guid.CreateVersion7());
        insert.Parameters.AddWithValue("firm", foreignFirm);
        insert.Parameters.AddWithValue("source", source);
        Assert.Equal(1, await insert.ExecuteNonQueryAsync());
      }
      var invalidRetained = await SnapshotAsync(target: invalidConnection);
      var invalidCatalog = await CatalogAsync(invalidConnection);
      await using var migrationDb = new AuditSphereDbContext(invalidPg.Options);
      var applied = (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray();
      Assert.Equal(baseline, applied[^1]);
      var refused = await Assert.ThrowsAsync<PostgresException>(() => migrationDb.GetService<IMigrator>().MigrateAsync(current));
      Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, refused.SqlState);
      Assert.Equal(eventProbe ? "fk_procedure_review_event_note_scope" : "fk_procedure_review_note_result_scope", refused.ConstraintName);
      Assert.Equal(invalidRetained, await SnapshotAsync(target: invalidConnection));
      Assert.Equal(invalidCatalog, await CatalogAsync(invalidConnection));
      Assert.Equal(applied, (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray());
    }
  }

  [Fact]
  public async Task InlineNotesBlockApproval_AndOnlySomeoneStaffedAboveThePreparerReviews()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var senior = w.A("senior", "Senior");
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.Equal(ErrorCodes.GateBlocked, (await ReviewNotesService.AddNoteAsync(db, senior, new(w.ResultId, "WORK_PERFORMED", "not in the text", "Why?"))).ErrorCode);
    Assert.Equal(ErrorCodes.ScopeDenied, (await ReviewNotesService.AddNoteAsync(db, w.A("associate", "Staff"), new(w.ResultId, "WORK_PERFORMED", "25 invoices", "Self review"))).ErrorCode);
    var note = await ReviewNotesService.AddNoteAsync(db, senior, new(w.ResultId, "WORK_PERFORMED", "25 invoices", "How was the sample size of 25 determined?"));
    Assert.True(note.Succeeded, note.Message);
    var view = (await ReviewNotesService.ListAsync(db, w.A("manager", "Manager"), w.ProcedureId)).Single();
    Assert.Equal((9, 1L, true), (view.StartOffset, view.ResultRevision, view.Open));

    // An open note blocks approval; a peer of the preparer cannot review at all.
    Assert.Equal(ErrorCodes.ScopeDenied, (await AuditProgramService.ReviewResultAsync(db, w.A("associate2", "Staff", "Reviewer"), new(w.ResultId, "REVIEWED", null))).ErrorCode);
    Assert.Equal(ErrorCodes.GateBlocked, (await AuditProgramService.ReviewResultAsync(db, senior, new(w.ResultId, "REVIEWED", null))).ErrorCode);
    Assert.Equal(ErrorCodes.ScopeDenied, (await ReviewNotesService.ResolveAsync(db, w.A("associate", "Staff"), note.Value, "Resolved by me")).ErrorCode);
    Assert.True((await ReviewNotesService.RespondAsync(db, w.A("associate", "Staff"), note.Value, "Per the firm sampling table for moderate risk.")).Succeeded);
    Assert.True((await ReviewNotesService.ResolveAsync(db, senior, note.Value, "Agreed.")).Succeeded);
    var reviewed = await AuditProgramService.ReviewResultAsync(db, senior, new(w.ResultId, "REVIEWED", null));
    Assert.True(reviewed.Succeeded, reviewed.Message);
    // Requirement STE 4.3.3 (STE-REM-05): the automatic SRM handoff fires only after current Manager
    // approval of all applicable workprogrammes; a Senior's Green review alone does not compile it.
    Assert.Empty(await db.AuditDeliverables.AsNoTracking()
      .Where(x => x.EngagementId == w.EngagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum).ToListAsync());
    Assert.Equal(ErrorCodes.ScopeDenied, (await AuditFieldworkService.ApproveWorkprogramsAsync(db, senior,
      new(w.EngagementId, "Senior review is not Manager approval."))).ErrorCode);
    var approved = await AuditFieldworkService.ApproveWorkprogramsAsync(db, w.A("manager", "Manager"),
      new(w.EngagementId, "All applicable workprogrammes reviewed; sampling rationale agreed."));
    Assert.True(approved.Succeeded, approved.Message);
    Assert.True((await AuditFieldworkService.ApproveWorkprogramsAsync(db, w.A("manager", "Manager"),
      new(w.EngagementId, "Duplicate intent"))).Succeeded);
    Assert.Equal(1, await db.AuditWorkprogramManagerApprovals.CountAsync(x => x.EngagementId == w.EngagementId));
    var automatic = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum);
    Assert.Contains("Automatically compiled", DocumentText(automatic.Content));
    Assert.Empty(await db.PartnerCompletionClearances.Where(x => x.EngagementId == w.EngagementId).ToListAsync());
    var history = (await ReviewNotesService.ListAsync(db, senior, w.ProcedureId)).Single();
    Assert.False(history.Open);
    Assert.Equal(2, history.Events.Count);
    await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM procedure_review_notes WHERE id = {note.Value}"));
  }
  [Fact]
  public async Task LateAndReopenedNotesBlockClearanceUntilRespondedResolvedAndReviewed()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var senior = w.A("senior", "Senior");
    var manager = w.A("manager", "Manager");
    var partner = w.A("partner", "Partner");
    var associate = w.A("associate", "Staff");
    await using var db = new AuditSphereDbContext(pg.Options);

    // Reviewed work, plus the required current Manager approval of all applicable workprogrammes,
    // compiles the Summary Review Memorandum automatically (STE-REM-05).
    Assert.True((await AuditProgramService.ReviewResultAsync(db, senior, new(w.ResultId, "REVIEWED", null))).Succeeded);
    Assert.True((await AuditFieldworkService.ApproveWorkprogramsAsync(db, manager,
      new(w.EngagementId, "Current Manager approval of every applicable workprogramme."))).Succeeded);
    var firstSrm = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum);

    // A late note after review returns the exact work to rework and retains the earlier review decision.
    var late = await ReviewNotesService.AddNoteAsync(db, senior, new(w.ResultId, "WORK_PERFORMED", "25 invoices", "Show how the sample size of 25 was derived."));
    Assert.True(late.Succeeded, late.Message);
    Assert.Equal(AuditProcedureStatuses.ChangesRequired, (await db.AuditProcedures.AsNoTracking().SingleAsync(x => x.Id == w.ProcedureId)).Status);
    Assert.Equal(AuditProcedureResultStatuses.ChangesRequired, (await db.AuditProcedureResults.AsNoTracking().SingleAsync(x => x.Id == w.ResultId)).Status);
    Assert.Equal(1, await db.AuditProcedureReviews.CountAsync(x => x.AuditProcedureId == w.ProcedureId));

    // A refreshed memorandum records the late thread as a canonical blocker; clearance is denied and
    // regenerating the memorandum never resolves the thread.
    var refreshed = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Late note under rework.")).Value;
    Assert.NotEqual(firstSrm.Id, refreshed);
    var denied = await AuditDeliverableService.PartnerClearAsync(db, partner, refreshed, "Risk areas reviewed.", "Notes reviewed.");
    Assert.Equal(ErrorCodes.GateBlocked, denied.ErrorCode);
    Assert.Contains("review-note:", denied.Message);
    Assert.True((await ReviewNotesService.ListAsync(db, senior, w.ProcedureId)).Single().Open);

    // Response and reviewer resolution alone do not restore eligibility: the renewed review is missing.
    Assert.True((await ReviewNotesService.RespondAsync(db, associate, late.Value, "Per the firm sampling table for moderate risk.")).Succeeded);
    Assert.True((await ReviewNotesService.ResolveAsync(db, senior, late.Value, "Agreed.")).Succeeded);
    Assert.False((await ReviewNotesService.ListAsync(db, senior, w.ProcedureId)).Single().Open);
    var afterResolve = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Resolved; renewed review outstanding.")).Value;
    Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.PartnerClearAsync(db, partner, afterResolve, "Risk areas reviewed.", "Notes reviewed.")).ErrorCode);

    // The preparer resubmits the reworked result and the reviewer issues the renewed review.
    var resubmit = await AuditProgramService.SubmitResultAsync(db, associate, new SubmitProcedureResultRequest(w.ProcedureId, w.InputGeneration,
      "Selected 25 invoices around year end and agreed them to dispatch notes.", "{\"result\":\"PASS\"}", ["source:invoice-25"],
      "Revenue is recorded in the correct period; the sample size follows the firm table for moderate risk."));
    Assert.True(resubmit.Succeeded, resubmit.Message);
    Assert.True((await AuditProgramService.ReviewResultAsync(db, senior, new(resubmit.Value!.AuditProcedureResultId, "REVIEWED", null))).Succeeded);
    Assert.Equal(2, await db.AuditProcedureReviews.CountAsync(x => x.AuditProcedureId == w.ProcedureId));
    // The renewed review postdates the earlier Manager approval, so a fresh current approval is
    // required before the refreshed memorandum can be cleared (STE-REM-05).
    Assert.True((await AuditFieldworkService.ApproveWorkprogramsAsync(db, manager,
      new(w.EngagementId, "Renewed Manager approval after the late-note rework cycle."))).Succeeded);
    var currentSrm = await db.AuditDeliverables.AsNoTracking()
      .Where(x => x.EngagementId == w.EngagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum && x.SignedFromDeliverableId == null)
      .OrderByDescending(x => x.Version).FirstAsync();
    var cleared = await AuditDeliverableService.PartnerClearAsync(db, partner, currentSrm.Id, "Risk areas reviewed.", "Notes reviewed.");
    Assert.True(cleared.Succeeded, cleared.Message);

    // Reopening the resolved thread repeats the cycle: the work returns to rework and clearance is
    // denied again on a refreshed memorandum until response, resolution and renewed review occur again.
    Assert.True((await ReviewNotesService.ReopenAsync(db, senior, late.Value, "Partner briefing reopened the sample-size question.")).Succeeded);
    Assert.Equal(AuditProcedureStatuses.ChangesRequired, (await db.AuditProcedures.AsNoTracking().SingleAsync(x => x.Id == w.ProcedureId)).Status);
    var reopenedSrm = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Reopened thread under rework.")).Value;
    var reopenedDenied = await AuditDeliverableService.PartnerClearAsync(db, partner, reopenedSrm, "Risk areas reviewed.", "Notes reviewed.");
    Assert.Equal(ErrorCodes.GateBlocked, reopenedDenied.ErrorCode);
    Assert.Contains("review-note:", reopenedDenied.Message);
  }

  [Fact]
  public async Task FrozenFileRefusesReviewNoteAttemptsAndRecordsTheRefusedWrite()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var senior = w.A("senior", "Senior");
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.True((await AuditProgramService.ReviewResultAsync(db, senior, new(w.ResultId, "REVIEWED", null))).Succeeded);
    Assert.True((await AuditFieldworkService.ApproveWorkprogramsAsync(db, w.A("manager", "Manager"),
      new(w.EngagementId, "Current Manager approval of every applicable workprogramme."))).Succeeded);
    var srm = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum);
    var signedAt = DateTimeOffset.UtcNow.AddDays(-61);
    db.EngagementFileFreezes.Add(new EngagementFileFreeze
    {
      Id = Guid.CreateVersion7(), FirmId = w.FirmId, ClientId = w.ClientId, EngagementId = w.EngagementId,
      ReportDeliverableId = srm.Id, ReportSignedAt = signedAt, DueAt = signedAt.AddDays(60),
      State = FileFreezeStates.Frozen, FrozenAt = signedAt.AddDays(60), UpdatedAt = signedAt.AddDays(60)
    });
    await db.SaveChangesAsync();

    var refused = await ReviewNotesService.AddNoteAsync(db, senior, new(w.ResultId, "WORK_PERFORMED", "25 invoices", "Late question after freeze."));
    Assert.Equal(ErrorCodes.ProtectedState, refused.ErrorCode);
    Assert.Empty(await db.ProcedureReviewNotes.Where(x => x.EngagementId == w.EngagementId).ToListAsync());
    Assert.Single(await db.FrozenAccessAttempts.Where(x => x.EngagementId == w.EngagementId && x.Action == "add review note").ToListAsync());
  }

  [Fact]
  public async Task ConcurrentFreezeSerializesWithWrites_AndFrozenFileRefusesProfessionalMutations()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var signedId = await SignedReportAsync(pg, w);
    var senior = w.A("senior", "Senior");
    var manager = w.A("manager", "Manager");
    var partner = w.A("partner", "Partner");
    var associate = w.A("associate", "Staff");
    Guid srm, noteId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      srm = (await db.PartnerCompletionClearances.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId)).SummaryReviewMemorandumId;
      // An open note and an unreviewed submitted revision stay available for the frozen attempts below.
      var note = await ReviewNotesService.AddNoteAsync(db, senior, new(w.ResultId, "WORK_PERFORMED", "25 invoices", "Show the sample derivation."));
      Assert.True(note.Succeeded, note.Message);
      noteId = note.Value;
      Assert.True((await AuditProgramService.SubmitResultAsync(db, associate, new SubmitProcedureResultRequest(w.ProcedureId, w.InputGeneration,
        "Reworked evidence review.", "{\"result\":\"PASS\"}", ["source:invoice-25"], "No exception noted."))).Succeeded);
    }
    Guid freezeId;
    DateTimeOffset dueAt;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var freeze = await db.EngagementFileFreezes.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId);
      Assert.Equal((FileFreezeStates.Scheduled, signedId), (freeze.State, freeze.ReportDeliverableId));
      freezeId = freeze.Id;
      dueAt = freeze.DueAt;
    }

    // The frozen-state check takes a shared lock on the engagement row inside the caller's transaction:
    // a concurrent engagement write (including the worker freeze's exclusive update) is serialized with
    // it, so a freeze can never be overtaken by a write that checked earlier (STE-REM-09).
    await using (var checkDb = new AuditSphereDbContext(pg.Options))
    await using (var checkTx = await checkDb.Database.BeginTransactionAsync())
    {
      Assert.True((await AuditSphereOps.Application.Records.FileFreezeService.RequireWritableAsync(checkDb, senior, w.EngagementId, "lock probe", default)).Succeeded);
      await using (var probeDb = new AuditSphereDbContext(pg.Options))
      {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
          await probeDb.Database.ExecuteSqlInterpolatedAsync($"UPDATE engagements SET generation = generation WHERE id = {w.EngagementId}", timeout.Token));
      }
      await checkTx.RollbackAsync();
    }

    // The worker freezes the due file through its public discovery/handler path.
    var factory = new OperationContextFactory(new PbcSeed.OptionsDbContextFactory(pg.Options));
    var store = new PostgresOperationStore(factory);
    var clock = new FixedClock(dueAt);
    var handler = new FileFreezeHandler(clock);
    var options = new WorkerOptions(w.FirmId, "Test");
    var worker = new AuditSphereOps.Worker.Worker(new OperationDispatcher(store, new DurableOperationRegistry([handler], options), options),
      [new FileFreezeDiscovery(factory, store, handler, options, clock)], NullLogger<AuditSphereOps.Worker.Worker>.Instance);
    Assert.True(await worker.ProcessNextAsync());
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.Equal(FileFreezeStates.Frozen, (await db.EngagementFileFreezes.AsNoTracking().SingleAsync(x => x.Id == freezeId)).State);
      Assert.True((await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == w.EngagementId)).ProfessionalWorkBlocked);
    }

    // Once frozen, every professional mutation boundary refuses under its own transaction boundary,
    // records the refused attempt, and leaves the business rows unchanged (STE-REM-09).
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var srmBefore = await db.AuditDeliverables.CountAsync(x => x.EngagementId == w.EngagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum);
      var srmRefused = await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Frozen attempt.");
      Assert.Equal(ErrorCodes.ProtectedState, srmRefused.ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await AuditDeliverableService.PartnerClearAsync(db, partner, srm, "Frozen.", "Frozen.")).ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "UNMODIFIED", null, null)).ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await ReviewNotesService.AddNoteAsync(db, senior, new(w.ResultId, "WORK_PERFORMED", "25 invoices", "Frozen attempt."))).ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await ReviewNotesService.RespondAsync(db, associate, noteId, "Frozen attempt.")).ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await AuditProgramService.SubmitResultAsync(db, associate, new SubmitProcedureResultRequest(w.ProcedureId, w.InputGeneration,
        "Frozen attempt.", "{\"result\":\"PASS\"}", ["source:frozen"], "Frozen attempt."))).ErrorCode);
      var currentResult = await db.AuditProcedureResults.AsNoTracking().Where(x => x.AuditProcedureId == w.ProcedureId).OrderByDescending(x => x.Revision).FirstAsync();
      Assert.Equal(ErrorCodes.ProtectedState, (await AuditProgramService.ReviewResultAsync(db, senior, new(currentResult.Id, "REVIEWED", null))).ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await AuditFieldworkService.RecordDifferenceAsync(db, manager,
        new(w.EngagementId, null, "Revenue", "CUTOFF", "Frozen attempt", 100m, "QAR"))).ErrorCode);

      Assert.Equal(srmBefore, await db.AuditDeliverables.CountAsync(x => x.EngagementId == w.EngagementId && x.Kind == DeliverableKinds.SummaryReviewMemorandum));
      Assert.Empty(await db.ProcedureReviewNoteEvents.ToListAsync()); // no thread events were recorded on the frozen file
      Assert.Empty(await db.AuditDifferences.Where(x => x.EngagementId == w.EngagementId).ToListAsync());
      Assert.Equal(2, await db.AuditProcedureResults.CountAsync(x => x.AuditProcedureId == w.ProcedureId));
      Assert.Equal(1, await db.PartnerCompletionClearances.CountAsync(x => x.EngagementId == w.EngagementId)); // only the pre-freeze clearance
      var attempts = await db.FrozenAccessAttempts.AsNoTracking().Where(x => x.EngagementId == w.EngagementId).Select(x => x.Action).ToListAsync();
      Assert.Contains("generate Summary Review Memorandum", attempts);
      Assert.Contains("record Partner completion clearance", attempts);
      Assert.Contains("record audit opinion", attempts);
      Assert.Contains("add review note", attempts);
      Assert.Contains("record review note response", attempts);
      // The professional-work boundaries (result submit/review, differences) report the frozen state
      // through the central professional-work check with its neutral access label.
      Assert.Contains("professional work on a frozen engagement file", attempts);
    }
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task CriticalUnreturnedConfirmationKeepsBlockingAfterAlternativeClosureAndCriticalityReassessment(bool legacySnapshot)
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg, prepareHoldingRecipient: true);
    var senior = w.A("senior", "Senior");
    var manager = w.A("manager", "Manager");
    var partner = w.A("partner", "Partner");
    Guid bankId;
    Guid debtorId;
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.True((await AuditProgramService.ReviewResultAsync(db, senior, new(w.ResultId, "REVIEWED", null))).Succeeded);
    bankId = await CreateSupportedDispatchedConfirmationAsync(db, w, AuditAreaCodes.CashBank, "ACC-BANK", 500_000m,
      "Qatar National Bank", "Verified channel", "DISP-BANK");
    debtorId = await CreateSupportedDispatchedConfirmationAsync(db, w, "RECEIVABLES", "ACC-RECEIVABLES", 500_000m,
      "Gulf Trading Customer", "Verified channel", "DISP-RECEIVABLES");
    var observation = (await db.AuditConfirmationCases.AsNoTracking().Where(x => x.EngagementId == w.EngagementId)
      .MaxAsync(x => x.DispatchedAt))!.Value.AddDays(25);
    var aged = await AuditDeliverableService.ConfirmationDashboardAtAsync(db, senior, w.EngagementId, observation);
    Assert.True(aged.Succeeded, aged.Message);
    Assert.All(aged.Value!, row => Assert.Equal(25, row.DaysSinceDispatch));
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, bankId, true, "Bank is material to cash and the opinion")).Succeeded);
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, debtorId, true, "Receivables are material")).Succeeded);

    // The bank case receives no response; reviewed alternative work cannot close a critical case.
    Assert.True((await AuditFieldworkService.RecordConfirmationResponseAsync(db, senior, new RecordConfirmationResponseRequest(bankId,
      "No response after two follow-ups", "Verified bank email channel", "FOLLOW-UP-2", null, "Follow-up sent to the authenticated domain", AuditConfirmationDecisions.NoResponse))).Succeeded);
    var bankResponseId = await db.AuditConfirmationResponses.AsNoTracking().Where(x => x.ConfirmationCaseId == bankId).Select(x => x.Id).SingleAsync();
    Assert.True((await AuditFieldworkService.ReviewConfirmationResponseAsync(db, manager, new ReviewConfirmationResponseRequest(bankResponseId))).Succeeded);
    var alt = await AuditFieldworkService.RecordAlternativeProcedureAsync(db, senior, new RecordAlternativeProcedureRequest(bankId,
      "Agree the bank balance to the reconciliation and the independently obtained bank statement", ["source:bank-statement"], "Balance agrees; no difference."));
    Assert.True(alt.Succeeded, alt.Message);
    var altId = await db.AuditAlternativeProcedures.AsNoTracking().Where(x => x.ConfirmationCaseId == bankId).Select(x => x.Id).SingleAsync();
    Assert.True((await AuditFieldworkService.ReviewAlternativeProcedureAsync(db, manager, new ReviewAlternativeProcedureRequest(altId, "Reviewed."))).Succeeded);
    var criticalClose = await AuditFieldworkService.CloseConfirmationAsync(db, manager, new CloseConfirmationRequest(bankId, "Alternative work performed."));
    Assert.Equal(ErrorCodes.GateBlocked, criticalClose.ErrorCode);
    Assert.Contains("critical confirmation closes only on its returned and independently evaluated response", criticalClose.Message);

    // A noncritical case may close on reviewed alternative work; the criticality history is retained.
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, bankId, false, "Reduced to noncritical after the cash review")).Succeeded);
    Assert.True((await AuditFieldworkService.CloseConfirmationAsync(db, manager, new CloseConfirmationRequest(bankId, "Alternative work performed and reviewed."))).Succeeded);
    var history = await db.ConfirmationCriticalities.AsNoTracking().Where(x => x.ConfirmationCaseId == bankId).OrderBy(x => x.SetAt).ToListAsync();
    Assert.Equal(2, history.Count);
    Assert.Equal((true, false), (history[0].Critical, history[1].Critical));
    Assert.All(history, x => Assert.Equal(w.U["manager"].Id, x.SetByUserId));

    // The debtor case closes on its returned and independently evaluated response.
    Assert.True((await AuditFieldworkService.RecordConfirmationResponseAsync(db, senior, new RecordConfirmationResponseRequest(debtorId,
      "Signed balance confirmation", "Verified customer email channel", "CONF-AR-1", 500_000m, "Authenticated customer signatory", AuditConfirmationDecisions.Agreed))).Succeeded);
    var debtorResponseId = await db.AuditConfirmationResponses.AsNoTracking().Where(x => x.ConfirmationCaseId == debtorId).Select(x => x.Id).SingleAsync();
    Assert.True((await AuditFieldworkService.ReviewConfirmationResponseAsync(db, manager, new ReviewConfirmationResponseRequest(debtorResponseId))).Succeeded);
    Assert.True((await AuditFieldworkService.CloseConfirmationAsync(db, manager, new CloseConfirmationRequest(debtorId, "Response received, evaluated and agreed."))).Succeeded);

    // A post-closure criticality reassessment on the closed bank case keeps blocking the report: the
    // exact outstanding critical set produces the holding letter instead of the report (STE-REM-08).
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, bankId, true, "Reassessed critical after the Partner briefing")).Succeeded);
    var dashboard = await AuditDeliverableService.ConfirmationDashboardAsync(db, manager, w.EngagementId);
    var bankRow = dashboard.Value!.Single(x => x.CaseId == bankId);
    var debtorRow = dashboard.Value!.Single(x => x.CaseId == debtorId);
    Assert.True(bankRow.Critical);
    Assert.False(bankRow.ReturnedEvaluatedResponse);
    Assert.True(debtorRow.ReturnedEvaluatedResponse);

    var srm = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Confirmations reviewed.")).Value;
    Assert.True((await AuditDeliverableService.PartnerClearAsync(db, partner, srm, "Risk areas reviewed.", "Notes reviewed.")).Succeeded);
    Assert.True((await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "UNMODIFIED", null, null)).Succeeded);
    var held = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!;
    Assert.Null(held.DeliverableId);
    Assert.NotNull(held.HoldingLetterId);
    Assert.Contains("remain without a returned and independently evaluated response", held.Message);
    Assert.Contains("Qatar National Bank", DocumentText((await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == held.HoldingLetterId)).Content));

    // STE 3.3: without a Completion routing the letter is generated, but dispatch is refused with an actionable message.
    Assert.Contains("no active Completion contact routing", held.Message);
    Assert.Empty(await db.CommercialNotifications.AsNoTracking().Where(x => x.DeliverableId == held.HoldingLetterId).ToListAsync());

    // Configuring the client-management recipient dispatches the exact letter once, to that recipient only.
    var recipient = await db.ClientContacts.AsNoTracking().SingleAsync(x => x.FirmId == w.FirmId &&
      x.PracticeClientId == w.ClientId && x.Email == "md@client.example.test");
    var routing = await PracticeCrmService.AssignContactRoutingAsync(db, partner,
      new(w.ClientId, recipient.Id, CorrespondencePurposes.Completion));
    Assert.True(routing.Succeeded, routing.Message);
    var routingId = routing.Value;

    var currentLetter = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == held.HoldingLetterId);
    if (legacySnapshot)
    {
      db.CommercialNotifications.Add(new CommercialNotification
      {
        Id = Guid.CreateVersion7(), FirmId = w.FirmId, Kind = CommercialNotificationKinds.HoldingLetter,
        DeliverableId = currentLetter.Id, DispatchKey = currentLetter.InputDigest, PracticeClientId = w.ClientId,
        Recipient = recipient.Email, Subject = "Holding letter: critical confirmations outstanding (1)",
        Body = $"The Independent Auditor's Report cannot be issued until 1 critical third-party confirmation(s) are received and evaluated.\n\n" +
          $"Holding letter identity: {currentLetter.ContentSha256}",
        DeliveryState = CommercialDeliveryStates.Queued, CreatedAt = DateTimeOffset.UtcNow
      });
      await db.SaveChangesAsync();
    }

    var dispatched = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!;
    var queued = await db.CommercialNotifications.AsNoTracking().SingleAsync(x => x.DispatchKey == currentLetter.InputDigest);
    Assert.Equal((CommercialNotificationKinds.HoldingLetter, "QUEUED", "md@client.example.test"), (queued.Kind, queued.DeliveryState, queued.Recipient));
    var heldLetter = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == queued.DeliverableId);
    Assert.Equal(heldLetter.InputDigest, queued.DispatchKey);
    if (legacySnapshot)
    {
      Assert.Equal<Guid?>(currentLetter.Id, queued.DeliverableId);
      Assert.Null(queued.RecipientContactId);
      Assert.Null(queued.RecipientRoutingId);
      Assert.Null(queued.OfferSha256);
      Assert.EndsWith($"Holding letter identity: {heldLetter.ContentSha256}", queued.Body, StringComparison.Ordinal);
      Assert.Contains("already dispatched", dispatched.Message);
    }
    else
    {
      Assert.Equal<Guid?>(dispatched.HoldingLetterId, queued.DeliverableId);
      Assert.Equal<Guid?>(recipient.Id, queued.RecipientContactId);
      Assert.Equal<Guid?>(routingId, queued.RecipientRoutingId);
      Assert.Equal(heldLetter.ContentSha256, queued.OfferSha256);
      Assert.Contains("queued for the client-management recipient", dispatched.Message);
    }
    // Regenerating the unchanged blocker set creates a new letter record but never a second dispatch.
    var regenerated = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!;
    Assert.Contains("already dispatched", regenerated.Message);
    Assert.Equal(1, await db.CommercialNotifications.CountAsync(x => x.DispatchKey == currentLetter.InputDigest));

    // The mail effect rechecks the retained client, Completion route and exact letter immediately before sending.
    var mailSender = new HoldingLetterProbeMailSender();
    var mailFactory = new OperationContextFactory(new PbcSeed.OptionsDbContextFactory(pg.Options));
    var mailHandler = new CommercialMailDeliveryHandler(mailFactory, mailSender);
    DurableOperation MailProbe(Guid? clientId, Guid? engagementId) => new()
    {
      Id = Guid.CreateVersion7(), OperationKind = CommercialMailDeliveryHandler.Kind, FirmId = w.FirmId,
      ClientId = clientId, EngagementId = engagementId, PayloadJson = "{}", TargetId = queued.Id,
      CorrelationId = Guid.NewGuid(), ClaimedEpoch = 1
    };

    var wrongClient = await Assert.ThrowsAsync<OperationBlockedException>(() =>
      mailHandler.ExecuteEffectAsync(MailProbe(Guid.NewGuid(), w.EngagementId), CancellationToken.None));
    Assert.Equal("holding-letter-scope-or-recipient-evidence-missing", wrongClient.Message);
    Assert.Empty(mailSender.Plans);
    var wrongEngagement = await Assert.ThrowsAsync<OperationBlockedException>(() =>
      mailHandler.ExecuteEffectAsync(MailProbe(w.ClientId, Guid.NewGuid()), CancellationToken.None));
    Assert.Equal("holding-letter-artifact-scope-mismatch", wrongEngagement.Message);
    Assert.Empty(mailSender.Plans);

    var changedRecipient = await PracticeCrmService.UpdateClientContactAsync(db, partner,
      new UpdateClientContactRequest(recipient.Id, recipient.FullName, "changed-md@client.example.test", recipient.Role,
        Primary: true, IsActive: true));
    Assert.True(changedRecipient.Succeeded, changedRecipient.Message);
    var changedRoute = await Assert.ThrowsAsync<OperationBlockedException>(() =>
      mailHandler.ExecuteEffectAsync(MailProbe(w.ClientId, w.EngagementId), CancellationToken.None));
    Assert.Equal("mail-recipient-authority-changed", changedRoute.Message);
    Assert.Empty(mailSender.Plans);
    await using (var intentDb = new AuditSphereDbContext(pg.Options))
    {
      var unchanged = await intentDb.CommercialNotifications.AsNoTracking().SingleAsync(x => x.Id == queued.Id);
      Assert.Equal((queued.Kind, queued.PracticeClientId, queued.Recipient, queued.RecipientContactId, queued.RecipientRoutingId,
        queued.DispatchKey, queued.DeliverableId, queued.OfferSha256, queued.Subject, queued.Body, CommercialDeliveryStates.Queued),
        (unchanged.Kind, unchanged.PracticeClientId, unchanged.Recipient, unchanged.RecipientContactId, unchanged.RecipientRoutingId,
          unchanged.DispatchKey, unchanged.DeliverableId, unchanged.OfferSha256, unchanged.Subject, unchanged.Body, unchanged.DeliveryState));
    }

    var restoredRecipient = await PracticeCrmService.UpdateClientContactAsync(db, partner,
      new UpdateClientContactRequest(recipient.Id, recipient.FullName, queued.Recipient, recipient.Role,
        Primary: true, IsActive: true));
    Assert.True(restoredRecipient.Succeeded, restoredRecipient.Message);
    await mailHandler.ExecuteEffectAsync(MailProbe(w.ClientId, w.EngagementId), CancellationToken.None);
    var sentPlan = Assert.Single(mailSender.Plans);
    Assert.Equal(queued.Recipient, sentPlan.Recipient);
    var attachment = Assert.IsType<AuditSphereOps.Application.Documents.PbcMailAttachment>(sentPlan.Attachment);
    Assert.Equal(heldLetter.FileName, attachment.FileName);
    Assert.Equal(heldLetter.ContentType, attachment.ContentType);
    Assert.Equal(heldLetter.Content, attachment.Bytes);
    Assert.Equal(heldLetter.ContentSha256, Hashing.Sha256Hex(attachment.Bytes));
    var sentIntent = await db.CommercialNotifications.AsNoTracking().SingleAsync(x => x.Id == queued.Id);
    Assert.Equal((queued.Recipient, queued.RecipientContactId, queued.RecipientRoutingId, queued.OfferSha256,
      queued.DeliverableId, queued.Body, CommercialDeliveryStates.Dispatched),
      (sentIntent.Recipient, sentIntent.RecipientContactId, sentIntent.RecipientRoutingId, sentIntent.OfferSha256,
        sentIntent.DeliverableId, sentIntent.Body, sentIntent.DeliveryState));

    // Revoking the selected route after queueing blocks any later attempt and never selects a replacement.
    var revokedRoute = await PracticeCrmService.RevokeContactRoutingAsync(db, partner,
      new RevokeContactRoutingRequest(w.ClientId, routingId, "Completion recipient designation changed."));
    Assert.True(revokedRoute.Succeeded, revokedRoute.Message);
    var routeRevoked = await Assert.ThrowsAsync<OperationBlockedException>(() =>
      mailHandler.ExecuteEffectAsync(MailProbe(w.ClientId, w.EngagementId), CancellationToken.None));
    Assert.Equal("mail-recipient-authority-changed", routeRevoked.Message);
    Assert.Single(mailSender.Plans);

    // STE-GAP-005: the notification only records QUEUED or SENT, so a blocked or dead-lettered mail operation must be
    // reported as FAILED with the real recovery route instead of an indefinite "queued" that can never arrive.
    db.DurableOperations.Add(new DurableOperation
    {
      Id = Guid.CreateVersion7(), OperationKind = CommercialMailDeliveryHandler.Kind, FirmId = w.FirmId,
      ClientId = w.ClientId, EngagementId = w.EngagementId, PayloadJson = "{}",
      IdempotencyKey = "commercial-mail:" + queued.Id.ToString("D"), RequestDigest = new string('a', 64), RequestBytes = [1],
      Status = OperationState.PROVIDER_BLOCKED, TargetId = queued.Id, ExpectedRevision = 1, CorrelationId = Guid.NewGuid(),
      ErrorCode = "mail-provider-unavailable", NextAttemptAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow
    });
    await db.SaveChangesAsync();
    var blocked = await HoldingLetterDispatch.StatusAsync(db, w.FirmId, w.EngagementId);
    Assert.Equal("FAILED", blocked.State);
    Assert.Contains("PROVIDER_BLOCKED", blocked.Message);
    Assert.Contains("Operations screen", blocked.Message);
    // Dispatching again is honest about the no-op and still never creates a second notification.
    var reDispatch = await HoldingLetterDispatch.DispatchCurrentAsync(db, manager, w.EngagementId);
    Assert.Equal("FAILED", reDispatch.Value!.State);
    Assert.Equal(1, await db.CommercialNotifications.CountAsync(x => x.DispatchKey == queued.DispatchKey));

    // With the reassessment lifted the report generates (the clearance chain is redone because the
    // changed facts stale the earlier SRM, clearance and opinion), and a further reassessment blocks
    // the signature.
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, bankId, false, "Noncritical again after further procedures")).Succeeded);
    var resolvedBlockers = await Assert.ThrowsAsync<OperationBlockedException>(() =>
      mailHandler.ExecuteEffectAsync(MailProbe(w.ClientId, w.EngagementId), CancellationToken.None));
    Assert.Equal("holding-letter-outstanding-set-changed", resolvedBlockers.Message);
    Assert.Single(mailSender.Plans);
    var srm2 = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Confirmations cleared for signature.")).Value;
    Assert.True((await AuditDeliverableService.PartnerClearAsync(db, partner, srm2, "Risk areas reviewed.", "Notes reviewed.")).Succeeded);
    Assert.True((await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "UNMODIFIED", null, null)).Succeeded);
    var iar = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!.DeliverableId!.Value;
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, bankId, true, "Critical again: the bank reply is still missing")).Succeeded);
    var signAttempt = await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar);
    Assert.Equal(ErrorCodes.GateBlocked, signAttempt.ErrorCode);
    Assert.Contains("critical confirmation", signAttempt.Message);
  }



  /// <summary>
  /// STE v2.2 section 4.4.1 (ADR-0017): Partner-only completion actions need the staffed Engagement Partner. With none staffed
  /// they fail closed for every Partner, including the one who used to hold the assignment.
  /// </summary>
  [Fact]
  public async Task PartnerOnlyActionsFailClosedWithoutAStaffedEngagementPartner()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    var assignment = await db.EngagementStaffAssignments.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId &&
      x.StaffingLevel == StaffingLevels.EngagementPartner && x.RevokedAt == null);
    var revoked = await StaffingService.RevokeAsync(db, w.A("partner2", "Partner"), assignment.Id);
    Assert.True(revoked.Succeeded, revoked.Message);

    // A staffing change moves session epochs on, so each actor is rebuilt from its current epoch before acting.
    async Task<ActorContext> CurrentPartnerAsync(string name)
    {
      var user = await db.Users.AsNoTracking().SingleAsync(x => x.Id == w.U[name].Id);
      return new(user.Id, w.FirmId, user.SessionEpoch, ["Partner"]);
    }

    var otherPartner = await AuditDeliverableService.DecideOpinionAsync(db, await CurrentPartnerAsync("partner2"), w.EngagementId, AuditOpinionTypes.Unmodified, null, null);
    Assert.Equal(ErrorCodes.GateBlocked, otherPartner.ErrorCode);
    Assert.Contains("Staff an Engagement Partner", otherPartner.Message);
    var formerPartner = await AuditDeliverableService.DecideOpinionAsync(db, await CurrentPartnerAsync("partner"), w.EngagementId, AuditOpinionTypes.Unmodified, null, null);
    Assert.Equal(ErrorCodes.GateBlocked, formerPartner.ErrorCode);
    Assert.Empty(await db.AuditOpinionDecisions.Where(x => x.EngagementId == w.EngagementId).ToListAsync());
  }

  [Fact]
  public async Task SrmPresentsCurrencyAwareDifferences_AndDocumentsDoNotAssertAutomaticImmateriality()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var manager = w.A("manager", "Manager");
    var partner = w.A("partner", "Partner");
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.True((await AuditProgramService.ReviewResultAsync(db, w.A("senior", "Senior"), new(w.ResultId, "REVIEWED", null))).Succeeded);

    // Fixture F08: equal-and-opposite QAR differences must not be hidden by a zero net sum; USD stays separately identified.
    var qarPositive = await AuditFieldworkService.RecordDifferenceAsync(db, manager, new(w.EngagementId, null, "Revenue", "CLASSIFICATION", "Sales recorded net of VAT", 10_000m, "QAR"));
    Assert.True(qarPositive.Succeeded, qarPositive.Message);
    var qarNegative = await AuditFieldworkService.RecordDifferenceAsync(db, manager, new(w.EngagementId, null, "Expenses", "CUTOFF", "Freight expensed in the wrong period", -10_000m, "QAR"));
    Assert.True(qarNegative.Succeeded, qarNegative.Message);
    var usd = await AuditFieldworkService.RecordDifferenceAsync(db, manager, new(w.EngagementId, null, "Revenue", "VALUATION", "FX difference on the USD receivable", 5_000m, "USD"));
    Assert.True(usd.Succeeded, usd.Message);

    // Maker/checker: the preparer cannot set the correction state; the Partner proposes one and rejects another with a reason.
    Assert.Equal(ErrorCodes.ScopeDenied, (await AuditFieldworkService.SetDifferenceCorrectionStateAsync(db, manager,
      new(qarPositive.Value!.AuditDifferenceId, AuditDifferenceCorrectionStates.Proposed))).ErrorCode);
    Assert.True((await AuditFieldworkService.SetDifferenceCorrectionStateAsync(db, partner,
      new(qarPositive.Value!.AuditDifferenceId, AuditDifferenceCorrectionStates.Proposed))).Succeeded);
    Assert.True((await AuditFieldworkService.SetDifferenceCorrectionStateAsync(db, partner,
      new(qarNegative.Value!.AuditDifferenceId, AuditDifferenceCorrectionStates.Rejected, "Rejected: the freight cut-off belongs to the next period."))).Succeeded);

    var srm = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId,
      "Review the gross versus net presentation with the Partner before clearance.")).Value;
    var srmText = DocumentText((await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == srm)).Content);
    Assert.Contains("Gross", srmText);
    Assert.Contains("20,000.00", srmText);           // QAR gross absolute sum, not the signed zero
    Assert.Contains("0.00", srmText);                // QAR signed net is zero and still shown
    Assert.Contains("5,000.00", srmText);            // USD remains separately identified
    Assert.Contains("no approved translation basis", srmText);
    Assert.Contains("Gross exceeds PM.", srmText);   // factual SAD/PM comparison (PM is QAR 1.00 in this fixture)
    // STE 4.3.3: each recorded adjustment is itemised with its correction state and journal link, not only per-currency counts.
    Assert.Contains("Correction state", srmText);
    Assert.Contains("PROPOSED", srmText);
    Assert.Contains("REJECTED", srmText);
    Assert.Contains("No journal recorded", srmText);
    Assert.Contains("Planning materiality (PM): 1.00 QAR.", srmText);
    Assert.Contains("QAR: proposed 1, agreed 0, rejected 1, applied 0.", srmText);
    Assert.Contains("are outstanding, of which 0 are critical", srmText);
    Assert.DoesNotContain("Total unadjusted differences:", srmText);
    Assert.DoesNotContain("immaterial", srmText, StringComparison.OrdinalIgnoreCase);

    var repLetter = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.RepresentationLetter)).Value!.DeliverableId!.Value;
    var letterText = DocumentText((await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == repLetter)).Content);
    Assert.Contains("QAR gross 20,000.00, net 0.00", letterText);
    Assert.Contains("USD gross 5,000.00, net 5,000.00", letterText);
    Assert.Contains("In management's opinion, the effects of uncorrected misstatements are immaterial", letterText);
    Assert.DoesNotContain("The effects of uncorrected misstatements (total", letterText);

    var afr = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.AuditFindingsReport)).Value!.DeliverableId!.Value;
    var afrText = DocumentText((await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == afr)).Content);
    Assert.Contains("20,000.00", afrText);
    Assert.Contains("5,000.00", afrText);
    Assert.DoesNotContain("Total:", afrText);
  }

  [Fact]
  public async Task HoldingLetterSupersededByChangedOutstandingSetIsRefusedAtDispatchUntilReissued()
  {
    // STE-GAP-005: a letter issued for one outstanding critical set must never be dispatched after that set changes.
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var senior = w.A("senior", "Senior");
    var manager = w.A("manager", "Manager");
    var partner = w.A("partner", "Partner");
    Guid bankId;
    Guid debtorId;
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.True((await AuditProgramService.ReviewResultAsync(db, senior, new(w.ResultId, "REVIEWED", null))).Succeeded);
    bankId = await CreateSupportedDispatchedConfirmationAsync(db, w, AuditAreaCodes.CashBank, "ACC-BANK", 500_000m,
      "Qatar National Bank", "Verified channel", "DISP-BANK");
    debtorId = await CreateSupportedDispatchedConfirmationAsync(db, w, "RECEIVABLES", "ACC-RECEIVABLES", 500_000m,
      "Gulf Trading Customer", "Verified channel", "DISP-RECEIVABLES");
    var observation = (await db.AuditConfirmationCases.AsNoTracking().Where(x => x.EngagementId == w.EngagementId)
      .MaxAsync(x => x.DispatchedAt))!.Value.AddDays(25);
    var aged = await AuditDeliverableService.ConfirmationDashboardAtAsync(db, senior, w.EngagementId, observation);
    Assert.True(aged.Succeeded, aged.Message);
    Assert.All(aged.Value!, row => Assert.Equal(25, row.DaysSinceDispatch));
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, bankId, true, "Bank is material to cash and the opinion")).Succeeded);
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, debtorId, true, "Receivables are material")).Succeeded);

    // Both critical cases are unreturned, so the first holding letter records the two-case set.
    var srm = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Confirmations reviewed.")).Value;
    Assert.True((await AuditDeliverableService.PartnerClearAsync(db, partner, srm, "Risk areas reviewed.", "Notes reviewed.")).Succeeded);
    Assert.True((await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "UNMODIFIED", null, null)).Succeeded);
    var first = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!;
    Assert.Null(first.DeliverableId);
    Assert.NotNull(first.HoldingLetterId);
    var issued = await HoldingLetterDispatch.StatusAsync(db, w.FirmId, w.EngagementId);
    Assert.Equal((2, "NOT_DISPATCHED"), (issued.OutstandingCount, issued.State));

    // Reducing the debtor case to noncritical changes the outstanding set while one critical case remains: the letter is superseded.
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, debtorId, false, "Reduced after the receivables reply was expected")).Succeeded);
    var superseded = await HoldingLetterDispatch.StatusAsync(db, w.FirmId, w.EngagementId);
    Assert.Equal((1, "SUPERSEDED"), (superseded.OutstandingCount, superseded.State));
    var refused = await HoldingLetterDispatch.DispatchCurrentAsync(db, manager, w.EngagementId);
    Assert.Equal(ErrorCodes.GenerationStale, refused.ErrorCode);
    Assert.Contains("Generate the report again", refused.Message);
    Assert.Empty(await db.CommercialNotifications.AsNoTracking().Where(x => x.DeliverableId == first.HoldingLetterId).ToListAsync());

    // The changed facts stale the earlier clearance chain, so the report is regenerated through it; the new letter is current.
    var srm2 = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Bank case still outstanding.")).Value;
    Assert.True((await AuditDeliverableService.PartnerClearAsync(db, partner, srm2, "Risk areas reviewed.", "Notes reviewed.")).Succeeded);
    Assert.True((await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "UNMODIFIED", null, null)).Succeeded);
    var reissued = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!;
    Assert.NotEqual(first.HoldingLetterId, reissued.HoldingLetterId);
    var current = await HoldingLetterDispatch.StatusAsync(db, w.FirmId, w.EngagementId);
    Assert.Equal((reissued.HoldingLetterId, 1), (current.DeliverableId, current.OutstandingCount));
    Assert.NotEqual("SUPERSEDED", current.State);
  }

  [Fact]
  public async Task SrmClearanceOpinionReportsHoldingLetterClientLoopAndPngSigning()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var partner = w.A("partner", "Partner");
    var manager = w.A("manager", "Manager");
    var client = w.A("client", "ClientUser");
    Guid confirmationId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.True((await AuditProgramService.ReviewResultAsync(db, w.A("senior", "Senior"), new(w.ResultId, "REVIEWED", null))).Succeeded);
      confirmationId = await CreateSupportedDispatchedConfirmationAsync(db, w, AuditAreaCodes.CashBank, "ACC-1000", 800_000m,
        "Qatar National Bank", "Bank website", "DISP-1");
      var dispatchedAt = (await db.AuditConfirmationCases.AsNoTracking().SingleAsync(x => x.Id == confirmationId)).DispatchedAt!.Value;
      Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.SetConfirmationCriticalityAsync(db, w.A("senior", "Senior"), confirmationId, true, "Cash is material")).ErrorCode);
      Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(db, manager, confirmationId, true, "Cash balance is material to the opinion")).Succeeded);
      var dashboard = (await AuditDeliverableService.ConfirmationDashboardAtAsync(db, w.A("senior", "Senior"), w.EngagementId, dispatchedAt.AddDays(20))).Value!.Single();
      Assert.Equal(("Bank", "FOLLOW_UP_DUE", true, 20), (dashboard.Type, dashboard.Monitoring, dashboard.Critical, dashboard.DaysSinceDispatch));
    }

    Guid srm;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      // The management letter is a selective client report (R09): the Manager designates the seeded
      // matter before the completion chain is compiled, so every facts digest from here on includes
      // the client-facing designation and its exact recommendation.
      Assert.True((await AuditPlanningService.DesignateManagementLetterFindingAsync(db, manager,
        new RecordManagementLetterDesignationRequest(await db.Findings.AsNoTracking().Select(x => x.Id).SingleAsync(), true,
          "Introduce a documented approval workflow before the next cycle."))).Succeeded);
      Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "UNMODIFIED", null, null)).ErrorCode);
      srm = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Clear the confirmation before signing.")).Value;
      Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.PartnerClearAsync(db, w.A("partner2", "Partner"), srm, "Reviewed", "Reviewed")).ErrorCode);
      Assert.True((await AuditDeliverableService.PartnerClearAsync(db, partner, srm, "Revenue and cash reviewed.", "Notes 1–14 reviewed.")).Succeeded);
      foreach (var type in new[] { "QUALIFIED", "ADVERSE", "DISCLAIMER" })
      {
        Assert.Equal(ErrorCodes.AuditPlanning.Invalid, (await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, type, null, "basis")).ErrorCode);
        Assert.Equal(ErrorCodes.AuditPlanning.Invalid, (await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, type, "Inventory", " ")).ErrorCode);
        Assert.Equal(ErrorCodes.AuditPlanning.Invalid, (await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, type, new string('a', 201), "basis")).ErrorCode);
        Assert.Equal(ErrorCodes.AuditPlanning.Invalid, (await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, type, "Inventory", new string('a', 4001))).ErrorCode);
      }
      Assert.True((await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "QUALIFIED", "Inventory",
        "We were unable to observe the counting of inventory held at 31 December 2026, stated at QAR 2.1 million.")).Succeeded);
      // The critical confirmation holds the report and produces a holding letter.
      var held = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!;
      Assert.Null(held.DeliverableId);
      Assert.NotNull(held.HoldingLetterId);
      var letter = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == held.HoldingLetterId);
      Assert.Contains("Qatar National Bank", DocumentText(letter.Content));
    }

    // Closing the confirmation changes the reviewed facts: SRM, clearance and opinion go stale and must be redone.
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      // The critical confirmation closes through its real returned and independently evaluated response;
      // a direct status edit no longer represents a valid critical closure (STE-REM-08).
      var recorded = await AuditFieldworkService.RecordConfirmationResponseAsync(db, w.A("senior", "Senior"),
        new RecordConfirmationResponseRequest(confirmationId, "Direct bank confirmation", "Verified bank email channel", "BANK-CONF-1", 800_000m,
          "Authenticated bank domain and signatory", AuditConfirmationDecisions.Agreed));
      Assert.True(recorded.Succeeded, recorded.Message);
      var responseId = await db.AuditConfirmationResponses.AsNoTracking()
        .Where(x => x.ConfirmationCaseId == confirmationId).OrderByDescending(x => x.Revision).Select(x => x.Id).FirstAsync();
      Assert.True((await AuditFieldworkService.ReviewConfirmationResponseAsync(db, manager, new ReviewConfirmationResponseRequest(responseId))).Succeeded);
      Assert.True((await AuditFieldworkService.CloseConfirmationAsync(db, manager, new CloseConfirmationRequest(confirmationId, "Response received, evaluated and agreed."))).Succeeded);
      var stale = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == srm);
      Assert.False(await AuditDeliverableService.IsCurrentAsync(db, partner, stale));
      Assert.Null(await AuditDeliverableService.CurrentOpinionAsync(db, partner, w.EngagementId));
      Assert.Equal(ErrorCodes.GenerationStale, (await AuditDeliverableService.PartnerClearAsync(db, partner, srm, "x", "y")).ErrorCode);
      var srm2 = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Ready for Partner clearance.")).Value;
      Assert.Equal(stale.Version + 1, (await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == srm2)).Version);
      Assert.True((await AuditDeliverableService.PartnerClearAsync(db, partner, srm2, "Revenue and cash reviewed.", "Notes 1–14 reviewed.")).Succeeded);
      Assert.True((await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "QUALIFIED", "Inventory",
        "We were unable to observe the counting of inventory held at 31 December 2026, stated at QAR 2.1 million.")).Succeeded);
    }

    Guid iar, repLetter, repReview, iarReview;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      foreach (var kind in new[] { DeliverableKinds.AuditFindingsReport, DeliverableKinds.ManagementLetter })
      {
        var report = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, kind)).Value!;
        var text = DocumentText((await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == report.DeliverableId)).Content);
        Assert.Contains("Credit notes approved without review", text);
        if (kind == DeliverableKinds.ManagementLetter)
        {
          Assert.Contains("Approval workflow introduced from March.", text);
          Assert.Contains("Introduce a documented approval workflow before the next cycle.", text);
        }
      }
      iar = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.IndependentAuditorsReport)).Value!.DeliverableId!.Value;
      var iarText = DocumentText((await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == iar)).Content);
      Assert.Contains("Basis for Qualified Opinion", iarText);
      Assert.Contains("Focus area: Inventory.", iarText);
      Assert.Contains("unable to observe the counting of inventory", iarText);
      repLetter = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.RepresentationLetter)).Value!.DeliverableId!.Value;
      repReview = (await AuditDeliverableService.ShareWithClientAsync(db, manager, repLetter)).Value;
      iarReview = (await AuditDeliverableService.ShareWithClientAsync(db, manager, iar)).Value;
    }

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      // PNG specimen: a non-PNG is refused; the Partner registers one.
      Assert.Equal(ErrorCodes.AuditPlanning.Invalid, (await AuditDeliverableService.RegisterSignatureAsync(db, partner, Encoding.UTF8.GetBytes("not a png"))).ErrorCode);
      Assert.True((await AuditDeliverableService.RegisterSignatureAsync(db, partner, Png(200, 60))).Succeeded);
      Assert.True((await AuditDeliverableService.RegisterSignatureAsync(db, w.A("partner2", "Partner"), Png(200, 60))).Succeeded);

      // Client loop: a comment blocks signing until resolved and the representation letter is acknowledged at its exact hash.
      var comment = await AuditDeliverableService.CommentAsync(db, client, iarReview, "Please correct the inventory amount to QAR 2.1 million.");
      Assert.True(comment.Succeeded, comment.Message);
      Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar)).ErrorCode);
      Assert.True((await AuditDeliverableService.ResolveCommentAsync(db, manager, comment.Value, "Amount confirmed as QAR 2.1 million in the basis paragraph.")).Succeeded);
      Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar)).ErrorCode); // letter not acknowledged
      Assert.Equal(ErrorCodes.GenerationStale, (await AuditDeliverableService.AcknowledgeAsync(db, client, repReview, new string('0', 64))).ErrorCode);
      var letterSha = (await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == repLetter)).ContentSha256;
      Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.AcknowledgeAsync(db, manager, repReview, letterSha)).ErrorCode);
      Assert.True((await AuditDeliverableService.AcknowledgeAsync(db, client, repReview, letterSha)).Succeeded);

      Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar)).ErrorCode); // acknowledgement is not a signed scan
      var scan = await AuditDeliverableService.UploadSignedRepresentationAsync(db, client, repLetter, letterSha, "Authorized Management", CompletionTestFixtures.SignedPdf());
      Assert.True(scan.Succeeded, scan.Message);
      var scanned = await db.SignedRepresentationLetters.AsNoTracking().SingleAsync(x => x.Id == scan.Value);
      Assert.True((await AuditDeliverableService.VerifySignedRepresentationAsync(db, partner, scan.Value, scanned.ContentSha256, "Verified management signature and all pages against the exact generated version.")).Succeeded);
      Assert.True((await AuditDeliverableService.RegisterFirmSealAsync(db, partner, Png(100, 100))).Succeeded);
      // Only the deciding Engagement Partner signs, once, embedding the PNG into that exact version.
      Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.SignIndependentReportAsync(db, w.A("partner2", "Partner"), iar)).ErrorCode);

      // EQR enforcement: when an EQR case exists, non-concurred status blocks signing
      var eqrPartner = w.A("partner2", "Partner");
      var eqrAdmin = w.A("administrator", "Administrator");

      async Task<RecordEqrDecisionRequest> Reviewed(ActorContext reviewer, string status, string notes, bool discussed)
      {
        var basis = await AuditDeliverableService.GetEqrReviewBasisAsync(db, reviewer, w.EngagementId);
        Assert.True(basis.Succeeded, basis.Message);
        return new(status, notes, discussed, Guid.NewGuid().ToString("D"), basis.Value!.CaseRevision,
          basis.Value.FactsDigest, basis.Value.ReportDeliverableId, basis.Value.ReportSha256);
      }

      // The Engagement Partner cannot perform EQR on their own engagement
      var epAttempt = await AuditDeliverableService.RecordEqrDecisionAsync(db, partner, w.EngagementId,
        new RecordEqrDecisionRequest("CONCURRED", "Attempt by EP", true, Guid.NewGuid().ToString("D"), 0, new string('a', 64)));
      Assert.False(epAttempt.Succeeded);
      Assert.Equal(ErrorCodes.ScopeDenied, epAttempt.ErrorCode);

      // EQR Changes Requested blocks signing and establishes the assigned reviewer.
      var changesDecision = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId,
        await Reviewed(eqrPartner, "CHANGES_REQUESTED", "Review note on valuation", false));
      Assert.True(changesDecision.Succeeded, changesDecision.Message);
      Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar)).ErrorCode);

      // An Administrator may override the assigned reviewer; the retained decision
      // identifies the actual decider, while the case assignment remains with partner2.
      var adminChanges = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrAdmin, w.EngagementId,
        await Reviewed(eqrAdmin, "CHANGES_REQUESTED", "Administrative review note", false));
      Assert.True(adminChanges.Succeeded, adminChanges.Message);
      var adminDecision = await db.EqrDecisions.AsNoTracking().SingleAsync(x => x.Id == adminChanges.Value);
      Assert.Equal(eqrAdmin.UserId, adminDecision.DecidedByUserId);
      Assert.Equal(2, adminDecision.Revision);

      // Concurrence without findings discussed is refused
      var concurrenceRequest = await Reviewed(eqrPartner, "CONCURRED", "All matters discussed and concurred.", true);
      var prematureConcurrence = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId,
        concurrenceRequest with { FindingsDiscussed = false, Notes = "Premature concurrence" });
      Assert.False(prematureConcurrence.Succeeded);
      Assert.Equal(ErrorCodes.GateBlocked, prematureConcurrence.ErrorCode);

      var staleBasis = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId,
        concurrenceRequest with { ExpectedFactsDigest = new string('0', 64) });
      Assert.False(staleBasis.Succeeded);
      Assert.Equal(ErrorCodes.GenerationStale, staleBasis.ErrorCode);

      // Independent EQR Partner concurrence with findings discussed unblocks signing
      var concurred = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId, concurrenceRequest);
      Assert.True(concurred.Succeeded, concurred.Message);
      var concurredDecision = await db.EqrDecisions.AsNoTracking().SingleAsync(x => x.Id == concurred.Value);
      Assert.Equal(eqrPartner.UserId, concurredDecision.DecidedByUserId);
      Assert.Equal(3, concurredDecision.Revision);
      var eqrCase = await db.EqrCases.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId);
      Assert.Equal(eqrPartner.UserId, eqrCase.EqrPartnerUserId);
      Assert.Equal(concurred.Value, eqrCase.CurrentDecisionId);
      Assert.Equal(3, eqrCase.Revision);
      Assert.Equal(3, await db.EqrDecisions.CountAsync(x => x.EngagementId == w.EngagementId));

      // Exact replay returns the original decision; changed intent conflicts.
      var concurredReplay = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId, concurrenceRequest);
      Assert.True(concurredReplay.Succeeded);
      Assert.Equal(concurred.Value, concurredReplay.Value);
      var concurredConflict = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId,
        concurrenceRequest with { Status = "CHANGES_REQUESTED", Notes = "Different intent" });
      Assert.False(concurredConflict.Succeeded);
      Assert.Equal(ErrorCodes.IdempotencyConflict, concurredConflict.ErrorCode);
      var changedRevisionReplay = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId,
        concurrenceRequest with { ExpectedCaseRevision = 0 });
      Assert.Equal(ErrorCodes.IdempotencyConflict, changedRevisionReplay.ErrorCode);
      var changedBasisReplay = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId,
        concurrenceRequest with { ExpectedFactsDigest = new string('0', 64) });
      Assert.Equal(ErrorCodes.IdempotencyConflict, changedBasisReplay.ErrorCode);
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
        $"UPDATE eqr_decisions SET notes = 'tampered' WHERE id = {concurred.Value}"));
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
        $"DELETE FROM eqr_decisions WHERE id = {concurred.Value}"));

      var signed = await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar);
      Assert.True(signed.Succeeded, signed.Message);
      Assert.Equal(ErrorCodes.IdempotencyConflict, (await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar)).ErrorCode);
      var signedDoc = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == signed.Value);
      Assert.Equal(iar, signedDoc.SignedFromDeliverableId);
      Assert.Equal("application/pdf", signedDoc.ContentType);
      Assert.EndsWith(".pdf", signedDoc.FileName);
      Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(signedDoc.Content));
      using (var pdf = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(signedDoc.Content), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
      {
        Assert.True(pdf.PageCount > 0);
        Assert.Contains(pdf.Internals.GetAllObjects(), x => x is PdfSharp.Pdf.PdfDictionary d && d.Elements.GetName("/Subtype") == "/Image");
      }
      Assert.Equal(Hashing.Sha256Hex(signedDoc.Content), signedDoc.ContentSha256);
      Assert.True(await db.SignatureApplications.AnyAsync(x => x.SourceDeliverableId == iar && x.SignedByUserId == w.U["partner"].Id));
      // Without a configured certificate the report is honestly recorded and reported as image-only.
      Assert.Equal(ReportSignatureKinds.Visual, (await db.SignatureApplications.AsNoTracking().SingleAsync(x => x.SourceDeliverableId == iar)).SignatureKind);
      var imageOnly = await AuditDeliverableService.VerifyReportSignatureAsync(db, manager, signed.Value);
      Assert.Equal((ReportSignatureKinds.Visual, ReportSignatureStates.NotCertificateSigned), (imageOnly.Value!.SignatureKind, imageOnly.Value.State));
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE audit_deliverables SET content_sha256 = {new string('f', 64)} WHERE id = {signed.Value}"));

      // A report can change without changing the EQR case revision.
      var reviewedOldReport = await Reviewed(eqrPartner, "CONCURRED", "Reviewed the prior report.", true);
      var nextIar = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId,
        DeliverableKinds.IndependentAuditorsReport)).Value!.DeliverableId!.Value;
      var staleSubmission = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId, reviewedOldReport);
      Assert.False(staleSubmission.Succeeded);
      Assert.Equal(ErrorCodes.GenerationStale, staleSubmission.ErrorCode);
      Assert.Equal(3, await db.EqrDecisions.CountAsync(x => x.EngagementId == w.EngagementId));
      var staleSign = await AuditDeliverableService.SignIndependentReportAsync(db, partner, nextIar);
      Assert.False(staleSign.Succeeded);
      Assert.Equal(ErrorCodes.GenerationStale, staleSign.ErrorCode);

      var reconcur = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId,
        await Reviewed(eqrPartner, "CONCURRED", "Re-reviewed the current report and evidence.", true));
      Assert.True(reconcur.Succeeded, reconcur.Message);
      var oldReplay = await AuditDeliverableService.RecordEqrDecisionAsync(db, eqrPartner, w.EngagementId, concurrenceRequest);
      Assert.True(oldReplay.Succeeded, oldReplay.Message);
      Assert.Equal(concurred.Value, oldReplay.Value);
      var nextSigned = await AuditDeliverableService.SignIndependentReportAsync(db, partner, nextIar);
      Assert.True(nextSigned.Succeeded, nextSigned.Message);
      Assert.Equal(4, await db.EqrDecisions.CountAsync(x => x.EngagementId == w.EngagementId));
    }
  }

  [Fact]
  public async Task EqrDecisionRejectsChangedFactsAndDoesNotInventLegacyRequestProvenance()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var reviewer = w.A("partner2", "Partner");
    await using var db = new AuditSphereDbContext(pg.Options);
    var reviewResult = await AuditDeliverableService.GetEqrReviewBasisAsync(db, reviewer, w.EngagementId);
    Assert.True(reviewResult.Succeeded, reviewResult.Message);
    var reviewed = reviewResult.Value!;
    Assert.Equal(0, reviewed.CaseRevision);
    db.Findings.Add(new Finding { Id = Guid.NewGuid(), FirmId = w.FirmId, ClientId = w.ClientId,
      EngagementId = w.EngagementId, ActorId = w.U["senior"].Id, FindingType = "Control deficiency",
      ImpactDescription = "New evidence after EQR review", CreatedAt = DateTimeOffset.UtcNow });
    await db.SaveChangesAsync();
    var request = new RecordEqrDecisionRequest("IN_PROGRESS", null, false, Guid.NewGuid().ToString("D"),
      reviewed.CaseRevision, reviewed.FactsDigest, reviewed.ReportDeliverableId, reviewed.ReportSha256);
    var stale = await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, request);
    Assert.Equal(ErrorCodes.GenerationStale, stale.ErrorCode);
    Assert.False(await db.EqrDecisions.AnyAsync());
    Assert.False(await db.EqrCases.AnyAsync());

    // A retained pre-contract decision has server-selected evidence, not proof of reviewer-supplied input.
    var legacyCase = new EqrCase { Id = Guid.NewGuid(), FirmId = w.FirmId, ClientId = w.ClientId,
      EngagementId = w.EngagementId, EqrPartnerUserId = reviewer.UserId, Status = "IN_PROGRESS",
      Revision = 1, CreatedAt = DateTimeOffset.UtcNow };
    var legacy = new EqrDecision { Id = Guid.NewGuid(), FirmId = w.FirmId, ClientId = w.ClientId,
      EngagementId = w.EngagementId, EqrCaseId = legacyCase.Id, Revision = 1, Status = "IN_PROGRESS",
      DecidedByUserId = reviewer.UserId, DecidedAt = DateTimeOffset.UtcNow,
      ReviewedFactsDigest = reviewed.FactsDigest, RequestKey = request.RequestKey };
    db.EqrCases.Add(legacyCase);
    db.EqrDecisions.Add(legacy);
    await db.SaveChangesAsync();
    var replay = await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, request);
    Assert.Equal(ErrorCodes.IdempotencyConflict, replay.ErrorCode);
    Assert.Equal(request.RequestKey, (await db.EqrDecisions.AsNoTracking().SingleAsync()).RequestKey);
    Assert.Equal(1, await db.EqrDecisions.CountAsync());
  }

  [Fact]
  public async Task EqrDecisionRequiresExactReviewedBasisAndRecoversOriginalIntent()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var firstReport = await ReportReadyForSigningAsync(pg, w);
    var reviewer = w.A("partner2", "Partner");
    await using var db = new AuditSphereDbContext(pg.Options);
    var basis = await AuditDeliverableService.GetEqrReviewBasisAsync(db, reviewer, w.EngagementId);
    Assert.True(basis.Succeeded, basis.Message);
    Assert.Equal(firstReport, basis.Value!.ReportDeliverableId);
    var original = new RecordEqrDecisionRequest("CONCURRED", "Reviewed the exact report.", true,
      Guid.NewGuid().ToString("D"), basis.Value.CaseRevision, basis.Value.FactsDigest,
      basis.Value.ReportDeliverableId, basis.Value.ReportSha256);
    var nextReport = await AuditDeliverableService.GenerateReportAsync(db, w.A("manager", "Manager"), w.EngagementId,
      DeliverableKinds.IndependentAuditorsReport);
    Assert.True(nextReport.Succeeded, nextReport.Message);
    Assert.NotEqual(firstReport, nextReport.Value!.DeliverableId);
    var stale = await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, original);
    Assert.Equal(ErrorCodes.GenerationStale, stale.ErrorCode);
    Assert.Empty(await db.EqrDecisions.Where(x => x.EngagementId == w.EngagementId).ToListAsync());
    basis = await AuditDeliverableService.GetEqrReviewBasisAsync(db, reviewer, w.EngagementId);
    Assert.True(basis.Succeeded, basis.Message);
    original = original with { ExpectedCaseRevision = basis.Value!.CaseRevision, ExpectedFactsDigest = basis.Value.FactsDigest,
      ExpectedReportDeliverableId = basis.Value.ReportDeliverableId, ExpectedReportSha256 = basis.Value.ReportSha256 };
    var decided = await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, original);
    Assert.True(decided.Succeeded, decided.Message);
    var retained = await db.EqrDecisions.AsNoTracking().SingleAsync(x => x.Id == decided.Value);
    Assert.Equal((reviewer.UserId, basis.Value.FactsDigest, basis.Value.ReportDeliverableId, basis.Value.ReportSha256),
      (retained.DecidedByUserId, retained.ReviewedFactsDigest, retained.ReviewedReportDeliverableId, retained.ReviewedReportSha256));
    // Sign while the exact independent concurrence is current, before the later review reopens.
    var signed = await AuditDeliverableService.SignIndependentReportAsync(db, w.A("partner", "Partner"), nextReport.Value!.DeliverableId!.Value);
    Assert.True(signed.Succeeded, signed.Message);
    var laterBasis = await AuditDeliverableService.GetEqrReviewBasisAsync(db, reviewer, w.EngagementId);
    Assert.True(laterBasis.Succeeded, laterBasis.Message);
    var later = await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId,
      new("IN_PROGRESS", null, false, Guid.NewGuid().ToString("D"), laterBasis.Value!.CaseRevision,
        laterBasis.Value.FactsDigest, laterBasis.Value.ReportDeliverableId, laterBasis.Value.ReportSha256));
    Assert.True(later.Succeeded, later.Message);
    var admin = w.A("administrator", "Administrator");
    var state = await EngagementCreationWorkspace.StateAsync(db, w.A("partner", "Partner"), w.ClientId);
    Assert.True(state.Succeeded, state.Message);
    var draft = new EngagementCreationRequest(Guid.NewGuid(), state.Value!.ReviewBasis,
      new("Audit", "Audit", "2027-01-01", "2027-12-31"));
    var preview = await EngagementCreationWorkspace.PreviewAsync(db, w.A("partner", "Partner"), w.ClientId, draft);
    Assert.True(preview.Succeeded, preview.Message);
    var sibling = await EngagementCreationWorkspace.ExecuteAsync(db, w.A("partner", "Partner"), w.ClientId,
      draft with { Reviewed = true, ExpectedRequestHash = preview.Value!.RequestHash });
    Assert.True(sibling.Succeeded, sibling.Message);
    var other = await RoleAdministrationService.EnsureUserAsync(db, admin,
      new(w.U["administrator"].TenantId, Guid.NewGuid().ToString("D"), $"unassigned-eqr-{Guid.NewGuid():N}@example.test",
        "unassigned-eqr", "Staff", "APPROVED_ROSTER"));
    Assert.True(other.Succeeded, other.Message);
    Assert.True((await RoleAdministrationService.ApplyRoleGrantAsync(db, admin,
      new(other.Value, "Partner", "ENGAGEMENT", w.ClientId, w.EngagementId))).Succeeded);
    Assert.True((await RoleAdministrationService.ApplyRoleGrantAsync(db, admin,
      new(other.Value, "Administrator", "ENGAGEMENT", w.ClientId, sibling.Value!.EngagementId))).Succeeded);
    var otherReviewer = await db.Users.AsNoTracking().SingleAsync(x => x.Id == other.Value);
    var otherActor = new ActorContext(otherReviewer.Id, w.FirmId, otherReviewer.SessionEpoch, ["Partner", "Administrator"]);
    Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.GetEqrReviewBasisAsync(db, otherActor, w.EngagementId)).ErrorCode);
    Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.RecordEqrDecisionAsync(db, otherActor, w.EngagementId, original)).ErrorCode);
    var replay = await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, original);
    Assert.True(replay.Succeeded, replay.Message);
    Assert.Equal(decided.Value, replay.Value);
    Assert.Equal(ErrorCodes.IdempotencyConflict, (await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer,
      w.EngagementId, original with { ExpectedCaseRevision = original.ExpectedCaseRevision + 1 })).ErrorCode);
    Assert.Equal(ErrorCodes.IdempotencyConflict, (await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer,
      w.EngagementId, original with { ExpectedFactsDigest = new string('0', 64) })).ErrorCode);

    var freshBasis = await AuditDeliverableService.GetEqrReviewBasisAsync(db, reviewer, w.EngagementId);
    Assert.True(freshBasis.Succeeded, freshBasis.Message);
    var fresh = new RecordEqrDecisionRequest("IN_PROGRESS", "Further review", false, Guid.NewGuid().ToString("D"),
      freshBasis.Value!.CaseRevision, freshBasis.Value.FactsDigest, freshBasis.Value.ReportDeliverableId, freshBasis.Value.ReportSha256);
    var hold = new EngagementHold { Id = Guid.NewGuid(), FirmId = w.FirmId, EngagementId = w.EngagementId,
      HoldKind = "Independence", Reason = "Synthetic unresolved hold", CreatedAt = DateTimeOffset.UtcNow };
    db.EngagementHolds.Add(hold);
    await db.SaveChangesAsync();
    Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, fresh)).ErrorCode);
    Assert.Equal(decided.Value, (await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, original)).Value);
    hold.Released = true;
    hold.ReleasedAt = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync();
    var scheduled = await db.EngagementFileFreezes.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId);
    Assert.Equal((FileFreezeStates.Scheduled, signed.Value), (scheduled.State, scheduled.ReportDeliverableId));
    var clock = new FixedClock(scheduled.DueAt);
    var factory = new OperationContextFactory(new PbcSeed.OptionsDbContextFactory(pg.Options));
    var store = new PostgresOperationStore(factory);
    var handler = new FileFreezeHandler(clock);
    var options = new WorkerOptions(w.FirmId, "Test");
    var worker = new AuditSphereOps.Worker.Worker(new OperationDispatcher(store, new DurableOperationRegistry([handler], options), options),
      [new FileFreezeDiscovery(factory, store, handler, options, clock)], NullLogger<AuditSphereOps.Worker.Worker>.Instance);
    Assert.True(await worker.ProcessNextAsync());
    Assert.Equal(FileFreezeStates.Frozen, (await db.EngagementFileFreezes.AsNoTracking().SingleAsync(x => x.Id == scheduled.Id)).State);
    Assert.Equal(ErrorCodes.ProtectedState, (await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, fresh)).ErrorCode);
    Assert.Equal(decided.Value, (await AuditDeliverableService.RecordEqrDecisionAsync(db, reviewer, w.EngagementId, original)).Value);
    Assert.Single(await db.FrozenAccessAttempts.AsNoTracking().Where(x => x.EngagementId == w.EngagementId && x.Action == "record EQR decision").ToListAsync());
    Assert.Equal(2, await db.EqrDecisions.CountAsync(x => x.EngagementId == w.EngagementId));
  }

  private sealed class FixedClock(DateTimeOffset now) : TimeProvider
  {
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
  }

  private static async Task<Guid> SignedReportAsync(PgTestSchema pg, World w)
  {
    var iar = await ReportReadyForSigningAsync(pg, w);
    await using var db = new AuditSphereDbContext(pg.Options);
    var signed = await AuditDeliverableService.SignIndependentReportAsync(db, w.A("partner", "Partner"), iar);
    Assert.True(signed.Succeeded, $"Sign failed with: {signed.ErrorCode} - {signed.Message}");
    return signed.Value;
  }

  /// <summary>Everything the signing gate needs, stopping just before the Partner signs.</summary>
  private static async Task<Guid> ReportReadyForSigningAsync(PgTestSchema pg, World w)
  {
    var partner = w.A("partner", "Partner");
    var manager = w.A("manager", "Manager");
    await PartnerClearCurrentSummaryAsync(pg, w);
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.True((await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId, "UNMODIFIED", null, null)).Succeeded);
    var letter = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.RepresentationLetter)).Value!.DeliverableId!.Value;
    var shared = await AuditDeliverableService.ShareWithClientAsync(db, manager, letter);
    Assert.True(shared.Succeeded, $"ShareWithClientAsync: {shared.ErrorCode} - {shared.Message}");
    var acknowledged = await AuditDeliverableService.AcknowledgeAsync(db, w.A("client", "ClientUser"), shared.Value,
      (await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == letter)).ContentSha256);
    Assert.True(acknowledged.Succeeded, $"AcknowledgeAsync: {acknowledged.ErrorCode} - {acknowledged.Message}");
    var representation = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == letter);
    var scan = await AuditDeliverableService.UploadSignedRepresentationAsync(db, w.A("client", "ClientUser"), letter,
      representation.ContentSha256, "Authorized Management", CompletionTestFixtures.SignedPdf());
    Assert.True(scan.Succeeded, scan.Message);
    var uploaded = await db.SignedRepresentationLetters.AsNoTracking().SingleAsync(x => x.Id == scan.Value);
    Assert.True((await AuditDeliverableService.VerifySignedRepresentationAsync(db, partner, scan.Value, uploaded.ContentSha256,
      "Management signature and authority independently reviewed.")).Succeeded);
    Assert.True((await AuditDeliverableService.RegisterFirmSealAsync(db, partner, Png(100, 100))).Succeeded);
    var iar = (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId,
      DeliverableKinds.IndependentAuditorsReport)).Value!.DeliverableId!.Value;
    Assert.True((await AuditDeliverableService.RegisterSignatureAsync(db, partner, Png(120, 40))).Succeeded);
    return iar;
  }

  private static async Task<Guid> PartnerClearCurrentSummaryAsync(PgTestSchema pg, World w)
  {
    var partner = w.A("partner", "Partner");
    var manager = w.A("manager", "Manager");
    await using var db = new AuditSphereDbContext(pg.Options);
    var result = await db.AuditProcedureResults.AsNoTracking().SingleAsync(x => x.Id == w.ResultId);
    var inputGeneration = await db.ClientSafetyStates.AsNoTracking().Where(x => x.FirmId == w.FirmId && x.Id == w.ClientId)
      .Select(x => x.InputGeneration).SingleAsync();
    var resultId = w.ResultId;
    if (result.InputGeneration != inputGeneration)
    {
      Guid? mappingId = w.PlanningMappingId == Guid.Empty ? null : w.PlanningMappingId;
      var selectedSource = await MaterialityEngineService.GetSourceAsync(db, w.A("partner2", "Partner"), w.EngagementId, default, mappingId);
      Assert.True(selectedSource.Succeeded, $"GetSourceAsync failed: {selectedSource.ErrorCode} - {selectedSource.Message}");
      var calculation = await MaterialityEngineService.CalculateAsync(db, w.A("partner2", "Partner"),
        new(w.EngagementId, MaterialityBenchmarks.Revenue, null, 1m, 75m, 5m, "Revenue-driven trading entity",
          MappingId: mappingId, ExpectedDatasetId: mappingId is null ? null : selectedSource.Value!.DatasetId,
          ExpectedMappingVersion: mappingId is null ? null : selectedSource.Value!.MappingVersion,
          ExpectedDatasetDigest: mappingId is null ? null : selectedSource.Value!.DatasetDigest));
      Assert.True(calculation.Succeeded, $"CalculateAsync failed: {calculation.ErrorCode} - {calculation.Message}");
      var approval = await AuditPlanningService.ApproveMaterialityAssessmentAsync(db, partner, calculation.Value!.AssessmentId);
      Assert.True(approval.Succeeded, $"ApproveMaterialityAssessmentAsync failed: {approval.ErrorCode} - {approval.Message}");
      var resubmitted = await AuditProgramService.SubmitResultAsync(db, w.A("associate", "Staff"),
        new(w.ProcedureId, inputGeneration, "Selected 25 invoices around year end and agreed them to dispatch notes after the current accounting inputs were finalized.",
          "{}", ["synthetic-current-period-vouching"], "Revenue is recorded in the correct period."));
      Assert.True(resubmitted.Succeeded, $"SubmitResultAsync failed: {resubmitted.ErrorCode} - {resubmitted.Message}");
      resultId = resubmitted.Value!.AuditProcedureResultId;
    }
    var reviewed = await AuditProgramService.ReviewResultAsync(db, w.A("senior", "Senior"), new(resultId, "REVIEWED", null));
    Assert.True(reviewed.Succeeded, $"ReviewResultAsync failed: {reviewed.ErrorCode} - {reviewed.Message}");
    var srm = (await AuditDeliverableService.GenerateSummaryReviewMemorandumAsync(db, manager, w.EngagementId, "Ready.")).Value;
    var clearResult = await AuditDeliverableService.PartnerClearAsync(db, partner, srm, "Risks reviewed.", "Notes reviewed.");
    Assert.True(clearResult.Succeeded, $"PartnerClearAsync failed: {clearResult.ErrorCode} - {clearResult.Message}");
    return srm;
  }

  [Fact]
  public async Task OpinionClearanceParents_RejectForeignScopeAndPreserveExactEvidence()
  {
    const string baseline = "20261029124914_ArchiveCopyOperationScope";
    const string current = "20261029134026_CompletionDecisionParentScope";
    await using var sourcePg = await PgTestSchema.CreateAsync();
    async Task<(World World, Guid Srm, Guid Clearance, Guid Opinion)> CompleteAsync()
    {
      var w = await SeedAsync(sourcePg);
      var srmId = await PartnerClearCurrentSummaryAsync(sourcePg, w);
      await using var db = new AuditSphereDbContext(sourcePg.Options);
      var partner = w.A("partner", "Partner");
      var decided = await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId,
        AuditOpinionTypes.Unmodified, null, null);
      Assert.True(decided.Succeeded, decided.Message);
      var srm = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == srmId);
      Assert.Equal(DeliverableKinds.SummaryReviewMemorandum, srm.Kind);
      Assert.Equal((w.FirmId, w.ClientId, w.EngagementId), (srm.FirmId, srm.ClientId, srm.EngagementId));
      Assert.NotEmpty(srm.Content);
      Assert.Null(srm.SignedFromDeliverableId);
      Assert.Equal(Hashing.Sha256Hex(srm.Content), srm.ContentSha256);
      var amounts = await db.TrialBalanceRows.AsNoTracking()
        .Where(r => db.TrialBalanceDatasets.Any(d => d.Id == r.DatasetId && d.FirmId == w.FirmId && d.EngagementId == w.EngagementId))
        .OrderByDescending(r => r.Amount).Select(r => new { r.Amount, r.Currency }).ToArrayAsync();
      Assert.Equal(new[] { 100m, -100m }, amounts.Select(r => r.Amount).ToArray());
      Assert.All(amounts, r => Assert.Equal("QAR", r.Currency));
      var clearance = await AuditDeliverableService.CurrentClearanceAsync(db, partner, w.EngagementId);
      Assert.NotNull(clearance);
      Assert.Equal(srmId, clearance.SummaryReviewMemorandumId);
      Assert.Equal(partner.UserId, clearance.PartnerUserId);
      var opinion = await AuditDeliverableService.CurrentOpinionAsync(db, partner, w.EngagementId);
      Assert.NotNull(opinion);
      Assert.Equal(decided.Value, opinion.Id);
      Assert.Equal(clearance.Id, opinion.PartnerClearanceId);
      Assert.Equal(AuditOpinionTypes.Unmodified, opinion.OpinionType);
      Assert.Null(opinion.BasisText);
      Assert.Null(opinion.AffectedTaxonomyNodeId);
      return (w, srmId, clearance.Id, opinion.Id);
    }
    var own = await CompleteAsync();
    var foreign = await CompleteAsync();
    Assert.NotEqual(own.World.FirmId, foreign.World.FirmId);
    await using (var db = new AuditSphereDbContext(sourcePg.Options))
      foreach (var (actor, other) in new[]
      {
        (own.World.A("partner", "Partner"), foreign), (foreign.World.A("partner", "Partner"), own)
      })
      {
        Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.PartnerClearAsync(db, actor,
          other.Srm, "Synthetic foreign risk review.", "Synthetic foreign notes review.")).ErrorCode);
        Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.DecideOpinionAsync(db, actor,
          other.World.EngagementId, AuditOpinionTypes.Unmodified, null, null)).ErrorCode);
        Assert.Null(await AuditDeliverableService.CurrentClearanceAsync(db, actor, other.World.EngagementId));
        Assert.Null(await AuditDeliverableService.CurrentOpinionAsync(db, actor, other.World.EngagementId));
      }

    // Actual current commands above prove professional approval/currentness and permission denial.
    // The old schema below proves only retained exact output bytes and relational migration behavior.
    await using var pg = await PgTestSchema.CreateAsync(baseline);
    await SeedHistoricalOpinionRetentionAsync(pg, own.World);
    await SeedHistoricalOpinionRetentionAsync(pg, foreign.World);
    await ImportExactOpinionOutputsAsync(sourcePg, pg,
      [own.Srm, foreign.Srm], [own.Clearance, foreign.Clearance], [own.Opinion, foreign.Opinion]);

    var otherClient = Guid.CreateVersion7();
    var otherClientEngagement = Guid.CreateVersion7();
    var siblingEngagement = Guid.CreateVersion7();
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      db.PracticeClients.Add(new PracticeClient { Id = otherClient, FirmId = own.World.FirmId,
        LegalName = "Synthetic clearance scope control", CreatedAt = DateTimeOffset.UtcNow });
      db.ClientSafetyStates.Add(new ClientSafetyState { Id = otherClient, FirmId = own.World.FirmId });
      db.Engagements.AddRange(
        new Engagement { Id = otherClientEngagement, FirmId = own.World.FirmId, PracticeClientId = otherClient, CreatedAt = DateTimeOffset.UtcNow },
        new Engagement { Id = siblingEngagement, FirmId = own.World.FirmId, PracticeClientId = own.World.ClientId, CreatedAt = DateTimeOffset.UtcNow });
      await db.SaveChangesAsync();
    }
    async Task<string[]> SnapshotAsync()
    {
      var result = new List<string>();
      await using var connection = new NpgsqlConnection(pg.ConnectionString);
      await connection.OpenAsync();
      foreach (var table in new[] { "audit_deliverables", "partner_completion_clearances", "audit_opinion_decisions",
        "trial_balance_datasets", "trial_balance_rows", "mapping_versions", "audit_procedures",
        "audit_procedure_results", "audit_procedure_reviews", "materiality_assessments" })
      {
        // Identifiers are restricted to the fixed list above.
        await using var command = new NpgsqlCommand(
          $"SELECT COALESCE(jsonb_agg(to_jsonb(r) ORDER BY r.id), '[]'::jsonb)::text FROM {table} r", connection);
        result.Add((string)(await command.ExecuteScalarAsync())!);
      }
      return result.ToArray();
    }
    await using var migrationDb = new AuditSphereDbContext(pg.Options);
    var migrator = migrationDb.GetService<IMigrator>();
    var priorApplied = (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray();
    Assert.Equal(baseline, priorApplied[^1]);
    var oldCatalog = await CatalogAsync(false);
    await AssertNewScopeAsync(false);
    var before = await SnapshotAsync();
    await migrator.MigrateAsync(current);
    Assert.Equal(priorApplied.Append(current).ToArray(), (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray());
    Assert.Equal(oldCatalog, await CatalogAsync(false));
    Assert.Equal(before, await SnapshotAsync());
    await AssertNewScopeAsync(true);
    var accepted = new List<string>();
    await using (var connection = new NpgsqlConnection(pg.ConnectionString))
    {
      await connection.OpenAsync();
      await using var tx = await connection.BeginTransactionAsync();
      // These rollback-only headers are structural scope controls, not additional human decisions.
      var parents = new List<(string Label, Guid Srm, Guid Clearance)> { ("foreign-firm parent", foreign.Srm, foreign.Clearance) };
      foreach (var (label, client, engagement) in new[]
      {
        ("same-firm different-client parent", otherClient, otherClientEngagement),
        ("same-client sibling-engagement parent", own.World.ClientId, siblingEngagement)
      })
      {
        var memo = Guid.CreateVersion7();
        var clearance = Guid.CreateVersion7();
        await using var command = new NpgsqlCommand("""
          INSERT INTO audit_deliverables
          SELECT (jsonb_populate_record(NULL::audit_deliverables, to_jsonb(r) || jsonb_build_object(
            'id', @memo, 'client_id', @client, 'engagement_id', @engagement))).*
          FROM audit_deliverables r WHERE r.id = @sourceMemo;
          INSERT INTO partner_completion_clearances
          SELECT (jsonb_populate_record(NULL::partner_completion_clearances, to_jsonb(r) || jsonb_build_object(
            'id', @clearance, 'client_id', @client, 'engagement_id', @engagement, 'summary_review_memorandum_id', @memo))).*
          FROM partner_completion_clearances r WHERE r.id = @sourceClearance;
          """, connection, tx);
        command.Parameters.AddWithValue("memo", memo);
        command.Parameters.AddWithValue("clearance", clearance);
        command.Parameters.AddWithValue("client", client);
        command.Parameters.AddWithValue("engagement", engagement);
        command.Parameters.AddWithValue("sourceMemo", own.Srm);
        command.Parameters.AddWithValue("sourceClearance", own.Clearance);
        Assert.Equal(2, await command.ExecuteNonQueryAsync());
        parents.Add((label, memo, clearance));
      }
      foreach (var (table, parentColumn, sourceId, ownParent) in new[]
      {
        ("partner_completion_clearances", "summary_review_memorandum_id", own.Clearance, own.Srm),
        ("audit_opinion_decisions", "partner_clearance_id", own.Opinion, own.Clearance)
      })
      {
        async Task<int> InsertAsync(Guid firm, Guid client, Guid engagement, Guid parent)
        {
          // Table and parent-column identifiers come only from the fixed pair above.
          await using var command = new NpgsqlCommand($"""
            INSERT INTO {table}
            SELECT (jsonb_populate_record(NULL::{table}, to_jsonb(r) || jsonb_build_object(
              'id', @id, 'firm_id', @firm, 'client_id', @client, 'engagement_id', @engagement,
              '{parentColumn}', @parent))).* FROM {table} r WHERE r.id = @source;
            """, connection, tx);
          command.Parameters.AddWithValue("id", Guid.CreateVersion7());
          command.Parameters.AddWithValue("firm", firm);
          command.Parameters.AddWithValue("client", client);
          command.Parameters.AddWithValue("engagement", engagement);
          command.Parameters.AddWithValue("parent", parent);
          command.Parameters.AddWithValue("source", sourceId);
          return await command.ExecuteNonQueryAsync();
        }
        await tx.SaveAsync("positive");
        Assert.Equal(1, await InsertAsync(own.World.FirmId, own.World.ClientId, own.World.EngagementId, ownParent));
        await tx.RollbackAsync("positive");
        var probes = parents.Select(p => (p.Label, own.World.FirmId, own.World.ClientId, own.World.EngagementId,
          Parent: table == "partner_completion_clearances" ? p.Srm : p.Clearance)).ToList();
        probes.Add(("isolated child firm", foreign.World.FirmId, own.World.ClientId, own.World.EngagementId, ownParent));
        probes.Add(("isolated child client", own.World.FirmId, otherClient, own.World.EngagementId, ownParent));
        probes.Add(("isolated child engagement", own.World.FirmId, own.World.ClientId, siblingEngagement, ownParent));
        foreach (var (label, firm, client, engagement, parent) in probes)
        {
          await tx.SaveAsync("probe");
          try
          {
            Assert.Equal(1, await InsertAsync(firm, client, engagement, parent));
            accepted.Add(table + ": " + label);
          }
          catch (PostgresException ex) { Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState); }
          await tx.RollbackAsync("probe");
        }
      }
      await tx.RollbackAsync();
    }
    Assert.Equal(before, await SnapshotAsync());
    Assert.True(accepted.Count == 0, "Out-of-scope completion parents were accepted: " + string.Join("; ", accepted));

    var applied = (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray();
    Assert.Equal(current, applied[^1]);
    async Task<string> CatalogAsync(bool newObjects)
    {
      await using var connection = new NpgsqlConnection(pg.ConnectionString);
      await connection.OpenAsync();
      await using var command = new NpgsqlCommand("""
        SELECT jsonb_build_object(
          'indexes', (SELECT jsonb_agg(jsonb_build_array(indexname,indexdef) ORDER BY indexname)
            FROM pg_indexes WHERE schemaname=current_schema()
              AND tablename IN ('audit_deliverables','partner_completion_clearances','audit_opinion_decisions')
              AND (indexname IN ('ak_partner_clearance_scope_id',
                'IX_partner_completion_clearances_firm_id_client_id_engagement_~',
                'IX_audit_opinion_decisions_firm_id_client_id_engagement_id_par~'))=@new),
          'constraints', (SELECT jsonb_agg(jsonb_build_array(conname,pg_get_constraintdef(oid),convalidated,condeferrable) ORDER BY conname)
            FROM pg_constraint WHERE connamespace=current_schema()::regnamespace
              AND conrelid IN ('audit_deliverables'::regclass,'partner_completion_clearances'::regclass,'audit_opinion_decisions'::regclass)
              AND (conname IN ('ak_partner_clearance_scope_id','fk_partner_clearance_srm_scope','fk_audit_opinion_clearance_scope'))=@new))::text
        """, connection);
      command.Parameters.AddWithValue("new", newObjects);
      return (string)(await command.ExecuteScalarAsync())!;
    }
    async Task AssertNewScopeAsync(bool present)
    {
      using var catalog = JsonDocument.Parse(await CatalogAsync(true));
      var constraints = catalog.RootElement.GetProperty("constraints");
      var indexes = catalog.RootElement.GetProperty("indexes");
      if (!present)
      {
        Assert.Equal(JsonValueKind.Null, constraints.ValueKind);
        Assert.Equal(JsonValueKind.Null, indexes.ValueKind);
        return;
      }
      Assert.Equal(3, constraints.GetArrayLength());
      var keyIndex = Assert.Single(indexes.EnumerateArray());
      Assert.Equal("ak_partner_clearance_scope_id", keyIndex[0].GetString());
      Assert.Contains("CREATE UNIQUE INDEX", keyIndex[1].GetString());
      Assert.Contains("(firm_id, client_id, engagement_id, id)", keyIndex[1].GetString());
      foreach (var row in constraints.EnumerateArray())
      {
        Assert.True(row[2].GetBoolean());
        Assert.False(row[3].GetBoolean());
        var definition = row[1].GetString()!;
        switch (row[0].GetString())
        {
          case "ak_partner_clearance_scope_id":
            Assert.Equal("UNIQUE (firm_id, client_id, engagement_id, id)", definition);
            break;
          case "fk_partner_clearance_srm_scope":
            Assert.Equal("FOREIGN KEY (firm_id, client_id, engagement_id, summary_review_memorandum_id) REFERENCES audit_deliverables(firm_id, client_id, engagement_id, id) ON DELETE RESTRICT", definition);
            break;
          case "fk_audit_opinion_clearance_scope":
            Assert.Equal("FOREIGN KEY (firm_id, client_id, engagement_id, partner_clearance_id) REFERENCES partner_completion_clearances(firm_id, client_id, engagement_id, id) ON DELETE RESTRICT", definition);
            break;
          default: Assert.Fail("Unexpected completion scope constraint."); break;
        }
      }
    }
    await AssertNewScopeAsync(true);
    Assert.Contains("FOREIGN KEY (summary_review_memorandum_id)", oldCatalog);
    Assert.Contains("FOREIGN KEY (partner_clearance_id)", oldCatalog);
    var retained = await SnapshotAsync();
    await migrator.MigrateAsync(baseline);
    Assert.Equal(applied[..^1], (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray());
    Assert.Equal(oldCatalog, await CatalogAsync(false));
    Assert.Equal(retained, await SnapshotAsync());
    await AssertNewScopeAsync(false);
    await migrator.MigrateAsync(current);
    Assert.Equal(applied, (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray());
    Assert.Equal(oldCatalog, await CatalogAsync(false));
    Assert.Equal(retained, await SnapshotAsync());
    await AssertNewScopeAsync(true);

    // Invalid retained old-schema links must refuse upgrade atomically, never repair history.
    await migrator.MigrateAsync(baseline);
    await using (var connection = new NpgsqlConnection(pg.ConnectionString))
    {
      await connection.OpenAsync();
      foreach (var (table, column, source, parent) in new[]
      {
        ("partner_completion_clearances", "summary_review_memorandum_id", own.Clearance, foreign.Srm),
        ("audit_opinion_decisions", "partner_clearance_id", own.Opinion, foreign.Clearance)
      })
      {
        await using var command = new NpgsqlCommand($"""
          INSERT INTO {table}
          SELECT (jsonb_populate_record(NULL::{table}, to_jsonb(r) || jsonb_build_object(
            'id', @id, '{column}', @parent))).* FROM {table} r WHERE r.id=@source;
          """, connection);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("parent", parent);
        command.Parameters.AddWithValue("source", source);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
      }
    }
    var invalidRetained = await SnapshotAsync();
    var refused = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(current));
    Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, refused.SqlState);
    Assert.Equal("fk_audit_opinion_clearance_scope", refused.ConstraintName);
    Assert.Equal(invalidRetained, await SnapshotAsync());
    Assert.Equal(oldCatalog, await CatalogAsync(false));
    Assert.Equal(applied[..^1], (await migrationDb.Database.GetAppliedMigrationsAsync()).ToArray());
    await AssertNewScopeAsync(false);
  }

  [Fact]
  public async Task CompletionProjectsExactRepresentationClearanceAndOpinionDecisionIdentities()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var srmId = await PartnerClearCurrentSummaryAsync(pg, w);
    await using var db = new AuditSphereDbContext(pg.Options);
    var partner = w.A("partner", "Partner");
    var representation = new WrittenRepresentation
    {
      Id = Guid.NewGuid(), FirmId = w.FirmId, ClientId = w.ClientId, EngagementId = w.EngagementId,
      Code = "REP-COMPLETION", Title = "Management responsibilities", Narrative = "Synthetic representation evidence.",
      Obtained = true, ObtainedAt = DateTimeOffset.UtcNow, SignatoryName = "Synthetic finance director"
    };
    db.WrittenRepresentations.Add(representation);
    await db.SaveChangesAsync();

    Assert.Null(await AuditDeliverableService.CurrentOpinionAsync(db, partner, w.EngagementId));
    var workspace = await EngagementCompletionWorkspaceQuery.GetAsync(db, partner, w.EngagementId, DateTimeOffset.UtcNow);
    Assert.True(workspace.Succeeded, workspace.Message);
    var projectedClearance = Assert.IsType<CompletionClearance>(workspace.Value!.Clearance);
    var storedClearance = await db.PartnerCompletionClearances.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId);
    Assert.Equal(storedClearance.Id, projectedClearance.Id);
    Assert.Equal(srmId, projectedClearance.SummaryReviewMemorandumId);
    Assert.Equal(storedClearance.PartnerUserId, projectedClearance.PartnerUserId);
    Assert.Equal(storedClearance.ClearedAt, projectedClearance.ClearedAt);
    var projectedRepresentation = Assert.Single(workspace.Value.Representations);
    var persistedRepresentation = await db.WrittenRepresentations.AsNoTracking()
      .Where(x => x.Id == representation.Id)
      .Select(x => new { x.Id, x.SignatoryName, x.ObtainedAt })
      .SingleAsync();
    Assert.Equal((representation.Id, representation.SignatoryName, persistedRepresentation.ObtainedAt),
      (projectedRepresentation.Id, projectedRepresentation.SignatoryName, projectedRepresentation.ObtainedAt));
    var lifecycle = await EngagementLifecycleQuery.GetAsync(db, partner, w.EngagementId);

    Assert.True(lifecycle.Succeeded, lifecycle.Message);
    Assert.Equal(CanonicalEngagementStages.PartnerApproval, lifecycle.Value!.Summary.CanonicalStage);
    Assert.Equal(8, lifecycle.Value.Summary.StageIndex);
    Assert.Contains("Partner audit opinion decision pending", lifecycle.Value.Summary.BlockedReasons);
    var opinionBlocker = Assert.Single(lifecycle.Value.Summary.BlockerDetails!);
    Assert.Equal(0, opinionBlocker.BlockerIndex);
    Assert.Equal("PARTNER_AUDIT_OPINION_REQUIRED", opinionBlocker.Code);
    Assert.Equal("Partner audit opinion decision pending", opinionBlocker.Cause);
    Assert.Equal("Engagement Partner", opinionBlocker.ResponsibleRole);
    Assert.False(string.IsNullOrWhiteSpace(opinionBlocker.Guidance));
    Assert.DoesNotContain(lifecycle.Value.Summary.BlockedReasons,
      reason => reason.StartsWith("Partner clearance of a current Summary Review Memorandum is pending.", StringComparison.Ordinal));

    var decided = await AuditDeliverableService.DecideOpinionAsync(db, partner, w.EngagementId,
      AuditOpinionTypes.Unmodified, null, null);
    Assert.True(decided.Succeeded, decided.Message);
    var storedOpinion = await db.AuditOpinionDecisions.AsNoTracking().SingleAsync(x => x.Id == decided.Value);
    var afterOpinion = await EngagementCompletionWorkspaceQuery.GetAsync(db, partner, w.EngagementId, DateTimeOffset.UtcNow);
    Assert.True(afterOpinion.Succeeded, afterOpinion.Message);
    var projectedOpinion = Assert.IsType<CompletionOpinion>(afterOpinion.Value!.Opinion);
    Assert.Equal((storedOpinion.Id, storedOpinion.PartnerClearanceId, storedOpinion.DecidedByUserId, storedOpinion.DecidedAt),
      (projectedOpinion.Id, projectedOpinion.PartnerClearanceId, projectedOpinion.DecidedByUserId, projectedOpinion.DecidedAt));
  }

  [Fact]
  public async Task PartnerSigning_AppliesTheFirmCertificate_AndFailsClosedWithoutAUsableOne()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var iar = await ReportReadyForSigningAsync(pg, w);
    var partner = w.A("partner", "Partner");
    var manager = w.A("manager", "Manager");
    await using var db = new AuditSphereDbContext(pg.Options);
    var now = DateTimeOffset.UtcNow;

    // Required but absent, and configured but expired: both block, and neither falls back to the image alone.
    Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar, default,
      new ReportCertificateSigningTests.FixedSource(null, required: true))).ErrorCode);
    Assert.Equal(ErrorCodes.GateBlocked, (await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar, default,
      new ReportCertificateSigningTests.FixedSource(() => ReportCertificateSigningTests.TestCertificate(notBefore: now.AddYears(-2), notAfter: now.AddDays(-1)), required: false))).ErrorCode);
    Assert.Empty(await db.SignatureApplications.AsNoTracking().Where(x => x.SourceDeliverableId == iar).ToListAsync());
    Assert.Empty(await db.EngagementFileFreezes.AsNoTracking().Where(x => x.EngagementId == w.EngagementId).ToListAsync());

    // With the firm certificate the Partner's signing produces a certificate-signed PDF and records which certificate signed.
    using var firmCertificate = ReportCertificateSigningTests.TestCertificate();
    var pfx = firmCertificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12);
    var source = new ReportCertificateSigningTests.FixedSource(
      () => System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(pfx, null), required: true);
    var thumbprint = ReportCertificateSigning.ThumbprintSha256(firmCertificate);
    var signed = await AuditDeliverableService.SignIndependentReportAsync(db, partner, iar, default, source);
    Assert.True(signed.Succeeded, signed.Message);
    var document = await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == signed.Value);
    var application = await db.SignatureApplications.AsNoTracking().SingleAsync(x => x.SignedDeliverableId == signed.Value);
    Assert.Equal((ReportSignatureKinds.Certificate, thumbprint, "AUDIT-SIGNED-PDF-v2-CERT"),
      (application.SignatureKind, application.CertificateThumbprintSha256, document.TemplateVersion));
    Assert.Equal(firmCertificate.Subject, application.CertificateSubject);
    Assert.Equal(Hashing.Sha256Hex(document.Content), document.ContentSha256);
    Assert.Equal((ReportSignatureStates.Valid, thumbprint), (ReportSignatureVerifier.Verify(document.Content).State, ReportSignatureVerifier.Verify(document.Content).ThumbprintSha256));
    // The signature image and seal remain the visible appearance of the certificate-signed report.
    using (var pdf = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(document.Content), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import))
      Assert.Contains(pdf.Internals.GetAllObjects(), x => x is PdfSharp.Pdf.PdfDictionary d && d.Elements.GetName("/Subtype") == "/Image");

    // Staff on the engagement can re-check the stored report; a copy changed after signing no longer verifies.
    var check = await AuditDeliverableService.VerifyReportSignatureAsync(db, manager, signed.Value);
    Assert.True(check.Succeeded, check.Message);
    Assert.Equal((ReportSignatureKinds.Certificate, ReportSignatureStates.Valid, thumbprint), (check.Value!.SignatureKind, check.Value.State, check.Value.ThumbprintSha256));
    var changed = (byte[])document.Content.Clone();
    changed[Array.IndexOf(changed, (byte)'%', 20) + 1] ^= 0x01;
    Assert.Equal(ReportSignatureStates.Altered, ReportSignatureVerifier.Verify(changed).State);
    Assert.Equal(ErrorCodes.ScopeDenied, (await AuditDeliverableService.VerifyReportSignatureAsync(db, manager, iar)).ErrorCode); // the unsigned source is not a signed report
    var listed = (await AuditDeliverableService.ListAsync(db, manager, w.EngagementId)).Single(x => x.Id == signed.Value);
    Assert.Equal((ReportSignatureKinds.Certificate, firmCertificate.Subject), (listed.SignatureKind, listed.CertificateSubject));

    // The evidence is append-only and a certificate signature can never be recorded without its certificate.
    await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
      $"UPDATE signature_applications SET certificate_thumbprint_sha256 = NULL, signature_kind = 'VISUAL' WHERE id = {application.Id}"));
    await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
      INSERT INTO signature_applications (id, firm_id, engagement_id, specimen_id, source_deliverable_id, signed_deliverable_id, signed_by_user_id, signed_at, signature_kind)
      VALUES ({Guid.NewGuid()}, {application.FirmId}, {application.EngagementId}, {application.SpecimenId}, {Guid.NewGuid()}, {Guid.NewGuid()}, {application.SignedByUserId}, now(), 'CERTIFICATE')
      """));
  }

  [Fact]
  public async Task FileFreezesSixtyDaysAfterSigning_RefusesWrites_AmendsWithApproval_AndTracesActivity()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var signedId = await SignedReportAsync(pg, w);
    var partner = w.A("partner", "Partner");
    var manager = w.A("manager", "Manager");
    DateTimeOffset signedAt, dueAt;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var freeze = await db.EngagementFileFreezes.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId);
      signedAt = (await db.AuditDeliverables.AsNoTracking().SingleAsync(x => x.Id == signedId)).CreatedAt;
      Assert.Equal((FileFreezeStates.Scheduled, signedId), (freeze.State, freeze.ReportDeliverableId));
      dueAt = freeze.DueAt;
      Assert.True(Math.Abs((dueAt - signedAt.AddDays(60)).TotalMilliseconds) < 1);
    }

    // The worker freezes only once the 60 days have elapsed on its clock.
    var clock = new FixedClock(dueAt.AddDays(-1));
    var factory = new OperationContextFactory(new PbcSeed.OptionsDbContextFactory(pg.Options));
    var store = new PostgresOperationStore(factory);
    var handler = new FileFreezeHandler(clock);
    var options = new WorkerOptions(w.FirmId, "Test");
    var worker = new AuditSphereOps.Worker.Worker(new OperationDispatcher(store, new DurableOperationRegistry([handler], options), options),
      [new FileFreezeDiscovery(factory, store, handler, options, clock)], NullLogger<AuditSphereOps.Worker.Worker>.Instance);
    Assert.False(await worker.ProcessNextAsync());
    clock.Now = dueAt;
    Assert.True(await worker.ProcessNextAsync());
    Assert.False(await worker.ProcessNextAsync()); // idempotent: nothing more to do
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var freeze = await db.EngagementFileFreezes.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId);
      Assert.Equal((FileFreezeStates.Frozen, ExternalReadOnlyStates.BlockedExternal), (freeze.State, freeze.ExternalReadOnly));
      Assert.True((await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == w.EngagementId)).ProfessionalWorkBlocked);
      Assert.Equal(ErrorCodes.ProtectedState, (await AuditDeliverableService.GenerateReportAsync(db, manager, w.EngagementId, DeliverableKinds.ManagementLetter)).ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await EngagementActivityQuery.LockAsync(db, w.A("senior", "Senior"), w.EngagementId, "WP-A1")).ErrorCode);
      Assert.Equal(2, await db.FrozenAccessAttempts.CountAsync(x => x.EngagementId == w.EngagementId));
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE engagement_file_freezes SET state = 'AMENDMENT_OPEN' WHERE id = {freeze.Id}"));
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
        $"UPDATE engagement_file_freezes SET report_deliverable_id = {Guid.NewGuid()} WHERE id = {freeze.Id}"));
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
        $"DELETE FROM engagement_file_freezes WHERE id = {freeze.Id}"));
    }

    // Supplementary-record request: a different Partner approves it, while the original archive remains terminal.
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      Assert.Equal(ErrorCodes.AuditPlanning.Invalid, (await FileFreezeService.RequestAmendmentAsync(db, manager, w.EngagementId, " ")).ErrorCode);
      var amendment = (await FileFreezeService.RequestAmendmentAsync(db, partner, w.EngagementId, "Subsequent-event disclosure must be added to the file.")).Value;
      Assert.Equal(ErrorCodes.ScopeDenied, (await FileFreezeService.ApproveAmendmentAsync(db, partner, amendment)).ErrorCode);
      Assert.Equal(ErrorCodes.ScopeDenied, (await FileFreezeService.ApproveAmendmentAsync(db, manager, amendment)).ErrorCode);
      Assert.True((await FileFreezeService.ApproveAmendmentAsync(db, w.A("partner2", "Partner"), amendment)).Succeeded);
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
        $"UPDATE file_freeze_amendments SET reason = 'tampered' WHERE id = {amendment}"));
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
        $"DELETE FROM file_freeze_amendments WHERE id = {amendment}"));
      Assert.Equal(FileFreezeStates.Frozen,
        (await db.EngagementFileFreezes.AsNoTracking().SingleAsync(x => x.EngagementId == w.EngagementId)).State);
      Assert.True((await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == w.EngagementId)).ProfessionalWorkBlocked);
      Assert.Equal(ErrorCodes.ProtectedState,
        (await FileFreezeService.RequireWritableAsync(db, manager, w.EngagementId, "append supplementary evidence")).ErrorCode);
      // An approved supplementary-record request never grants write access to the original archive.
      var senior = w.A("senior", "Senior");
      Assert.Equal(ErrorCodes.ProtectedState,
        (await EngagementActivityQuery.LockAsync(db, senior, w.EngagementId, "WP-A1")).ErrorCode);
      Assert.Equal(ErrorCodes.ProtectedState, (await EngagementActivityQuery.LockAsync(db, w.A("associate", "Staff"), w.EngagementId, "WP-A1")).ErrorCode);
      Assert.True((await FileFreezeService.CloseAmendmentAsync(db, manager, amendment)).Succeeded);
      await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
        $"UPDATE file_freeze_amendments SET closed_at = NULL, closed_by_user_id = NULL WHERE id = {amendment}"));
      Assert.True((await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == w.EngagementId)).ProfessionalWorkBlocked);
      var view = (await FileFreezeService.GetAsync(db, manager, w.EngagementId, clock.Now))!;
      Assert.Equal((FileFreezeStates.Frozen, 1), (view.State, view.Amendments.Count));

      // One attributable trail with edits, comments, sign-offs, the freeze and refused writes.
      var trail = (await EngagementActivityQuery.GetAsync(db, manager, w.EngagementId)).Value!;
      foreach (var kind in new[] { ActivityKinds.Edit, ActivityKinds.SignOff, ActivityKinds.Freeze, ActivityKinds.Denied })
        Assert.Contains(trail, x => x.Kind == kind);
      var scheduledFreeze = Assert.Single(trail, x => x.Kind == ActivityKinds.Freeze && x.EntityId == view.FreezeId);
      Assert.Equal((view.FrozenAt!.Value, "System (scheduled)", "Audit file frozen"),
        (scheduledFreeze.At, scheduledFreeze.Actor, scheduledFreeze.Description));
      Assert.Contains(trail, x => x.Kind == ActivityKinds.SignOff && x.Description.Contains("signed") && x.Actor == "partner");
      Assert.Contains(trail, x => x.Kind == ActivityKinds.Denied && x.Actor == "manager");
      Assert.Equal(ErrorCodes.ScopeDenied, (await EngagementActivityQuery.GetAsync(db, w.A("associate", "Staff"), w.EngagementId)).ErrorCode);
    }
  }

  private static string DocumentText(byte[] docx)
  {
    using var zip = new ZipArchive(new MemoryStream(docx));
    using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
    return System.Text.RegularExpressions.Regex.Replace(reader.ReadToEnd(), "<[^>]+>", "");
  }

  private sealed class HoldingLetterProbeMailSender : AuditSphereOps.Application.Documents.IPbcMailSender
  {
    public List<AuditSphereOps.Application.Documents.PbcMailPlan> Plans { get; } = [];
    public Task SendAsync(AuditSphereOps.Application.Documents.PbcMailPlan plan, CancellationToken ct)
    {
      Plans.Add(plan);
      return Task.CompletedTask;
    }
  }

  [Fact]
  public async Task ConfirmationCriticalityRejectsCrossFirmCaseScope()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var w = await SeedAsync(pg);
    var (foreignFirmId, _, _) = await pg.SeedScopeAsync();
    var manager = w.A("manager", "Manager");
    var now = DateTimeOffset.UtcNow;
    var caseId = Guid.NewGuid();
    await using var db = new AuditSphereDbContext(pg.Options);
    db.AuditConfirmationCases.Add(new AuditConfirmationCase
    {
      Id = caseId, FirmId = w.FirmId, ClientId = w.ClientId, EngagementId = w.EngagementId,
      AreaCode = "BANK", SourceRecordId = "BANK-CRITICALITY-SCOPE", BookedAmount = 100m,
      Currency = "QAR", ConfirmationDate = new DateOnly(2026, 12, 31), Respondent = "Test bank",
      ContactValidationSource = "Independently verified channel", CreatedByUserId = w.U["senior"].Id,
      CreatedAt = now
    });
    await db.SaveChangesAsync();
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(
      db, manager, caseId, true, "Approved critical confirmation")).Succeeded);

    var foreignActor = NewUser(foreignFirmId, "foreign-criticality-actor");
    db.Users.Add(foreignActor);
    await db.SaveChangesAsync();
    db.ConfirmationCriticalities.Add(new ConfirmationCriticality
    {
      Id = Guid.NewGuid(), FirmId = foreignFirmId, ConfirmationCaseId = caseId, Critical = false,
      Rationale = "Cross-firm row must not replace the case decision", SetByUserId = foreignActor.Id,
      SetAt = now.AddMinutes(1)
    });

    var refusal = await Record.ExceptionAsync(() => db.SaveChangesAsync());
    if (refusal is null)
    {
      var dashboard = await AuditDeliverableService.ConfirmationDashboardAsync(db, manager, w.EngagementId);
      Assert.True(dashboard.Succeeded);
      Assert.True(dashboard.Value!.Single(x => x.CaseId == caseId).Critical,
        "a cross-firm criticality row replaced the target firm's critical hold");
      Assert.Fail("PostgreSQL accepted a criticality row whose firm does not own its confirmation case.");
    }

    var postgres = Assert.IsType<PostgresException>(refusal.GetBaseException());
    Assert.Equal("23503", postgres.SqlState);
    db.ChangeTracker.Clear();
    var current = await AuditDeliverableService.ConfirmationDashboardAsync(db, manager, w.EngagementId);
    Assert.True(current.Succeeded);
    Assert.True(current.Value!.Single(x => x.CaseId == caseId).Critical);
  }

  [Fact]
  public async Task ConfirmationCriticalityFirmScopeMigrationRefusesInvalidHistoryAndPreservesPriorCatalog()
  {
    const string priorMigration = "20261101074826_PbcRequestDelegationScope";
    const string scopeMigration = "20261101235427_ConfirmationCriticalityFirmScope";
    await using var pg = await PgTestSchema.CreateAsync();
    await using (var migrationDb = new AuditSphereDbContext(pg.Options))
      await migrationDb.GetService<IMigrator>().MigrateAsync(priorMigration);

    var w = await SeedHistoricalScopeSpecimenAsync(pg);
    var (foreignFirmId, _, _) = await pg.SeedScopeAsync();
    var manager = w.A("manager", "Manager");
    var caseId = Guid.NewGuid();
    var now = DateTimeOffset.UtcNow;
    await using var db = new AuditSphereDbContext(pg.Options);
    db.AuditConfirmationCases.Add(new AuditConfirmationCase
    {
      Id = caseId, FirmId = w.FirmId, ClientId = w.ClientId, EngagementId = w.EngagementId,
      AreaCode = "BANK", SourceRecordId = "BANK-CRITICALITY-UPGRADE", BookedAmount = 100m,
      Currency = "QAR", ConfirmationDate = new DateOnly(2026, 12, 31), Respondent = "Test bank",
      ContactValidationSource = "Independently verified channel", CreatedByUserId = w.U["senior"].Id,
      CreatedAt = now
    });
    await db.SaveChangesAsync();
    Assert.True((await AuditDeliverableService.SetConfirmationCriticalityAsync(
      db, manager, caseId, true, "Approved critical confirmation")).Succeeded);

    async Task<string[]> ConstraintCatalog() => await db.Database.SqlQuery<string>($"""
      SELECT conname || ':' || pg_get_constraintdef(oid) AS "Value"
      FROM pg_constraint
      WHERE conrelid = 'confirmation_criticalities'::regclass AND contype = 'f'
      ORDER BY conname
      """).ToArrayAsync();
    async Task<string[]> IndexCatalog() => await db.Database.SqlQuery<string>($"""
      SELECT indexname || ':' || indexdef AS "Value"
      FROM pg_indexes
      WHERE schemaname = current_schema() AND tablename = 'confirmation_criticalities'
      ORDER BY indexname
      """).ToArrayAsync();
    async Task<string[]> RetainedRows() => await db.Database.SqlQuery<string>($"""
      SELECT to_jsonb(row_data)::text AS "Value"
      FROM (
        SELECT id, firm_id, confirmation_case_id, critical, rationale, set_by_user_id, set_at
        FROM confirmation_criticalities ORDER BY id
      ) AS row_data
      ORDER BY id
      """).ToArrayAsync();

    var priorConstraints = await ConstraintCatalog();
    var priorIndexes = await IndexCatalog();
    var priorRows = await RetainedRows();
    Assert.Single(priorRows);

    await db.GetService<IMigrator>().MigrateAsync(scopeMigration);
    var upgradedConstraints = await ConstraintCatalog();
    Assert.Equal(priorConstraints.Length + 1, upgradedConstraints.Length);
    Assert.Contains(upgradedConstraints, x => x.StartsWith("fk_confirmation_criticality_case_scope:"));
    Assert.Equal(priorIndexes, await IndexCatalog());
    Assert.Equal(priorRows, await RetainedRows());

    await db.GetService<IMigrator>().MigrateAsync(priorMigration);
    Assert.Equal(priorConstraints, await ConstraintCatalog());
    Assert.Equal(priorIndexes, await IndexCatalog());
    Assert.Equal(priorRows, await RetainedRows());

    var foreignActor = NewUser(foreignFirmId, "foreign-criticality-upgrade-actor");
    db.Users.Add(foreignActor);
    await db.SaveChangesAsync();
    db.ConfirmationCriticalities.Add(new ConfirmationCriticality
    {
      Id = Guid.NewGuid(), FirmId = foreignFirmId, ConfirmationCaseId = caseId, Critical = false,
      Rationale = "Retained invalid cross-firm link", SetByUserId = foreignActor.Id,
      SetAt = DateTimeOffset.UtcNow.AddMinutes(1)
    });
    await db.SaveChangesAsync();
    var refusalRows = await RetainedRows();
    Assert.Equal(2, refusalRows.Length);

    var refusal = await Record.ExceptionAsync(() => db.GetService<IMigrator>().MigrateAsync(scopeMigration));
    var postgres = Assert.IsType<PostgresException>(refusal?.GetBaseException());
    Assert.Equal("23503", postgres.SqlState);
    Assert.Equal(priorConstraints, await ConstraintCatalog());
    Assert.Equal(priorIndexes, await IndexCatalog());
    Assert.Equal(refusalRows, await RetainedRows());
    Assert.DoesNotContain(scopeMigration, await db.Database.GetAppliedMigrationsAsync());
  }

  /// <summary>A small, valid grayscale PNG.</summary>
  public static byte[] Png(int width, int height)
  {
    static byte[] Chunk(string type, byte[] data)
    {
      var typeBytes = Encoding.ASCII.GetBytes(type);
      var crc = Crc32([.. typeBytes, .. data]);
      return [.. BigEndian(data.Length), .. typeBytes, .. data, .. BigEndian((int)crc)];
    }
    static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    static uint Crc32(byte[] bytes)
    {
      var crc = 0xFFFFFFFFu;
      foreach (var b in bytes) { crc ^= b; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1; }
      return ~crc;
    }
    byte[] header = [.. BigEndian(width), .. BigEndian(height), 8, 0, 0, 0, 0];
    var raw = new MemoryStream();
    for (var y = 0; y < height; y++) { raw.WriteByte(0); for (var x = 0; x < width; x++) raw.WriteByte((byte)(x == y ? 0 : 255)); }
    var compressed = new MemoryStream();
    using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw.ToArray());
    return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Chunk("IHDR", header), .. Chunk("IDAT", compressed.ToArray()), .. Chunk("IEND", [])];
  }
}
