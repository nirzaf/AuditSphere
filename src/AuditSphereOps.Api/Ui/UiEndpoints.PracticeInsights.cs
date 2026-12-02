using AuditSphereOps.Application.Practice;

namespace AuditSphereOps.Api.Ui;

public static partial class UiEndpoints
{
  public sealed record LibraryCreateInput(string Code, string Title, string Category, string Audience, string Body, string SourceReference);
  public sealed record LibraryDraftInput(string Body, string SourceReference, string EffectiveFrom);

  private static RouteHandlerBuilder WithT046Response<T>(this RouteHandlerBuilder endpoint,
    string contentType = "application/json", bool includeConflict = false, bool includeNotFound = false)
  {
    endpoint.Produces<T>(StatusCodes.Status200OK, contentType)
      .Produces<UiFailureResponse>(StatusCodes.Status400BadRequest, "application/json")
      .Produces<UiFailureResponse>(StatusCodes.Status403Forbidden, "application/json");
    if (includeConflict)
      endpoint.Produces<UiFailureResponse>(StatusCodes.Status409Conflict, "application/json");
    if (includeNotFound)
      endpoint.Produces(StatusCodes.Status404NotFound);
    return endpoint;
  }

  private static void MapPracticeInsightEndpoints(RouteGroupBuilder group)
  {
    group.MapGet("/practice/analytics", (string from, string to, Guid? afterEngagementId, int? engagementPageSize, HttpContext http) =>
      TryDate(from, out var f) && TryDate(to, out var t)
        ? ReadAsync(http, (db, actor, ct) => PracticeAnalyticsQuery.GetAsync(db, actor, f, t,
          new PracticeAnalyticsPageRequest(afterEngagementId, engagementPageSize ?? 50), ct))
        : Task.FromResult(Invalid("Choose a from and to date.")))
      .WithT046Response<PracticeAnalyticsView>();
    group.MapGet("/practice/forecasts", (Guid? afterEngagementId, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => PracticeAnalyticsQuery.ForecastAsync(db, actor, afterEngagementId, ct)))
      .WithSummary("Read active engagement profitability forecasts")
      .WithDescription("Estimates effort and costs from approved time, the current planned tasks and recorded staff rates. Creates no accounting records.")
      .WithT046Response<PracticeForecastPage>();

    group.MapUiGet("/library", http => ReadAsync(http, (db, actor, ct) => TechnicalLibraryWorkspaceQuery.CatalogueAsync(db, actor, ct)))
      .WithT046Response<IReadOnlyList<LibraryCatalogueItem>>();
    group.MapGet("/library/search", (string term, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => TechnicalLibraryWorkspaceQuery.SearchAsync(db, actor, term ?? "", ct)))
      .WithT046Response<IReadOnlyList<LibraryHit>>();
    group.MapGet("/library/{id:guid}", (Guid id, int? v, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => TechnicalLibraryWorkspaceQuery.OpenAsync(db, actor, id, v, ct)))
      .WithT046Response<LibraryEntryView>();
    group.MapPost("/library", (LibraryCreateInput input, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => TechnicalLibraryService.CreateAsync(db, actor, input.Code, input.Title, input.Category, input.Audience,
        input.Body, input.SourceReference, DateOnly.FromDateTime(DateTime.UtcNow), ct)))
      .WithT046Response<UiValueResponse<Guid>>(includeConflict: true);
    group.MapPost("/library/{id:guid}/versions", (Guid id, LibraryDraftInput input, HttpContext http) =>
      TryDate(input.EffectiveFrom, out var effective)
        ? CommandAsync(http, (db, actor, ct) => TechnicalLibraryService.DraftVersionAsync(db, actor, id, input.Body, input.SourceReference, effective, ct))
        : Task.FromResult(Invalid("Choose an effective date.")))
      .WithT046Response<UiValueResponse<Guid>>();
    group.MapPost("/library/versions/{versionId:guid}/publish", (Guid versionId, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => TechnicalLibraryService.PublishAsync(db, actor, versionId, ct)))
      .WithT046Response<UiValueResponse<bool>>();
  }
}
