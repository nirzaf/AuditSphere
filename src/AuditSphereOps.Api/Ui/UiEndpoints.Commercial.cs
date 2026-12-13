using System.Globalization;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Infrastructure.Persistence;
using AuditSphereOps.Api.Authentication;
using AuditSphereOps.Api.HttpBoundary;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Api.Ui;

public static partial class UiEndpoints
{
  public sealed record OpportunityInput(Guid RequestId, string ServiceRoute, string EntityScope,
    string PeriodStart, string PeriodEnd, string? ExpectedFee = null, string? Currency = null,
    string? ProspectiveLegalName = null, bool EntityScopeConfirmed = false,
    string? ProspectiveRegistrationNumber = null, string? ProspectiveJurisdiction = null);
  public sealed record UnlistedServiceRouteInput(Guid RequestId, string RequestedServiceName,
    string ServiceSummary, string ProspectiveLegalName, string? ProspectiveRegistrationNumber,
    string? ProspectiveJurisdiction, string EntityScope, string PeriodStart, string PeriodEnd);
  public sealed record UnlistedServiceRouteDecisionInput(Guid RequestId, string Decision, string Rationale);
  public sealed record LeadInput(Guid RequestId, string Name, string Source, string? ContactName, string? ContactEmail);
  public sealed record ProposalResponseInput(string Decision, string? Reason, string? OfferSha256 = null,
    string? RespondentName = null, string? RespondentEmail = null, string? EvidenceReference = null, string? Channel = null);
  public sealed record ProposalRevisionInput(string ExpectedRevision, string ServiceProfile, string Scope,
    string Exclusions, string Deliverables, string Dependencies, string Fee, string Currency,
    string PeriodStart, string PeriodEnd, Guid? RequestId = null, string? Timeline = null);
  private static void MapCommercialEndpoints(RouteGroupBuilder group)
  {
    group.MapGet("/leads/{id:guid}", async (Guid id, DateTimeOffset? historyBeforeOccurredAt,
      Guid? historyBeforeId, DateTimeOffset? opportunityBeforeCreatedAt, Guid? opportunityBeforeId,
      HttpContext http, TrustedActorResolver resolver,
      IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      if (historyBeforeOccurredAt.HasValue != historyBeforeId.HasValue || historyBeforeId == Guid.Empty ||
          opportunityBeforeCreatedAt.HasValue != opportunityBeforeId.HasValue || opportunityBeforeId == Guid.Empty)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await CommercialWorkspaceQuery.LeadAsync(db, actor, id,
        historyBeforeOccurredAt, historyBeforeId, http.RequestAborted,
        opportunityBeforeCreatedAt, opportunityBeforeId);
      if (!result.Succeeded) return Results.Json(new { code = result.ErrorCode }, statusCode: 403);
      if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
        return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      return Results.Ok(result.Value);
    })
      .Produces<LeadWorkspace>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/leads/{id:guid}/opportunities", async (Guid id, OpportunityInput input,
      HttpContext http, TrustedActorResolver resolver, IAntiforgery csrf,
      IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (input.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(input.ServiceRoute) || input.ServiceRoute.Length > 100
        || string.IsNullOrWhiteSpace(input.EntityScope) || input.EntityScope.Length > 10000
        || input.PeriodStart is null || input.PeriodStart.Length != 10 || input.PeriodEnd is null || input.PeriodEnd.Length != 10
        || input.ExpectedFee is not null || input.Currency is not null ||
        string.IsNullOrWhiteSpace(input.ProspectiveLegalName) || input.ProspectiveLegalName.Length > 300 ||
        (input.ProspectiveRegistrationNumber?.Length > 64) || (input.ProspectiveJurisdiction?.Length > 100) ||
        !input.EntityScopeConfirmed)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        new(id, input.ServiceRoute, input.EntityScope, input.PeriodStart, input.PeriodEnd, null, null,
          OwnerUserId: actor.UserId, RequestId: input.RequestId, ProspectiveLegalName: input.ProspectiveLegalName,
          EntityScopeConfirmed: input.EntityScopeConfirmed, ProspectiveRegistrationNumber: input.ProspectiveRegistrationNumber,
          ProspectiveJurisdiction: input.ProspectiveJurisdiction), http.RequestAborted);
      return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
    })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/leads/{id:guid}/unlisted-service-requests", async (Guid id, UnlistedServiceRouteInput input,
      HttpContext http, TrustedActorResolver resolver, IAntiforgery csrf,
      IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (input.RequestId == Guid.Empty || input.RequestedServiceName is null || input.RequestedServiceName.Length > 100 ||
          input.ServiceSummary is null || input.ServiceSummary.Length > 4000 || input.ProspectiveLegalName is null ||
          input.ProspectiveLegalName.Length > 300 || input.ProspectiveRegistrationNumber?.Length > 64 ||
          input.ProspectiveJurisdiction?.Length > 100 || input.EntityScope is null || input.EntityScope.Length > 10000 ||
          input.PeriodStart is null || input.PeriodStart.Length != 10 || input.PeriodEnd is null || input.PeriodEnd.Length != 10)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await UnlistedServiceRouteRequestService.CreateAsync(db, actor,
        new(input.RequestId, id, input.RequestedServiceName, input.ServiceSummary, input.ProspectiveLegalName,
          input.ProspectiveRegistrationNumber, input.ProspectiveJurisdiction, input.EntityScope, input.PeriodStart,
          input.PeriodEnd), http.RequestAborted);
      if (result.Succeeded) return Results.Ok(new { id = result.Value });
      var status = result.ErrorCode == "scope.denied" ? 403 :
        result.ErrorCode == ErrorCodes.IdempotencyConflict ? 409 : 400;
      return Results.Json(new { code = result.ErrorCode }, statusCode: status);
    })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status409Conflict, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/unlisted-service-requests/{id:guid}/decision", async (Guid id,
      UnlistedServiceRouteDecisionInput input, HttpContext http, TrustedActorResolver resolver,
      IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (input.RequestId == Guid.Empty || input.Decision is null || input.Decision.Length > 30 ||
          input.Rationale is null || input.Rationale.Length > 2000)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await UnlistedServiceRouteRequestService.DecideAsync(db, actor,
        new(input.RequestId, id, input.Decision, input.Rationale), http.RequestAborted);
      if (result.Succeeded) return Results.Ok(new { id = result.Value });
      var status = result.ErrorCode == "scope.denied" ? 403 :
        result.ErrorCode is ErrorCodes.IdempotencyConflict or ErrorCodes.ProtectedState or ErrorCodes.GateBlocked ? 409 : 400;
      return Results.Json(new { code = result.ErrorCode }, statusCode: status);
    })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status409Conflict, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/opportunities/{id:guid}/proposals", async (Guid id, ProposalRevisionInput input,
      HttpContext http, TrustedActorResolver resolver, IAntiforgery csrf,
      IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (!long.TryParse(input.ExpectedRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
        || revision < 0 || !decimal.TryParse(input.Fee, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var fee)
        || string.IsNullOrWhiteSpace(input.ServiceProfile) || input.ServiceProfile.Length > 100
        || string.IsNullOrWhiteSpace(input.Scope) || input.Scope.Length > 10000
        || input.Exclusions is null || input.Exclusions.Length > 10000
        || string.IsNullOrWhiteSpace(input.Deliverables) || input.Deliverables.Length > 10000
        || input.Dependencies is null || input.Dependencies.Length > 10000
        || (input.Timeline?.Length ?? 0) > PracticeCrmService.MaxProposalTimelineLength
        || input.RequestId == Guid.Empty
        || input.Currency is null || input.Currency.Length != 3
        || input.PeriodStart is null || input.PeriodStart.Length != 10
        || input.PeriodEnd is null || input.PeriodEnd.Length != 10)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeCrmService.ReviseProposalAsync(db, actor,
        new(id, input.ServiceProfile, input.Scope, input.Exclusions, input.Deliverables, input.Dependencies,
          fee, input.Currency, input.PeriodStart, input.PeriodEnd, revision, input.RequestId, input.Timeline ?? string.Empty), http.RequestAborted);
      if (result.Succeeded) return Results.Ok(new { id = result.Value });
      var status = result.ErrorCode == ErrorCodes.IdempotencyConflict ? 409 : 400;
      return Results.Json(new { code = result.ErrorCode }, statusCode: status);
    })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status409Conflict, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapGet("/proposals/{id:guid}", async (Guid id, HttpContext http, TrustedActorResolver resolver,
      IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await CommercialWorkspaceQuery.ProposalAsync(db, actor, id, http.RequestAborted);
      if (!result.Succeeded) return Results.Json(new { code = result.ErrorCode }, statusCode: 403);
      if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
        return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      return Results.Ok(result.Value);
    })
      .Produces<ProposalWorkspace>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/proposals/{id:guid}/review", async (Guid id, HttpContext http, TrustedActorResolver resolver,
      IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeCrmService.ApproveProposalAsync(db, actor, id, http.RequestAborted);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
    })
      .Produces(StatusCodes.Status204NoContent)
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/proposals/{id:guid}/sent", async (Guid id, HttpContext http, TrustedActorResolver resolver,
      IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeCrmService.SendProposalAsync(db, actor, id, http.RequestAborted);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
    })
      .Produces(StatusCodes.Status204NoContent)
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/proposals/{id:guid}/response", async (Guid id, ProposalResponseInput input, HttpContext http, TrustedActorResolver resolver,
      IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeCrmService.RecordProposalResponseAsync(db, actor, id,
        new(input.Decision, input.Reason, input.OfferSha256, input.RespondentName, input.RespondentEmail, input.EvidenceReference, input.Channel),
        http.RequestAborted);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
    })
      .Produces(StatusCodes.Status204NoContent)
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    group.MapGet("/leads", async (string? search, int? page, string? status, string? source, string? owner, HttpContext http,
      TrustedActorResolver resolver, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeLeadQuery.PageAsync(db, actor, search, page ?? 0,
        filter: new PracticeLeadFilter(NullIfEmpty(status), NullIfEmpty(source), NullIfEmpty(owner)), ct: http.RequestAborted);
      if (!result.Succeeded) return Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "request.invalid" ? 400 : 403);
      if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
        return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      return Results.Ok(result.Value);
    })
      .Produces<PracticeLeadPage>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapGet("/pipeline", async (string? owner, string? service, string? currency, Guid? clientId, string? stage,
      DateTimeOffset? beforeCreatedAt, Guid? beforeId, HttpContext http, TrustedActorResolver resolver,
      IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      if (stage is null != beforeCreatedAt is null || beforeCreatedAt is null != beforeId is null)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await CommercialPipelineQuery.GetAsync(db, actor,
        new CommercialPipelineFilter(NullIfEmpty(owner), NullIfEmpty(service), NullIfEmpty(currency), clientId),
        stage is null ? null : new CommercialPipelineCursor(stage, beforeCreatedAt!.Value, beforeId!.Value), ct: http.RequestAborted);
      if (!result.Succeeded) return Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "request.invalid" ? 400 : 403);
      if (await resolver.ResolveAsync(http.User, http.RequestAborted) is null)
        return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      return Results.Ok(result.Value);
    })
      .Produces<CommercialPipeline>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/leads", async (LeadInput input, HttpContext http, TrustedActorResolver resolver,
      IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      if (input.RequestId == Guid.Empty || input.Name?.Length > 200 || input.Source?.Length > 200
        || input.ContactName?.Length > 200 || input.ContactEmail?.Length > 254)
        return Results.Json(new { code = "request.invalid" }, statusCode: 400);
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeCrmService.CreateLeadAsync(db, actor,
        new(input.Name!, input.Source!, input.ContactName, input.ContactEmail, actor.UserId, RequestId: input.RequestId), http.RequestAborted);
      return result.Succeeded ? Results.Ok(new { id = result.Value }) : Results.Json(new { code = result.ErrorCode },
        statusCode: result.ErrorCode == AuditSphereOps.Domain.Shared.ErrorCodes.IdempotencyConflict ? 409 : 400);
    })
      .Produces<UiIdentifierResponse>(StatusCodes.Status200OK, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status409Conflict, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
    group.MapPost("/leads/{id:guid}/qualify", async (Guid id, HttpContext http, TrustedActorResolver resolver,
      IAntiforgery csrf, IDbContextFactory<AuditSphereDbContext> factory) =>
    {
      var actor = await resolver.ResolveAsync(http.User, http.RequestAborted);
      if (actor is null) return Results.Json(new { code = "session.unavailable" }, statusCode: 401);
      try { await csrf.ValidateRequestAsync(http); }
      catch (AntiforgeryValidationException) { return Results.Json(new { code = "csrf.invalid" }, statusCode: 403); }
      await using var db = await factory.CreateDbContextAsync(http.RequestAborted);
      var result = await PracticeCrmService.QualifyLeadAsync(db, actor, id, http.RequestAborted);
      return result.Succeeded ? Results.NoContent() : Results.Json(new { code = result.ErrorCode }, statusCode: result.ErrorCode == "scope.denied" ? 403 : 400);
    })
      .Produces(StatusCodes.Status204NoContent)
      .Produces<UiCodeErrorResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiCodeErrorResponse>(StatusCodes.Status403Forbidden, "application/json")
      .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable, "application/json");
  }
}
