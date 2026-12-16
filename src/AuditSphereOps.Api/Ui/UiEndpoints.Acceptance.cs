using AuditSphereOps.Application.Acceptance;
using AuditSphereOps.Domain.Acceptance;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Api.Authentication;
using AuditSphereOps.Api.HttpBoundary;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Api.Ui;

public static partial class UiEndpoints
{
  public sealed record ReviewRequestInput(string Area, string Specialist, string Generation);
  public sealed record ReviewResultInput(string Status, string? Evidence, string? Conditions, string Generation, string ExpectedStatus);
  public sealed record AcceptanceDecisionInput(string ServiceRoute, string Decision, string Rationale, string? Conditions, string Generation);
  public sealed record ContinuanceInput(string Generation);
  public sealed record CreateAcceptanceScoringRevisionInput(Guid RequestId, string TemplateVersion, AcceptanceScoringRuleDocument Rules);
  public sealed record DecideAcceptanceScoringRevisionInput(Guid RequestId, string Decision, string Rationale);
  public sealed record AcceptanceQuestionEvidenceUploadForm(Guid RequestId, string Generation, string EvidenceRevision,
    Microsoft.AspNetCore.Http.IFormFile File, string? ServiceRoute = null, Guid? OpportunityId = null, Guid? EngagementId = null);
  public sealed record AcceptanceQuestionEvidenceSkipInput(Guid RequestId, string Generation, string EvidenceRevision, string Reason,
    string? ServiceRoute = null, Guid? OpportunityId = null, Guid? EngagementId = null);
  private static void MapAcceptanceCommands(RouteGroupBuilder group)
  {
    var scoringWorkspace = group.MapGet("/acceptance/scoring/{bank}", (string bank, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AcceptanceScoringService.GetAsync(db, actor, bank, ct)))
      .WithSummary("Read firm acceptance scoring rules")
      .WithDescription("Returns scoring revisions visible to firm-wide Managers and Partners. Only independently Partner-approved rules affect evaluations.");
    WithUiValueResponse<AcceptanceScoringRulesWorkspace>(scoringWorkspace);

    var scoringRevision = group.MapPost("/acceptance/scoring/{bank}/revisions", (string bank,
      CreateAcceptanceScoringRevisionInput input, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AcceptanceScoringService.CreateRevisionAsync(db, actor,
        new(input.RequestId, bank, input.TemplateVersion, input.Rules), ct)))
      .WithSummary("Create a firm acceptance scoring revision")
      .WithDescription("Creates an immutable unapproved scoring revision for an active questionnaire version.");
    WithUiValueResponse<Guid>(scoringRevision);

    var decideScoringRevision = group.MapPost("/acceptance/scoring/revisions/{id:guid}/decision", (Guid id,
      DecideAcceptanceScoringRevisionInput input, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AcceptanceScoringService.DecideRevisionAsync(db, actor,
        new(input.RequestId, id, input.Decision, input.Rationale), ct)))
      .WithSummary("Approve or retire acceptance scoring rules")
      .WithDescription("Records an independent Partner approval or retirement against the exact scoring revision.");
    WithUiValueResponse<Guid>(decideScoringRevision);

    var preview = group.MapPost("/clients/{id:guid}/assessment/preview", (Guid id, AssessmentCommandRequest input, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AssessmentCommandWorkspace.PreviewAsync(db, actor, id, input, ct)))
      .WithSummary("Preview a client assessment action")
      .WithDescription("Returns the exact assessment action and review basis without applying it.");
    WithUiValueResponse<AssessmentCommandPreview>(preview);

    var execute = group.MapPost("/clients/{id:guid}/assessment/commands", (Guid id, AssessmentCommandRequest input, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AssessmentCommandWorkspace.ExecuteAsync(db, actor, id, input, ct)))
      .WithSummary("Record a client assessment action")
      .WithDescription("Records the reviewed assessment action and returns its immutable receipt.");
    WithUiValueResponse<AssessmentReceiptView>(execute);

    var receipt = group.MapGet("/clients/{id:guid}/assessment/receipts/{requestId:guid}", (Guid id, Guid requestId, string? requestHash, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AssessmentCommandWorkspace.LookupAsync(db, actor, id, requestId, requestHash, ct)))
      .WithSummary("Read a client assessment action receipt")
      .WithDescription("Looks up the exact assessment command outcome for the supplied request identity and hash.");
    WithUiDirectResponse<AssessmentReceiptLookup>(receipt, includeConflict: true);

    var requestReview = group.MapPost("/clients/{id:guid}/acceptance/reviews", async (Guid id, ReviewRequestInput input, HttpContext http,
      TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (!long.TryParse(input.Generation, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var generation) || generation < 1)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await AcceptanceChecklistService.RequestClearanceAsync(db, actor, id, input.Area, input.Specialist, http.RequestAborted, generation);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == ErrorCodes.ScopeDenied ? 403 : 400);
    }).WithSummary("Request acceptance specialist review")
      .WithDescription("Requests a specialist clearance review for the current client assessment; success returns no body.");
    WithUiNoContentResponse(requestReview);

