using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.IO.Compression;

namespace AuditSphereOps.Domain.Tests;

[Trait("Profile", "Database")]
public sealed class AcceptanceQuestionEvidenceTests
{
  [Theory]
  [InlineData(".pdf", "application/pdf")]
  [InlineData(".docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
  [InlineData(".png", "image/png")]
  [InlineData(".jpg", "image/jpeg")]
  public async Task RequiredDocumentCanBeDeferredThenAttachedWithoutLosingTheAuditTrail(string extension, string mimeType)
  {
    await using var pg = await PgTestSchema.CreateAsync();
    var client = await SupportedAuditCompletionWorldBuilder.CreateClientBeforeAcceptanceAsync(pg, "Partner");
    var bytes = extension switch
    {
      ".pdf" => CompletionTestFixtures.SignedPdf(),
      ".docx" => MinimalWord(),
      ".jpg" => Convert.FromBase64String("/9j/4AAQSkZJRgABAQAASABIAAD/4QBMRXhpZgAATU0AKgAAAAgAAYdpAAQAAAABAAAAGgAAAAAAA6ABAAMAAAABAAEAAKACAAQAAAABAAAAAaADAAQAAAABAAAAAQAAAAD/7QA4UGhvdG9zaG9wIDMuMAA4QklNBAQAAAAAAAA4QklNBCUAAAAAABDUHYzZjwCyBOmACZjs+EJ+/8AAEQgAAQABAwEiAAIRAQMRAf/EAB8AAAEFAQEBAQEBAAAAAAAAAAABAgMEBQYHCAkKC//EALUQAAIBAwMCBAMFBQQEAAABfQECAwAEEQUSITFBBhNRYQcicRQygZGhCCNCscEVUtHwJDNicoIJChYXGBkaJSYnKCkqNDU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6g4SFhoeIiYqSk5SVlpeYmZqio6Slpqeoqaqys7S1tre4ubrCw8TFxsfIycrS09TV1tfY2drh4uPk5ebn6Onq8fLz9PX29/j5+v/EAB8BAAMBAQEBAQEBAQEAAAAAAAABAgMEBQYHCAkKC//EALURAAIBAgQEAwQHBQQEAAECdwABAgMRBAUhMQYSQVEHYXETIjKBCBRCkaGxwQkjM1LwFWJy0QoWJDThJfEXGBkaJicoKSo1Njc4OTpDREVGR0hJSlNUVVZXWFlaY2RlZmdoaWpzdHV2d3h5eoKDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uLj5OXm5+jp6vLz9PX29/j5+v/bAEMAAgICAgICAwICAwUDAwMFBgUFBQUGCAYGBgYGCAoICAgICAgKCgoKCgoKCgwMDAwMDA4ODg4ODw8PDw8PDw8PD//bAEMBAgICBAQEBwQEBxALCQsQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEP/dAAQAAf/aAAwDAQACEQMRAD8A/n/ooooA/9k="),
      _ => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC")
    };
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
    Assert.Contains(deferred.Value.Blockers, x => x.Kind == "evidence-missing" && x.QuestionCode == code);

    var attached = await AcceptanceQuestionEvidenceService.UploadAsync(db, client.Actor, client.ClientId,
      code, 1, deferredQuestion.Evidence.Revision, uploadRequest, $"{code}{extension}", bytes);
    Assert.True(attached.Succeeded, attached.Message);
    var mismatched = await AcceptanceQuestionEvidenceService.UploadAsync(db, client.Actor, client.ClientId,
      code, 1, deferredQuestion.Evidence.Revision + 1, Guid.NewGuid(),
      extension == ".pdf" ? "wrong.docx" : "wrong.pdf", bytes);
    Assert.Equal("acceptance.evidence.invalid", mismatched.ErrorCode);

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
    Assert.Equal(mimeType, download.Value.ContentType);
    Assert.Equal($"{code}{extension}", download.Value.FileName);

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

  private static byte[] MinimalWord()
  {
    using var target = new MemoryStream();
    using (var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true))
    {
      void Part(string name, string xml)
      {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(xml);
      }
      Part("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
      Part("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Target="word/document.xml" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"/></Relationships>""");
      Part("word/document.xml", """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p/></w:body></w:document>""");
    }
    return target.ToArray();
  }
}
