using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Application.Abstractions;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Microsoft365;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace AuditSphereOps.Domain.Tests;

[Trait("Profile", "Database")]
public sealed class AcceptanceDecisionTests
{
  [Fact]
  public async Task AcceptedDecision_IsImmutableAndCreatesOneWaitingWorkspace()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var scope = await SeedAsync(pg, "Partner", withResponse: true);
    var request = new RecordAcceptanceDecisionRequest(scope.ClientId, null, "FinancialStatementAudit",
      "ACCEPTED", "Independence and continuance evidence reviewed.", null, scope.Generation);

    Guid decisionId;
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var workspace = await AcceptanceWorkspaceQuery.GetAsync(db, scope.Actor, scope.ClientId);
      Assert.True(workspace.Succeeded, workspace.Message);
      Assert.True(workspace.Value!.CanDecide);
      var result = await AcceptanceDecisionService.RecordAsync(db, scope.Actor, request);
      Assert.True(result.Succeeded);
      decisionId = result.Value;

      var repeat = await AcceptanceDecisionService.RecordAsync(db, scope.Actor, request);
      Assert.True(repeat.Succeeded);
      Assert.Equal(decisionId, repeat.Value);
    }

    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var decision = await db.AcceptanceDecisions.SingleAsync(x => x.Id == decisionId);
      Assert.Equal("Accepted", decision.Decision);
      Assert.Equal("FinancialStatementAudit", decision.ServiceRoute);
      Assert.NotEqual(string.Empty, decision.EvaluationSnapshotDigest);
      Assert.Equal("ACCEPTED", (await db.PracticeClients.SingleAsync(x => x.Id == scope.ClientId)).Status);
      var workspace = await db.ClientWorkspaces.SingleAsync(x => x.PracticeClientId == scope.ClientId);
      Assert.Equal(decisionId, workspace.AcceptanceDecisionId);
      Assert.Equal(ClientWorkspaceStates.WaitingForIntegration, workspace.State);
      Assert.Equal($"client-workspace/{scope.FirmId:D}/{scope.ClientId:D}", workspace.LogicalKey);
      Assert.Equal(1, await db.ClientWorkspaces.CountAsync(x => x.FirmId == scope.FirmId && x.PracticeClientId == scope.ClientId));

      decision.Rationale = "tamper";
      var exception = await Record.ExceptionAsync(() => db.SaveChangesAsync());
      Assert.NotNull(exception);
      Assert.Contains("append-only", exception.ToString(), StringComparison.OrdinalIgnoreCase);
    }
  }

  [Fact]
  public async Task AcceptanceRequiresCurrentEvaluationAndPartnerScope()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var incomplete = await SeedAsync(pg, "Partner", withResponse: false);
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var review = await AcceptanceChecklistService.RequestClearanceAsync(db, incomplete.Actor, incomplete.ClientId,
        "KYC", "Independent reviewer");
      Assert.True(review.Succeeded, review.Message);
      var blocked = await AcceptanceDecisionService.RecordAsync(db, incomplete.Actor,
        new(incomplete.ClientId, null, "AccountingOnly", "ACCEPTED", "Reviewed.", null, incomplete.Generation));
      Assert.False(blocked.Succeeded);
      Assert.Equal("gate.blocked", blocked.ErrorCode);
      Assert.Empty(await db.AcceptanceDecisions.Where(x => x.FirmId == incomplete.FirmId && x.Decision != "Pending").ToListAsync());
      Assert.Empty(await db.ClientWorkspaces.Where(x => x.FirmId == incomplete.FirmId).ToListAsync());
    }

    var manager = await SeedAsync(pg, "Manager", withResponse: true);
    await using (var db = new AuditSphereDbContext(pg.Options))
    {
      var managerWorkspace = await AcceptanceWorkspaceQuery.GetAsync(db, manager.Actor, manager.ClientId);
      Assert.True(managerWorkspace.Succeeded, managerWorkspace.Message);
      Assert.False(managerWorkspace.Value!.CanDecide);
      var denied = await AcceptanceDecisionService.RecordAsync(db, manager.Actor,
        new(manager.ClientId, null, "AccountingOnly", "DECLINED", "Not accepted.", null, manager.Generation));
      Assert.False(denied.Succeeded);
      Assert.Equal("scope.denied", denied.ErrorCode);
    }
  }

  [Fact]
  public async Task RedEvaluationStopsAnAcceptanceDecisionEvenWhenAllOtherChecklistGatesPass()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var scope = await SeedAsync(pg, "Partner", withResponse: true);
    await using var db = new AuditSphereDbContext(pg.Options);
    var checklist = await AcceptanceChecklistService.GetAsync(db, scope.Actor, scope.ClientId);
    Assert.True(checklist.Succeeded, checklist.Message);
    var questions = checklist.Value!.Items.Select(x => x.Question).ToArray();
    var rules = new AcceptanceScoringRuleDocument(1,
      questions.Select(question => new AcceptanceQuestionScoreRule(question.Code, 1m, 1m, 1m, 1m)).ToArray(),
      [new(0m, 62m, "RED"), new(63m, 124m, "AMBER"), new(125m, 186m, "GREEN")]);
    var author = scope.ManagerActor;
    var unsupportedSchema = await AcceptanceScoringService.CreateRevisionAsync(db, author,
      new(Guid.NewGuid(), "CE", questions[0].TemplateVersion, rules with { SchemaVersion = 2 }));
    Assert.False(unsupportedSchema.Succeeded);
    Assert.Equal("acceptance.scoring.invalid", unsupportedSchema.ErrorCode);
    var created = await AcceptanceScoringService.CreateRevisionAsync(db, author,
      new(Guid.NewGuid(), "CE", questions[0].TemplateVersion, rules));
    Assert.True(created.Succeeded, created.Message);
    var approved = await AcceptanceScoringService.DecideRevisionAsync(db, scope.Actor,
      new(Guid.NewGuid(), created.Value, "APPROVE", "Firm-approved synthetic test rules."));
    Assert.True(approved.Succeeded, approved.Message);

    var evaluation = await AcceptanceChecklistService.GetAsync(db, scope.Actor, scope.ClientId);
    Assert.Equal("RED", evaluation.Value!.Evaluation.Status);
    var decision = await AcceptanceDecisionService.RecordAsync(db, scope.Actor,
      new(scope.ClientId, null, "FinancialStatementAudit", "ACCEPTED", "Attempted acceptance under Red.", null,
        scope.Generation));

    Assert.False(decision.Succeeded);
    Assert.Equal("gate.blocked", decision.ErrorCode);
    Assert.Empty(await db.AcceptanceDecisions.Where(x => x.FirmId == scope.FirmId && x.Decision != "Pending").ToListAsync());

    var revision = await db.AcceptanceScoringRuleSetRevisions.SingleAsync(x => x.Id == created.Value);
    var scoringMutation = await Record.ExceptionAsync(() => db.Database.ExecuteSqlAsync(
      $"UPDATE acceptance_scoring_rule_set_revisions SET rules_json = 'tampered' WHERE firm_id = {scope.FirmId} AND id = {revision.Id}"));
    Assert.NotNull(scoringMutation);
    Assert.Contains("append-only", scoringMutation.ToString(), StringComparison.OrdinalIgnoreCase);

    var responseId = await db.EvaluationResponses.Where(x => x.FirmId == scope.FirmId)
      .Select(x => x.Id).FirstAsync();
    var responseMutation = await Record.ExceptionAsync(() => db.Database.ExecuteSqlAsync(
      $"UPDATE evaluation_responses SET answer = 'tampered' WHERE firm_id = {scope.FirmId} AND id = {responseId}"));
    Assert.NotNull(responseMutation);
    Assert.Contains("append-only", responseMutation.ToString(), StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task EvaluationMigrationRollsBackOnlyWhenNoScoringEvidenceIsRetained()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var scope = await SeedAsync(pg, "Partner", withResponse: false);
    await using var db = new AuditSphereDbContext(pg.Options);
    var migrations = db.Database.GetMigrations().ToArray();
    var evaluationMigration = migrations.Single(x => x.EndsWith("_DiscoveryAndAcceptanceEvaluation", StringComparison.Ordinal));
    var evaluationIndex = Array.IndexOf(migrations, evaluationMigration);
    Assert.True(evaluationIndex > 0, "The evaluation migration must have a preceding migration.");
    var precedingMigration = migrations[evaluationIndex - 1];
    var migrator = db.GetService<IMigrator>();

    await migrator.MigrateAsync(precedingMigration);
    Assert.DoesNotContain(evaluationMigration, await db.Database.GetAppliedMigrationsAsync());
    await migrator.MigrateAsync(evaluationMigration);
    Assert.Contains(evaluationMigration, await db.Database.GetAppliedMigrationsAsync());

    await migrator.MigrateAsync(precedingMigration);
    Assert.DoesNotContain(evaluationMigration, await db.Database.GetAppliedMigrationsAsync());
    await migrator.MigrateAsync(evaluationMigration);
    Assert.Contains(evaluationMigration, await db.Database.GetAppliedMigrationsAsync());

    // Later migrations extend the questionnaire model; restore the current schema before reading it via EF.
    await migrator.MigrateAsync();

    var checklist = await AcceptanceChecklistService.GetAsync(db, scope.Actor, scope.ClientId);
    Assert.True(checklist.Succeeded, checklist.Message);
    var questions = checklist.Value!.Items.Select(x => x.Question).ToArray();
    var rules = new AcceptanceScoringRuleDocument(1,
      questions.Select(question => new AcceptanceQuestionScoreRule(question.Code, 1m, 1m, 1m, 1m)).ToArray(),
      [new(0m, 62m, "RED"), new(63m, 124m, "AMBER"), new(125m, 186m, "GREEN")]);
    var created = await AcceptanceScoringService.CreateRevisionAsync(db, scope.ManagerActor,
      new(Guid.NewGuid(), "CE", questions[0].TemplateVersion, rules));
    Assert.True(created.Succeeded, created.Message);

    var refused = await Record.ExceptionAsync(() => migrator.MigrateAsync(precedingMigration));
    Assert.NotNull(refused);
    Assert.Equal("55000", Assert.IsType<PostgresException>(refused.GetBaseException()).SqlState);
    Assert.Contains(evaluationMigration, await db.Database.GetAppliedMigrationsAsync());
    Assert.Single(await db.AcceptanceScoringRuleSetRevisions.ToListAsync());
    var retainedForeignKey = await db.Database.SqlQueryRaw<bool>("""
      SELECT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'fk_acceptance_decision_scoring_rule_revision'
          AND conrelid = 'acceptance_decisions'::regclass
      ) AS "Value"
      """).SingleAsync();
    Assert.True(retainedForeignKey);
  }

  private static async Task<Scope> SeedAsync(PgTestSchema pg, string role, bool withResponse)
  {
    var (firmId, clientId, actor) = await SupportedAuditCompletionWorldBuilder.CreateClientBeforeAcceptanceAsync(pg, role);
    await using var db = new AuditSphereDbContext(pg.Options);
    var manager = new AppUser
    {
      Id = Guid.NewGuid(), FirmId = firmId, Subject = "acceptance-manager-" + Guid.NewGuid().ToString("N"),
      TenantId = "tenant-acceptance-manager", Email = $"acceptance-manager-{Guid.NewGuid():N}@example.test",
      DisplayName = "Acceptance Manager", CreatedAt = DateTimeOffset.UtcNow
    };
    db.Users.Add(manager);
    db.RoleGrants.Add(new RoleGrant { Id = Guid.NewGuid(), FirmId = firmId, UserId = manager.Id, Role = "Manager",
      GrantedAt = DateTimeOffset.UtcNow, GrantedByUserId = actor.UserId });
    await db.SaveChangesAsync();
    var checklist = await AcceptanceChecklistService.GetAsync(db, actor, clientId);
    Assert.True(checklist.Succeeded, checklist.Message);
    Assert.Equal(62, checklist.Value!.Items.Count);
    if (withResponse)
    {
      foreach (var item in checklist.Value.Items)
      {
        var answer = item.Question.AdverseAnswer == "YES" ? "No" : "Yes";
        var recorded = await AcceptanceChecklistService.RecordAnswerAsync(db, actor, clientId,
          item.Question.Code, answer,
          item.Question.RequiresEvidence ? $"synthetic-evidence:{item.Question.Code}" : null,
          expectedGeneration: checklist.Value.Generation, expectedRevision: item.Answer?.Revision ?? 0);
        Assert.True(recorded.Succeeded, $"{item.Question.Code}: {recorded.ErrorCode} {recorded.Message}");
      }
      await CommercialAcceptanceTestSupport.AttachRequiredQuestionEvidenceAsync(db, actor, clientId,
        checklist.Value.Generation);
    }
    var current = await AcceptanceChecklistService.GetAsync(db, actor, clientId);
    Assert.True(current.Succeeded, current.Message);
    Assert.True(current.Value!.Ready);
    if (!withResponse) Assert.Equal("AMBER", current.Value.Evaluation.Status);
    return new(firmId, clientId, actor, new ActorContext(manager.Id, firmId, manager.SessionEpoch, ["Manager"]),
      current.Value.Generation);
  }

  private sealed record Scope(Guid FirmId, Guid ClientId, ActorContext Actor, ActorContext ManagerActor, long Generation);
}