    var recordReview = group.MapPost("/clients/{id:guid}/acceptance/reviews/{reviewId:guid}", async (Guid id, Guid reviewId, ReviewResultInput input, HttpContext http,
      TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (!long.TryParse(input.Generation, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var generation) || generation < 1)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await AcceptanceWorkspaceQuery.RecordReviewAsync(db, actor, id, reviewId, input.Status, input.Evidence, input.Conditions, generation, input.ExpectedStatus, http.RequestAborted);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == ErrorCodes.ScopeDenied ? 403 : 400);
    }).WithSummary("Record acceptance specialist review")
      .WithDescription("Records the specialist decision and evidence for this client assessment; success returns no body.");
    WithUiNoContentResponse(recordReview);

    var decision = group.MapPost("/clients/{id:guid}/acceptance/decision", async (Guid id, AcceptanceDecisionInput input, HttpContext http,
      TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (!long.TryParse(input.Generation, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var generation) || generation < 1)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await AcceptanceDecisionService.RecordAsync(db, actor, new(id, null, input.ServiceRoute, input.Decision, input.Rationale, input.Conditions, generation), http.RequestAborted);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == ErrorCodes.ScopeDenied ? 403 : 400);
    }).WithSummary("Record a client acceptance decision")
      .WithDescription("Records the submitted client acceptance decision; success returns no body.");
    WithUiNoContentResponse(decision);

    var continuance = group.MapPost("/clients/{id:guid}/acceptance/continuance", async (Guid id, ContinuanceInput input, HttpContext http,
      TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (!long.TryParse(input.Generation, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var generation) || generation < 1)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await AcceptanceChecklistService.StartContinuanceAsync(db, actor, id, http.RequestAborted, generation);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == ErrorCodes.ScopeDenied ? 403 : 400);
    }).WithSummary("Start a client continuance assessment")
      .WithDescription("Starts the next client acceptance evaluation generation; success returns no body.");
    WithUiNoContentResponse(continuance);

    var uploadQuestionEvidence = group.MapPost("/clients/{id:guid}/acceptance/answers/{code}/evidence",
      async (Guid id, string code, HttpContext http, TrustedActorResolver resolver, IAntiforgery csrf,
        IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        var upload = await ReadUploadAsync(http, "file", AcceptanceQuestionEvidenceService.MaxFileBytes);
        if (upload is null) return Results.Json(new { code = "acceptance.evidence.invalid" }, statusCode: 400);
        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var serviceRoute = form["serviceRoute"].ToString();
        var opportunityText = form["opportunityId"].ToString();
        var engagementText = form["engagementId"].ToString();
        if (opportunityText.Length > 0 && !Guid.TryParse(opportunityText, out _) ||
            engagementText.Length > 0 && !Guid.TryParse(engagementText, out _))
          return Results.Json(new { code = "request.invalid" }, statusCode: 400);
        Guid? opportunityId = Guid.TryParse(opportunityText, out var parsedOpportunity) ? parsedOpportunity : null;
        Guid? engagementId = Guid.TryParse(engagementText, out var parsedEngagement) ? parsedEngagement : null;
        if (!Guid.TryParse(form["requestId"].ToString(), out var requestId) || requestId == Guid.Empty ||
            !long.TryParse(form["generation"], System.Globalization.NumberStyles.None,
              System.Globalization.CultureInfo.InvariantCulture, out var generation) || generation < 1 ||
            !long.TryParse(form["evidenceRevision"], System.Globalization.NumberStyles.None,
              System.Globalization.CultureInfo.InvariantCulture, out var evidenceRevision) || evidenceRevision < 0)
          return Results.Json(new { code = "request.invalid" }, statusCode: 400);
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await AcceptanceQuestionEvidenceService.UploadAsync(db, actor, id, code, generation,
          evidenceRevision, requestId, upload.Value.Name, upload.Value.Content, http.RequestAborted,
          serviceRoute, opportunityId, engagementId);
        if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
          return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode },
          statusCode: StatusFor(result.ErrorCode));
      })
      .WithMetadata(new ApiRateClassAttribute(ApiRateClass.FileUpload))
      .Accepts<AcceptanceQuestionEvidenceUploadForm>("multipart/form-data")
      .WithUiResponse<UiIdentifierResponse>(includeConflict: true, includePayloadTooLarge: true)
      .WithSummary("Attach a document or image to an acceptance question")
      .WithDescription("Stores an immutable, client-scoped evidence revision for the current question and evaluation generation.");

    var skipQuestionEvidence = group.MapPost("/clients/{id:guid}/acceptance/answers/{code}/evidence/skip",
      async (Guid id, string code, AcceptanceQuestionEvidenceSkipInput input, HttpContext http,
        TrustedActorResolver resolver, IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        try { await csrf.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
        if (input.RequestId == Guid.Empty ||
            !long.TryParse(input.Generation, System.Globalization.NumberStyles.None,
              System.Globalization.CultureInfo.InvariantCulture, out var generation) || generation < 1 ||
            !long.TryParse(input.EvidenceRevision, System.Globalization.NumberStyles.None,
              System.Globalization.CultureInfo.InvariantCulture, out var evidenceRevision) || evidenceRevision < 0)
          return Results.Json(new { code = "request.invalid" }, statusCode: 400);
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await AcceptanceQuestionEvidenceService.SkipAsync(db, actor, id, code, generation,
          evidenceRevision, input.RequestId, input.Reason, http.RequestAborted,
          input.ServiceRoute, input.OpportunityId, input.EngagementId);
        if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
          return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode },
          statusCode: StatusFor(result.ErrorCode));
      });
    WithUiNoContentResponse(skipQuestionEvidence);
    skipQuestionEvidence.WithSummary("Defer required acceptance evidence")
      .WithDescription("Retains a historical explicit deferral for compatibility. Question attachments are optional.");

    var downloadQuestionEvidence = group.MapGet("/clients/{id:guid}/acceptance/evidence/{evidenceId:guid}",
      async (Guid id, Guid evidenceId, HttpContext http, TrustedActorResolver resolver,
        IDbContextFactory<AuditSphereDbContext> factory) =>
      {
        var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
        if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
        var result = await AcceptanceQuestionEvidenceService.DownloadAsync(db, actor, id, evidenceId, http.RequestAborted);
        if (!result.Succeeded) return Results.Json(new { code = result.ErrorCode },
          statusCode: StatusFor(result.ErrorCode));
        if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
          return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
        var evidence = result.Value!;
        http.Response.Headers["X-Content-Type-Options"] = "nosniff";
        http.Response.Headers["Content-Security-Policy"] = "sandbox";
        var preview = http.Request.Query["preview"] == "true" && evidence.CanPreview;
        return Results.File(evidence.Content, evidence.ContentType, preview ? null : evidence.FileName, enableRangeProcessing: false);
      })
      .Produces<Stream>(StatusCodes.Status200OK, "application/pdf", AcceptanceEvidenceFile.Doc, AcceptanceEvidenceFile.Docx, AcceptanceEvidenceFile.Jpeg, AcceptanceEvidenceFile.Png)
      .Produces<UiCodeErrorResponse>(StatusCodes.Status401Unauthorized, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .WithSummary("Download acceptance-question evidence")
      .WithDescription("Returns one retained document or image only after rechecking internal client authorization and its content hash.");
  }
}
