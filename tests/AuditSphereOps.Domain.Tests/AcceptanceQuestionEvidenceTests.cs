using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuditSphereOps.Domain.Tests;

[Trait("Profile", "Database")]
public sealed class AcceptanceQuestionEvidenceTests
{
  [Fact]
  public async Task RequiredDocumentCanBeDeferredThenAttachedWithoutLosingTheAuditTrail()
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var client = await SupportedAuditCompletionWorldBuilder.CreateClientBeforeAcceptanceAsync(pg, "Partner");
    var bytes = CompletionTestFixtures.SignedPdf();
    const string code = "CE-001";
    const string reason = "Registry extract requested from the client; attach after receipt.";
    Guid skipRequest = Guid.NewGuid();
    Guid uploadRequest = Guid.NewGuid();

    await using var db = new AuditSphereDbContext(pg.Options);
    var skipped = await AcceptanceQuestionEvidenceService.SkipAsync(db, client.Actor, client.ClientId,
      code, 1, 0, skipRequest, reason);
    Assert.True(skipped.Succeeded, skipped.Message);

    var deferred = await AcceptanceChecklistService.GetAsync(db, client.Actor, client.ClientId);
    Assert.True(deferred.Succeeded, deferred.Message);
    var deferredQuestion = Assert.Single(deferred.Value!.Items, x => x.Question.Code == code);
    Assert.Equal(AcceptanceQuestionEvidenceActions.Skipped, deferredQuestion.Evidence!.Action);
    Assert.Equal(reason, deferredQuestion.Evidence.SkipReason);
    Assert.Contains(code, deferred.Value.Evaluation.MissingEvidence);
    Assert.DoesNotContain(deferred.Value.Blockers, x => x.Kind == "evidence-missing" && x.QuestionCode == code);

    var attached = await AcceptanceQuestionEvidenceService.UploadAsync(db, client.Actor, client.ClientId,
      code, 1, deferredQuestion.Evidence.Revision, uploadRequest, $"{code}.pdf", bytes);
    Assert.True(attached.Succeeded, attached.Message);

    var current = await AcceptanceChecklistService.GetAsync(db, client.Actor, client.ClientId);
    Assert.True(current.Succeeded, current.Message);
    var currentQuestion = Assert.Single(current.Value!.Items, x => x.Question.Code == code);
    Assert.Equal(AcceptanceQuestionEvidenceActions.Attached, currentQuestion.Evidence!.Action);
    Assert.DoesNotContain(code, current.Value.Evaluation.MissingEvidence);
    Assert.DoesNotContain(current.Value.Blockers, x => x.QuestionCode == code && x.Kind == "evidence-missing");

    var download = await AcceptanceQuestionEvidenceService.DownloadAsync(db, client.Actor, client.ClientId,
      currentQuestion.Evidence.Id);
    Assert.True(download.Succeeded, download.Message);
    Assert.Equal(bytes, download.Value!.Content);
    Assert.Equal($"{code}.pdf", download.Value.FileName);

    var image = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "AcceptanceEvidence", "sample.png"));
    var replacement = await AcceptanceQuestionEvidenceService.UploadAsync(db, client.Actor, client.ClientId,
      code, 1, currentQuestion.Evidence.Revision, Guid.NewGuid(), $"{code}.png", image);
    Assert.True(replacement.Succeeded, replacement.Message);
    var imageDownload = await AcceptanceQuestionEvidenceService.DownloadAsync(db, client.Actor, client.ClientId, replacement.Value);
    Assert.True(imageDownload.Succeeded, imageDownload.Message);
    Assert.Equal(AcceptanceEvidenceFile.Png, imageDownload.Value!.ContentType);
    Assert.True(imageDownload.Value.CanPreview);
    var retained = await AcceptanceQuestionEvidenceService.DownloadAsync(db, client.Actor, client.ClientId, currentQuestion.Evidence.Id);
    Assert.True(retained.Succeeded, retained.Message);
    Assert.Equal(bytes, retained.Value!.Content);

    var foreignClient = Guid.NewGuid();
    var denied = await AcceptanceQuestionEvidenceService.DownloadAsync(db, client.Actor, foreignClient,
      currentQuestion.Evidence.Id);
    Assert.False(denied.Succeeded);
    Assert.Equal(ErrorCodes.ScopeDenied, denied.ErrorCode);

    var appendOnly = await Record.ExceptionAsync(() => db.Database.ExecuteSqlAsync(
      $"UPDATE acceptance_question_evidence_actions SET skip_reason = 'tampered' WHERE firm_id = {client.FirmId} AND id = {currentQuestion.Evidence.Id}"));
    Assert.IsType<PostgresException>(appendOnly?.GetBaseException());
    Assert.Equal("55000", Assert.IsType<PostgresException>(appendOnly!.GetBaseException()).SqlState);
  }
}
