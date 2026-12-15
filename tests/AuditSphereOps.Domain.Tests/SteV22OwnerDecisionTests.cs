using System.Text.Json;
using AuditSphereOps.Domain.Acceptance;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Audit;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuditSphereOps.Domain.Tests;

/// <summary>
/// ADR-0017: the STE v2.2 decisions the owner delegated. These cover the parts that do not sit in an existing fixture: the
/// continuance-question data migration against a database that already holds the bank, the pure band rule, the working week, and the
/// move of stored allocation weeks from a Monday to a Sunday start.
/// </summary>
public sealed class SteV22OwnerDecisionTests
{
  private const string MigrationBeforeDecisions = "20261012080058_WorkflowChangesRequiredQueue";
  private const string MigrationBeforeSundayWeek = "20261012095835_SteV22OwnerDecisions";

  private sealed record LegacyQuestion(Guid Id, Guid TemplateId, string QuestionCode, string Section,
    string PromptText, string Category, string AnswerType, bool RequiresEvidence, int SortOrder,
    string? AdverseAnswer, bool EscalatesOnChange);

  private sealed record LegacyBankState(string RvVersion, IReadOnlyList<LegacyQuestion> Questions);

  private static async Task<LegacyBankState> ReadLegacyBankStateAsync(ITestPostgresDatabase pg)
  {
    await using var connection = new NpgsqlConnection(pg.ConnectionString);
    await connection.OpenAsync();
    await using var versionCommand = new NpgsqlCommand(
      "SELECT version FROM questionnaire_templates WHERE id = @id", connection);
    versionCommand.Parameters.AddWithValue("id", QuestionnaireSeed.RvTemplateId);
    var version = (string)(await versionCommand.ExecuteScalarAsync())!;
    await using var command = new NpgsqlCommand("""
      SELECT id, template_id, question_code, section, prompt_text, category, answer_type,
             requires_evidence, sort_order, adverse_answer, escalates_on_change
      FROM question_definitions ORDER BY template_id, question_code
      """, connection);
    await using var reader = await command.ExecuteReaderAsync();
    var questions = new List<LegacyQuestion>();
    while (await reader.ReadAsync())
      questions.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetBoolean(7),
        reader.GetInt32(8), reader.IsDBNull(9) ? null : reader.GetString(9), reader.GetBoolean(10)));
    return new(version, questions);
  }

  [Fact]
  [Trait("Profile", "Database")]
  public async Task ContinuanceMigration_AddsTheTrackBQuestionsToADatabaseThatAlreadyHoldsTheBank()
  {
    // Seed on the current model, then move the disposable DB back to the historical boundary. Historical
    // schemas intentionally lack the current policy columns, so inspect that interval through its old columns.
    await using var pg = await PgTestSchema.CreateAsync();
    var templateId = QuestionnaireSeed.RvTemplateId;
    List<QuestionDefinition> canonical;
    await using (var seed = new AuditSphereDbContext(pg.Options))
    {
      await QuestionnaireSeed.SeedTemplatesAndDefinitionsAsync(seed);
      await seed.SaveChangesAsync();
      canonical = await seed.QuestionDefinitions.AsNoTracking().OrderBy(x => x.QuestionCode).ToListAsync();
      Assert.Equal(62, canonical.Count(x => x.TemplateId == QuestionnaireSeed.CeTemplateId));
      Assert.Equal(32, canonical.Count(x => x.TemplateId == templateId));
      Assert.Equal(40, canonical.Single(x => x.QuestionCode == "RV-030").SortOrder);
    }
    await using (var migrator = new AuditSphereDbContext(pg.Options))
      await migrator.GetService<IMigrator>().MigrateAsync(MigrationBeforeDecisions);

    var baseline = await ReadLegacyBankStateAsync(pg);
    Assert.Equal("1.0", baseline.RvVersion);
    Assert.Equal(62, baseline.Questions.Count(x => x.TemplateId == QuestionnaireSeed.CeTemplateId));
    Assert.Equal(30, baseline.Questions.Count(x => x.TemplateId == templateId));
    Assert.DoesNotContain(baseline.Questions, x => x.QuestionCode is "RV-031" or "RV-032");
    Assert.Equal(30, Assert.Single(baseline.Questions, x => x.QuestionCode == "RV-030").SortOrder);

    await using (var up = new AuditSphereDbContext(pg.Options))
      await up.GetService<IMigrator>().MigrateAsync(MigrationBeforeSundayWeek);
    var migrated = await ReadLegacyBankStateAsync(pg);
    Assert.Equal("1.1", migrated.RvVersion);
    Assert.Equal(62, migrated.Questions.Count(x => x.TemplateId == QuestionnaireSeed.CeTemplateId));
    Assert.Equal(32, migrated.Questions.Count(x => x.TemplateId == templateId));
    var expectedPrior = baseline.Questions.Where(x => x.TemplateId == templateId &&
        x.QuestionCode is not ("RV-031" or "RV-032"))
      .Select(x => x.QuestionCode == "RV-030" ? x with { SortOrder = 40 } : x).OrderBy(x => x.QuestionCode);
    Assert.Equal(expectedPrior, migrated.Questions.Where(x => x.TemplateId == templateId &&
      x.QuestionCode is not ("RV-031" or "RV-032")).OrderBy(x => x.QuestionCode));
    Assert.Equal(("Any legal notice, claim or demand received since the last acceptance?", true, "YES", true, 31),
      (migrated.Questions.Single(x => x.QuestionCode == "RV-031").PromptText,
       migrated.Questions.Single(x => x.QuestionCode == "RV-031").RequiresEvidence,
       migrated.Questions.Single(x => x.QuestionCode == "RV-031").AdverseAnswer,
       migrated.Questions.Single(x => x.QuestionCode == "RV-031").EscalatesOnChange,
       migrated.Questions.Single(x => x.QuestionCode == "RV-031").SortOrder));
    Assert.Equal(("Are all prior-year professional fees settled?", true, "NO", false, 32),
      (migrated.Questions.Single(x => x.QuestionCode == "RV-032").PromptText,
       migrated.Questions.Single(x => x.QuestionCode == "RV-032").RequiresEvidence,
       migrated.Questions.Single(x => x.QuestionCode == "RV-032").AdverseAnswer,
       migrated.Questions.Single(x => x.QuestionCode == "RV-032").EscalatesOnChange,
       migrated.Questions.Single(x => x.QuestionCode == "RV-032").SortOrder));

    await using (var current = new AuditSphereDbContext(pg.Options))
      await current.Database.MigrateAsync();

    await using var db = new AuditSphereDbContext(pg.Options);
    var all = await db.QuestionDefinitions.AsNoTracking().OrderBy(x => x.QuestionCode).ToListAsync();
    Assert.Equal(62, all.Count(x => x.TemplateId == QuestionnaireSeed.CeTemplateId));
    foreach (var original in canonical.Where(x => x.QuestionCode is not ("RV-031" or "RV-032")))
    {
      if (original.QuestionCode == "RV-030") original.SortOrder = 40;
      Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(all.Single(x => x.Id == original.Id)));
    }
    var questions = all.Where(x => x.TemplateId == templateId).OrderBy(x => x.SortOrder).ToList();
    Assert.Equal(32, questions.Count);
    Assert.Equal(["RV-031", "RV-032", "RV-030"], questions
      .Where(x => x.QuestionCode is "RV-031" or "RV-032" or "RV-030").Select(x => x.QuestionCode));
    var legalNotice = questions.Single(x => x.QuestionCode == "RV-031");
    Assert.Equal((false, "YES", true), (legalNotice.RequiresEvidence, legalNotice.AdverseAnswer, legalNotice.EscalatesOnChange));
    var feesSettled = questions.Single(x => x.QuestionCode == "RV-032");
    Assert.Equal((false, "NO", false), (feesSettled.RequiresEvidence, feesSettled.AdverseAnswer, feesSettled.EscalatesOnChange));
    // The source-policy migration records these two questions as optional attachments in the current model.
    Assert.Equal(QuestionnaireSeed.RvQuestions.Single(x => x.QuestionCode == "RV-031").PromptText, legalNotice.PromptText);
    Assert.Equal(QuestionnaireSeed.RvQuestions.Single(x => x.QuestionCode == "RV-032").PromptText, feesSettled.PromptText);
  }

  [Fact]
  [Trait("Profile", "Database")]
  public async Task ContinuanceMigration_InsertsNothingWhenTheBankWasNeverLoaded()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    await using var db = new AuditSphereDbContext(pg.Options);

    await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeDecisions);
    // Migration rollback intentionally retains the catalogue. Remove only this disposable test DB's
    // fixture bank to model a historical tenant that had not loaded it.
    await db.QuestionDefinitions.ExecuteDeleteAsync();
    await db.QuestionnaireTemplates.ExecuteDeleteAsync();
    await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeSundayWeek);

    // Stop at the migration under test. A later migration intentionally provisions the approved banks.
    // This historical migration must leave a database with no loaded bank untouched.
    Assert.Empty(await db.QuestionnaireTemplates.AsNoTracking().ToListAsync());
    // The test intentionally stops at a historical schema that predates answer_risk_treatment.
    // Project only the historical key column; current entity materialization selects newer columns.
    Assert.Empty(await db.QuestionDefinitions.AsNoTracking().Select(x => x.Id).ToListAsync());
  }

  [Fact]
  public void RecordedCriticalEstimateBandsRedAndLeavesEveryOtherAssessmentUnchanged()
  {
    Assert.Equal(RiskBands.Green, RiskBandRules.Band(1, 1, significant: false, fraudRisk: false));
    Assert.Equal(RiskBands.Amber, RiskBandRules.Band(3, 1, significant: false, fraudRisk: false));
    Assert.Equal(RiskBands.Red, RiskBandRules.Band(1, 1, significant: false, fraudRisk: false, criticalEstimate: true));
    // The rule version is deliberately unchanged, so results captured under it are not marked stale.
    Assert.Equal("STE-RISK-BAND-2026.1", RiskBandRules.RuleVersion);
  }

  [Fact]
  public void FirmWorkingWeekIsSundayToThursday()
  {
    // 2026-10-11 is a Sunday.
    var sunday = new DateOnly(2026, 10, 11);
    Assert.Equal(DayOfWeek.Sunday, sunday.DayOfWeek);
    Assert.True(ResourceGridCalculator.IsWorkingDay(sunday));
    Assert.True(ResourceGridCalculator.IsWorkingDay(sunday.AddDays(4)));   // Thursday
    Assert.False(ResourceGridCalculator.IsWorkingDay(sunday.AddDays(5)));  // Friday
    Assert.False(ResourceGridCalculator.IsWorkingDay(sunday.AddDays(6)));  // Saturday
  }

  [Fact]
  public void FirmWeekStartsOnSunday()
  {
    var sunday = new DateOnly(2026, 10, 11);
    // Every day from Sunday to Saturday belongs to the week that opened on that Sunday; the next Sunday opens the next week.
    for (var offset = 0; offset < 7; offset++)
      Assert.Equal(sunday, ResourceGridCalculator.WeekStart(sunday.AddDays(offset)));
    Assert.Equal(sunday.AddDays(7), ResourceGridCalculator.WeekStart(sunday.AddDays(7)));
    Assert.Equal(sunday.AddDays(-7), ResourceGridCalculator.WeekStart(sunday.AddDays(-1)));
  }

  [Fact]
  public void CapacityDeductsLeaveOnASundayButNotOnTheWeekend()
  {
    var sunday = new DateOnly(2026, 10, 11);
    var friday = sunday.AddDays(5);
    static StaffAvailability Leave(DateOnly day) => new() { StartDate = day, EndDate = day, MinutesPerDay = 480, Kind = StaffAvailabilityKinds.Leave };

    var weekendLeave = ResourceGridCalculator.Build(2400, [Leave(friday)], [], [], sunday, 1).Single();
    Assert.Equal((sunday, 2400, 0), (weekendLeave.WeekStart, weekendLeave.CapacityMinutes, weekendLeave.UnavailableMinutes));

    var workingDayLeave = ResourceGridCalculator.Build(2400, [Leave(sunday)], [], [], sunday, 1).Single();
    Assert.Equal((1920, 480), (workingDayLeave.CapacityMinutes, workingDayLeave.UnavailableMinutes));

    // The five working days share one bucket: leave across Sunday to Thursday removes the whole week, not parts of two weeks.
    var wholeWeek = new StaffAvailability { StartDate = sunday, EndDate = sunday.AddDays(4), MinutesPerDay = 480, Kind = StaffAvailabilityKinds.Leave };
    var cells = ResourceGridCalculator.Build(2400, [wholeWeek], [], [], sunday, 2);
    Assert.Equal((0, 2400), (cells[0].CapacityMinutes, cells[0].UnavailableMinutes));
    Assert.Equal((2400, 0), (cells[1].CapacityMinutes, cells[1].UnavailableMinutes));
    // 2,401 minutes must not lose its remainder or retain phantom capacity after a full week of leave.
    Assert.Equal(481, ResourceGridCalculator.DailyCapacityMinutes(2401, DayOfWeek.Sunday));
    Assert.Equal(480, ResourceGridCalculator.DailyCapacityMinutes(2401, DayOfWeek.Thursday));
    Assert.Equal(2401, ResourceGridCalculator.FirmWorkingWeek.Sum(day => ResourceGridCalculator.DailyCapacityMinutes(2401, day)));
    var oddLeave = new StaffAvailability { StartDate = sunday, EndDate = sunday.AddDays(4), MinutesPerDay = 481, Kind = StaffAvailabilityKinds.Leave };
    var oddWeek = ResourceGridCalculator.Build(2401, [oddLeave], [], [], sunday, 1).Single();
    Assert.Equal((0, 2401), (oddWeek.CapacityMinutes, oddWeek.UnavailableMinutes));

  }

  [Fact]
  public void ResourceUtilizationKeepsPlannedBillableAndAllApprovedTimeSeparate()
  {
    var sunday = new DateOnly(2026, 10, 11);
    // UX-AC-25 is a calculator fixture, not authority to save a profile/allocation above
    // the existing 80-hour command limit. All approved time includes 20 non-billable hours.
    var cell = ResourceGridCalculator.Build(6000, [],
      [new StaffAllocation { WeekStart = sunday, PlannedMinutes = 6600 }],
      [(sunday, 4800), (sunday.AddDays(1), 1200)], sunday, 1,
      approvedBillableTime: [(sunday, 4800)]).Single();
    Assert.Equal((6000, 6600, 6000, 4800),
      (cell.CapacityMinutes, cell.PlannedMinutes, cell.ApprovedActualMinutes, cell.ApprovedBillableMinutes));
    Assert.Equal(110m, cell.PlannedUtilizationPercent);
    Assert.Equal(80m, cell.ActualUtilizationPercent);
    Assert.True(cell.OverAllocated);
  }

  [Fact]
  [Trait("Profile", "Database")]
  public async Task SundayWeekMigration_MovesStoredMondayAllocationsIntoTheWeekThatContainsThem()
  {
    await using var pg = await PgTestSchema.CreateAsync(MigrationBeforeSundayWeek);
    var scope = await PbcSeed.SeedAsync(pg);
    await using var db = new AuditSphereDbContext(pg.Options);
    // Keep real owner-scoped parents and foreign keys intact, so upgrading through every
    // later migration also validates the transformed legacy allocations.
    var firmId = scope.FirmId; var engagementId = scope.EngagementId; var userId = scope.Staff.Id;
    var first = Guid.NewGuid(); var second = Guid.NewGuid();
    foreach (var (id, monday, minutes) in new[] { (first, new DateOnly(2026, 10, 5), 1200), (second, new DateOnly(2026, 10, 12), 600) })
      await db.Database.ExecuteSqlAsync($"""
        INSERT INTO staff_allocations (id, firm_id, client_id, engagement_id, user_id, week_start, planned_minutes, updated_at, updated_by_user_id)
        VALUES ({id}, {firmId}, {scope.ClientId}, {engagementId}, {userId}, {monday}, {minutes}, statement_timestamp(), {userId})
        """);

    await db.Database.MigrateAsync();

    var stored = await db.StaffAllocations.AsNoTracking().OrderBy(x => x.WeekStart).ToListAsync();
    // Each Monday-start bucket becomes the Sunday-start week that contains that Monday, with its identity and minutes intact.
    Assert.Equal([(first, new DateOnly(2026, 10, 4), 1200), (second, new DateOnly(2026, 10, 11), 600)],
      stored.Select(x => (x.Id, x.WeekStart, x.PlannedMinutes)));
    Assert.All(stored, x => Assert.Equal(x.WeekStart, ResourceGridCalculator.WeekStart(x.WeekStart)));
    // After the change the database refuses a week that does not start on Sunday.
    var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlAsync($"""
      INSERT INTO staff_allocations (id, firm_id, client_id, engagement_id, user_id, week_start, planned_minutes, updated_at, updated_by_user_id)
      VALUES ({Guid.NewGuid()}, {firmId}, {scope.ClientId}, {engagementId}, {userId}, {new DateOnly(2026, 10, 19)}, 60, statement_timestamp(), {userId})
      """));
    Assert.Equal("ck_staff_allocation_values", refused.ConstraintName);
  }
}
