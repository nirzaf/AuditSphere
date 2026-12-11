using System.Globalization;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Api.Authentication;
using AuditSphereOps.Api.HttpBoundary;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Api.Ui;

public static partial class UiEndpoints
{
  public sealed record CommercialDocumentInput(Guid QuotationId, string ProfileVersion, bool Reviewed,
    string? TeamCvs, string? Timeline);
  public sealed record EngagementLetterAuthorizationInput(string LetterSha256, bool Reviewed);
  public sealed record EngagementLetterDispatchInput(string LetterSha256, string Channel, string EvidenceReference, bool Reviewed);
  public sealed record EngagementLetterAcceptanceInput(Guid DispatchRecordId, string LetterSha256, string Channel,
    string EvidenceReference, DateTimeOffset AcceptedAt, bool Reviewed);
  public sealed record EngagementLetterSignedPdfVerificationInput(string LetterSha256, string PdfSha256,
    string Reason, bool Reviewed);
  public sealed record EngagementLetterSignedPdfUploadForm(string LetterSha256, Microsoft.AspNetCore.Http.IFormFile File);
  private static void MapCommercialDocumentEndpoints(RouteGroupBuilder group)
  {
    group.MapGet("/proposals/{id:guid}/documents", async (Guid id, HttpContext http, TrustedActorResolver resolver,
      IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await CommercialDocumentWorkspaceQuery.GetAsync(db, actor, id, http.RequestAborted);
      if (!result.Succeeded) return Results.Json(new { code = result.ErrorCode }, statusCode: 403);
      if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
        return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      return Results.Ok(result.Value);
    })
      .Produces<CommercialDocumentWorkspace>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    foreach (var kind in new[] { "quotation", "letter", "tender" })
    {
      group.MapPost("/proposals/{id:guid}/documents/" + kind, async (Guid id, CommercialDocumentInput input,
        HttpContext http, TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        if (!input.Reviewed || input.QuotationId == Guid.Empty
          || !long.TryParse(input.ProfileVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1
          || input.TeamCvs?.Length > 16000 || input.Timeline?.Length > 8000)
          return Results.Json(new { code = "request.invalid" }, statusCode: 400);
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = kind switch
        {
          "quotation" => await CommercialDocumentService.GenerateBriefQuotationAsync(db, actor, id, http.RequestAborted, input.QuotationId, version),
          "letter" => await CommercialDocumentService.GenerateEngagementLetterAsync(db, actor, id, http.RequestAborted, input.QuotationId, version),
          _ => await CommercialDocumentService.GenerateTenderAsync(db, actor, id, input.TeamCvs ?? "", input.Timeline ?? "", input.Reviewed,
            http.RequestAborted, input.QuotationId, version)
        };
        return result.Succeeded ? Results.Ok(new { id = result.Value!.Id }) : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
      })
        .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
        .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
        .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
        .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    }

    group.MapPost("/proposals/{id:guid}/documents/{documentId:guid}/authorization",
      async (Guid id, Guid documentId, EngagementLetterAuthorizationInput input, HttpContext http,
        TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await EngagementLetterTermsService.RecordAuthorizationAsync(db, actor, id,
          new(documentId, input.LetterSha256, input.Reviewed), http.RequestAborted);
        return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode },
          statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
      })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/proposals/{id:guid}/documents/{documentId:guid}/dispatch",
      async (Guid id, Guid documentId, EngagementLetterDispatchInput input, HttpContext http,
        TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        if (string.IsNullOrWhiteSpace(input.Channel) || input.Channel.Length > 20 ||
            string.IsNullOrWhiteSpace(input.EvidenceReference) || input.EvidenceReference.Length > 1000 ||
            input.LetterSha256?.Length != 64)
          return Results.Json(new { code = "request.invalid" }, statusCode: 400);
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await EngagementLetterTermsService.RecordDispatchAsync(db, actor, id, documentId,
          input.LetterSha256, input.Channel, input.EvidenceReference, input.Reviewed, http.RequestAborted);
        return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode },
          statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
      })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/proposals/{id:guid}/documents/{documentId:guid}/acceptance",
      async (Guid id, Guid documentId, EngagementLetterAcceptanceInput input, HttpContext http,
        TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        if (input.DispatchRecordId == Guid.Empty || string.IsNullOrWhiteSpace(input.Channel) ||
            input.Channel.Length > 20 || string.IsNullOrWhiteSpace(input.EvidenceReference) ||
            input.EvidenceReference.Length > 1000 || input.LetterSha256?.Length != 64)
          return Results.Json(new { code = "request.invalid" }, statusCode: 400);
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await EngagementLetterTermsService.RecordAcceptanceAsync(db, actor, id, documentId,
          new(input.DispatchRecordId, input.LetterSha256, input.Channel, input.EvidenceReference, input.AcceptedAt, input.Reviewed),
          http.RequestAborted);
        return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode },
          statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
      })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");

    group.MapPost("/proposals/{id:guid}/documents/{documentId:guid}/acceptance/{acceptanceEvidenceId:guid}/signed-pdf",
      async (Guid id, Guid documentId, Guid acceptanceEvidenceId, HttpContext http,
        TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        var upload = await ReadUploadAsync(http, "file", EngagementLetterTermsService.MaxSignedEngagementLetterPdfBytes);
        if (upload is null) return Results.Json(new { code = "request.invalid" }, statusCode: 400);
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var letterSha256 = form["letterSha256"].ToString();
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await EngagementLetterTermsService.UploadSignedAcceptancePdfAsync(db, actor, id, documentId,
          acceptanceEvidenceId, letterSha256, upload.Value.Name, upload.Value.Content, http.RequestAborted);
        if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
          return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode },
          statusCode: StatusFor(result.ErrorCode));
      })
      .WithMetadata(new ApiRateClassAttribute(ApiRateClass.FileUpload))
      .Accepts<EngagementLetterSignedPdfUploadForm>("multipart/form-data")
      .WithUiResponse<UiIdentifierResponse>(includeConflict: true, includePayloadTooLarge: true);

    group.MapPost("/proposals/{id:guid}/documents/{documentId:guid}/acceptance/{acceptanceEvidenceId:guid}/signed-pdfs/{pdfEvidenceId:guid}/verification",
      async (Guid id, Guid documentId, Guid acceptanceEvidenceId, Guid pdfEvidenceId,
        EngagementLetterSignedPdfVerificationInput input, HttpContext http,
        TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await EngagementLetterTermsService.VerifySignedAcceptancePdfAsync(db, actor, id, documentId,
          acceptanceEvidenceId, pdfEvidenceId, input.LetterSha256 ?? string.Empty, input.PdfSha256 ?? string.Empty,
          input.Reason ?? string.Empty, input.Reviewed, http.RequestAborted);
        if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
          return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode },
          statusCode: StatusFor(result.ErrorCode));
      })
      .WithUiResponse<UiIdentifierResponse>(includeConflict: true);

    group.MapGet("/proposals/{id:guid}/documents/{documentId:guid}/acceptance/{acceptanceEvidenceId:guid}/signed-pdfs/{pdfEvidenceId:guid}",
      async (Guid id, Guid documentId, Guid acceptanceEvidenceId, Guid pdfEvidenceId, HttpContext http,
        TrustedActorResolver resolver, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await EngagementLetterTermsService.GetSignedAcceptancePdfAsync(db, actor, id, documentId,
          acceptanceEvidenceId, pdfEvidenceId, http.RequestAborted);
        if (!result.Succeeded) return Results.Json(new { code = result.ErrorCode }, statusCode: 403);
        if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
          return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        return Results.File(result.Value!.Content, "application/pdf", result.Value.FileName);
      })
      .Produces<byte[]>(StatusCodes.Status200OK, "application/pdf")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
  }
}
