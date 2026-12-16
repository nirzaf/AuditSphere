using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuditSphereOps.Domain.Tests;

public sealed class QuestionnaireProvisioningMigrationTests
{
  private const string PreviousMigration = "20261105173658_ArchiveProfileIdentity";
  private const string ProvisioningMigration = "20261110083105_ProvisionAcceptanceQuestionnaireBanks";

  [Fact(DisplayName = "PMS R01: migration provisions exact banks, preserves complete identities, fills partial and refuses conflicts")]
  public async Task QuestionnaireProvisioning_IsAtomicRepeatableAndConcurrent()
  {
    await using var pg = await PgTestSchema.CreateAsync(PreviousMigration);
    Dictionary<string, Guid> originalIds;
    Guid ceTemplateId;

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      // Exercise this historical initializer at its own migration boundary. Later migrations
      // deliberately revise the bank versions and contents; replaying this initializer after
      // those revisions must not be mistaken for a compatible replay.
      await db.Database.MigrateAsync(ProvisioningMigration);
      var templates = await db.QuestionnaireTemplates.AsNoTracking().OrderBy(x => x.Bank).ToListAsync();
      Assert.Collection(templates,
        ce => { Assert.Equal("CE", ce.Bank); Assert.Equal("1.0", ce.Version); Assert.True(ce.IsActive); },
        rv => { Assert.Equal("RV", rv.Bank); Assert.Equal("1.1", rv.Version); Assert.True(rv.IsActive); });

      originalIds = await db.QuestionDefinitions.AsNoTracking().Select(x => new { x.QuestionCode, x.Id })
        .ToDictionaryAsync(x => x.QuestionCode, x => x.Id, StringComparer.Ordinal);
      Assert.Equal(94, originalIds.Count);
      Assert.Equal(62, await db.QuestionDefinitions.CountAsync(x => x.TemplateId == QuestionnaireSeed.CeTemplateId));
      Assert.Equal(32, await db.QuestionDefinitions.CountAsync(x => x.TemplateId == QuestionnaireSeed.RvTemplateId));
      ceTemplateId = templates.Single(x => x.Bank == "CE").Id;

      await RemoveProvisioningHistoryAsync(db);
      await db.Database.MigrateAsync(ProvisioningMigration);
      var currentIds = await db.QuestionDefinitions.AsNoTracking().Select(x => new { x.QuestionCode, x.Id })
        .ToDictionaryAsync(x => x.QuestionCode, x => x.Id, StringComparer.Ordinal);
      Assert.Equal(originalIds, currentIds);

      // A compatible partial bank is completed without replacing retained identities.
      await RemoveProvisioningHistoryAsync(db);
      Assert.Equal(1, await db.Database.ExecuteSqlAsync(
        $"DELETE FROM question_definitions WHERE template_id = {ceTemplateId} AND question_code = {"CE-062"}"));
      var retainedIds = originalIds.Where(x => x.Key != "CE-062")
        .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
      await db.Database.MigrateAsync(ProvisioningMigration);
      var partialIds = await db.QuestionDefinitions.AsNoTracking().Select(x => new { x.QuestionCode, x.Id })
        .ToDictionaryAsync(x => x.QuestionCode, x => x.Id, StringComparer.Ordinal);
      Assert.Equal(94, partialIds.Count);
      Assert.Equal(retainedIds, partialIds.Where(x => x.Key != "CE-062")
        .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal));
      Assert.Contains("CE-062", partialIds.Keys);

      // Concurrent migrators converge on one exact bank under PostgreSQL's migration lock.
      await RemoveProvisioningHistoryAsync(db);
      await using (var first = new AuditSphereDbContext(pg.Options))
      await using (var second = new AuditSphereDbContext(pg.Options))
        await Task.WhenAll(first.Database.MigrateAsync(ProvisioningMigration), second.Database.MigrateAsync(ProvisioningMigration));
      var concurrentIds = await db.QuestionDefinitions.AsNoTracking().Select(x => new { x.QuestionCode, x.Id })
        .ToDictionaryAsync(x => x.QuestionCode, x => x.Id, StringComparer.Ordinal);
      Assert.Equal(partialIds, concurrentIds);

      // A conflicting prompt and a missing code refuse atomically: no missing row or marker is written.
      await RemoveProvisioningHistoryAsync(db);
      await db.Database.ExecuteSqlAsync(
        $"UPDATE question_definitions SET prompt_text = {"conflicting retained prompt"} WHERE template_id = {ceTemplateId} AND question_code = {"CE-001"}");
      await db.Database.ExecuteSqlAsync(
        $"DELETE FROM question_definitions WHERE template_id = {ceTemplateId} AND question_code = {"CE-060"}");
      var exception = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync(ProvisioningMigration));
      Assert.Equal("P0001", exception.SqlState);
      Assert.Equal(61, await db.QuestionDefinitions.CountAsync(x => x.TemplateId == ceTemplateId));
      Assert.False(await db.QuestionDefinitions.AnyAsync(x => x.TemplateId == ceTemplateId && x.QuestionCode == "CE-060"));
      Assert.DoesNotContain(await db.Database.GetAppliedMigrationsAsync(), x => x == ProvisioningMigration);
      Assert.Equal("conflicting retained prompt", await db.QuestionDefinitions.AsNoTracking()
        .Where(x => x.TemplateId == ceTemplateId && x.QuestionCode == "CE-001").Select(x => x.PromptText).SingleAsync());

      // Restore approved text and retry; the missing code is safely completed.
      var canonicalPrompt = QuestionnaireSeed.CeQuestions.Single(x => x.QuestionCode == "CE-001").PromptText;
      await db.Database.ExecuteSqlAsync(
        $"UPDATE question_definitions SET prompt_text = {canonicalPrompt} WHERE template_id = {ceTemplateId} AND question_code = {"CE-001"}");
      await db.Database.MigrateAsync(ProvisioningMigration);
      Assert.Equal(62, await db.QuestionDefinitions.CountAsync(x => x.TemplateId == ceTemplateId));
      Assert.Equal(94, await db.QuestionDefinitions.CountAsync());
    }
  }

  [Fact]
  [Trait("Profile", "Database")]
  public async Task CurrentQuestionnaireBankAndRecordedAnswerSurviveNormalMigrationRecheck()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    Dictionary<string, Guid> originalIds;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      await db.Database.MigrateAsync();
      var templates = await db.QuestionnaireTemplates.AsNoTracking().OrderBy(x => x.Bank).ToListAsync();
      Assert.Collection(templates,
        ce => { Assert.Equal("CE", ce.Bank); Assert.Equal("1.1", ce.Version); Assert.True(ce.IsActive); },
        rv => { Assert.Equal("RV", rv.Bank); Assert.Equal("1.2", rv.Version); Assert.True(rv.IsActive); });
      var questions = await db.QuestionDefinitions.AsNoTracking().ToListAsync();
      Assert.Equal(94, questions.Count);
      Assert.Equal(62, questions.Count(x => x.TemplateId == QuestionnaireSeed.CeTemplateId));
      Assert.Equal(32, questions.Count(x => x.TemplateId == QuestionnaireSeed.RvTemplateId));
      originalIds = questions.ToDictionary(x => x.QuestionCode, x => x.Id, StringComparer.Ordinal);
      var checklist = await AcceptanceChecklistService.LoadAsync(db, Guid.NewGuid(), Guid.NewGuid(), null, 1, default);
      Assert.Equal(62, checklist.Items.Count);
      Assert.All(checklist.Items, item => Assert.Null(item.Answer));
      Assert.Null(checklist.CurrentDecision);
      Assert.True(checklist.Ready);
      Assert.Equal("AMBER", checklist.Evaluation.Status);
    }

    var client = await SupportedAuditCompletionWorldBuilder.CreateClientBeforeAcceptanceAsync(pg, "Partner");
    const string answeredCode = "CE-001";
    await using var answers = new AuditSphereDbContext(pg.Options);
    var generation = await answers.ClientSafetyStates.AsNoTracking()
      .Where(x => x.FirmId == client.FirmId && x.Id == client.ClientId).Select(x => x.InputGeneration).SingleAsync();
    var initial = await AcceptanceChecklistService.LoadAsync(answers, client.FirmId, client.ClientId, null, generation, default);
    Assert.Equal(62, initial.Items.Count);
    Assert.All(initial.Items, item => Assert.Null(item.Answer));
    Assert.Null(initial.CurrentDecision);
    var saved = await AcceptanceChecklistService.RecordAnswerAsync(answers, client.Actor, client.ClientId,
      answeredCode, "Yes", "SYNTHETIC-CATALOGUE-REPLAY-EVIDENCE", expectedGeneration: generation, expectedRevision: 0);
    Assert.True(saved.Succeeded, saved.Message);
    var originalAnswer = await answers.EvaluationResponses.AsNoTracking().SingleAsync();
    Assert.Equal(answeredCode, originalAnswer.QuestionId);
    Assert.Empty(await answers.AcceptanceDecisions.AsNoTracking().ToListAsync());

    await using var migrationCheck = new AuditSphereDbContext(pg.Options);
    await migrationCheck.Database.MigrateAsync();
    var currentIds = await migrationCheck.QuestionDefinitions.AsNoTracking()
      .ToDictionaryAsync(x => x.QuestionCode, x => x.Id, StringComparer.Ordinal);
    Assert.Equal(originalIds, currentIds);
    Assert.Equivalent(originalAnswer, await migrationCheck.EvaluationResponses.AsNoTracking().SingleAsync(), strict: true);
    Assert.Empty(await migrationCheck.AcceptanceDecisions.AsNoTracking().ToListAsync());
  }

  private static Task<int> RemoveProvisioningHistoryAsync(AuditSphereDbContext db) =>
    db.Database.ExecuteSqlRawAsync(
      "DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = {0}", ProvisioningMigration);
}
