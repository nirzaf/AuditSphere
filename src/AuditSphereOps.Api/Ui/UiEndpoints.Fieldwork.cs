using AuditSphereOps.Application.Audit;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Shared;
using Microsoft.EntityFrameworkCore;

namespace AuditSphereOps.Api.Ui;

public static partial class UiEndpoints
{
  public sealed record SamplingRunCreatedResponse(int SelectedCount, int PopulationCount, decimal CoveragePercent,
    Guid SelectionId, string PreviewDigest);

  public sealed record ApplicabilityInput(string Decision, string? Rationale, int ExpectedApplicabilityRevision,
    int ExpectedDefinitionRevision, Guid CommandId, Guid? ProposalDecisionId);
  public sealed record ProcedureRiskInput(Guid? RiskId);
  public sealed record TailorProcedureInput(string Title, string CustomWording, string? Rationale,
    int ExpectedDefinitionRevision, Guid CommandId);
  public sealed record SubmitProcedureResultInput(long? ExpectedInputGeneration, string WorkPerformed, string? StructuredResultJson, string[]? EvidenceReferences, string Conclusion);
  public sealed record ReviewProcedureResultInput(string Decision, string? Comment);
  public sealed record ProcedureCommandInput(Guid RequestId, string Action, int ExpectedDefinitionRevision,
    long ExpectedInputGeneration, long ExpectedResultRevision, Guid? ResultId, string? WorkPerformed,
    string? StructuredResultJson, string[]? EvidenceReferences, string? Conclusion, string? Decision,
    string? Comment, bool Reviewed, string? ExpectedRequestHash,
    IReadOnlyList<ProcedureEvidenceSelection>? EvidenceSelections = null);

  private static ProcedureCommandRequest ProcedureCommand(ProcedureCommandInput input) => new(
    input.RequestId, input.Action ?? "", input.ExpectedDefinitionRevision, input.ExpectedInputGeneration,
    input.ExpectedResultRevision, input.ResultId, input.WorkPerformed, input.StructuredResultJson,
    input.EvidenceReferences, input.Conclusion, input.Decision, input.Comment, input.Reviewed, input.ExpectedRequestHash,
    input.EvidenceSelections);
  public sealed record AggregateConclusionInput(string Conclusion);
  public sealed record SamplingInput(Guid ProcedureId, Guid ScheduleId, string Method, string? Interval, string? KeyItemThreshold, int? SampleSize, int? Seed,
    string Rationale, string[]? AttributeFields = null, string? ExpectedPreviewDigest = null);
  public sealed record SelectionReviewInput(string Decision, string? Comment);
  public sealed record SamplingItemTestInput(string WorkPerformed, string[]? EvidenceReferences, string Result, string? ExceptionAmount,
    string? ContradictoryEvidence, string? FollowUp);
  public sealed record SamplingItemTestReviewInput(string Decision, string? Comment);
  public sealed record CutOffTestInput(string PeriodEndDate, string TransactionDate, string? DocumentDate,
    string? ShipReceiveDate, string WorkPerformed, string[]? EvidenceReferences, long ExpectedRevision);
  public sealed record SubsequentMatchInput(string MatchedAmount, string SubsequentSourceReference,
    string? SubsequentDate, string EvidenceReference, string? UnmatchedReason, long ExpectedRevision);
  public sealed record EvidenceLinkInput(Guid UploadIntentId, string? Note);
  public sealed record PhysicalItemInput(string FileIndex, string BoxReference, string Description, string Location);
  public sealed record PhysicalLinkInput(Guid ProcedureId);
  public sealed record PhysicalMoveInput(string ToLocation);
  public sealed record AdHocInput(string Title, string Wording, string Reason, string? SectionTitle);
  public sealed record EditAdHocProcedureHttpInput(string Wording);
  public sealed record ReviewNoteInput(Guid ResultId, string Field, string Excerpt, string Body);
  public sealed record ReviewNoteEventInput(string Kind, string? Body);
  public sealed record AdoptProgramInput(Guid ProgramVersionId, string SourceHash, string ContentDigest, Guid? ExpectedAdoptionId);

  private static void MapFieldworkEndpoints(RouteGroupBuilder group)
  {
    MapScheduleSourceIntakeEndpoints(group);
    MapBankReconciliationInspectionEndpoints(group);
    UiEndpointContractMetadata.WithUiResponse<ManagerReviewSummary>(group.MapGet("/engagements/{id:guid}/manager-review", (Guid id, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => ManagerReviewSummaryQuery.GetAsync(db, actor, id, ct))));
    UiEndpointContractMetadata.WithUiResponse<AuditFieldworkWorkspace>(group.MapGet("/engagements/{id:guid}/fieldwork", (Guid id, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AuditFieldworkWorkspaceQuery.GetAsync(db, actor, id, ct))));
    group.MapGet("/engagements/{id:guid}/fieldwork/investigations", (Guid id, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AuditFieldworkWorkspaceQuery.InvestigationsAsync(db, actor, id,
        http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("WorkflowExperience:Enabled"), ct)))
      .WithDescription("Returns bounded investigation suggestions from exact-scope recorded evidence without changing audit records.")
      .WithUiResponse<AuditInvestigationPage>();
    UiEndpointContractMetadata.WithUiResponse<EngagementProgramOptionsView>(group.MapGet("/engagements/{id:guid}/fieldwork/program-options", (Guid id, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => EngagementAuditProgramQuery.GetOptionsAsync(db, actor, id, ct))));
    UiEndpointContractMetadata.WithUiResponse<ProcedureReviewWorkspace>(group.MapGet("/procedures/{id:guid}/review", (Guid id, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AuditFieldworkWorkspaceQuery.ProcedureAsync(db, actor, id, ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<bool>>(group.MapPost("/procedures/{id:guid}/tailor", (Guid id, TailorProcedureInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditProgramService.TailorProcedureAsync(db, actor,
        new TailorProcedureRequest(id, i.Title ?? "", i.CustomWording ?? "", i.Rationale, i.ExpectedDefinitionRevision, i.CommandId), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<Guid>>(group.MapPost("/procedures/{id:guid}/workpaper", (Guid id, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditProgramService.GetOrCreateWorkpaperAsync(db, actor, id, ct))));
    // Legacy direct mutation routes fail closed. Every submission/review must use the exact
    // preview, assent and receipt path below so a lost response can recover its original outcome.
    group.MapPost("/procedures/{id:guid}/results", (Guid id, SubmitProcedureResultInput i, HttpContext http) =>
      Task.FromResult(Invalid("Use the procedure command preview and actions routes; direct result writes are no longer accepted.")))
      .Produces<UiFailureResponse>(StatusCodes.Status400BadRequest);
    group.MapPost("/procedure-results/{id:guid}/review", (Guid id, ReviewProcedureResultInput i, HttpContext http) =>
      Task.FromResult(Invalid("Use the procedure command preview and actions routes; direct review writes are no longer accepted.")))
      .Produces<UiFailureResponse>(StatusCodes.Status400BadRequest);
    UiEndpointContractMetadata.WithUiResponse<ProcedureCommandState>(group.MapGet("/procedures/{id:guid}/commands/state", (Guid id, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AuditProcedureCommandWorkspace.StateAsync(db, actor, id, ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<ProcedureCommandPreview>>(group.MapPost("/procedures/{id:guid}/commands/preview", (Guid id, ProcedureCommandInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditProcedureCommandWorkspace.PreviewAsync(db, actor, id, ProcedureCommand(i), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<ProcedureCommandReceiptView>>(group.MapPost("/procedures/{id:guid}/commands/actions", (Guid id, ProcedureCommandInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditProcedureCommandWorkspace.ExecuteAsync(db, actor, id, ProcedureCommand(i),
        http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("WorkflowExperience:Enabled"), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<ProcedureCommandLookup>(group.MapGet("/procedures/{id:guid}/commands/receipts/{requestId:guid}", (Guid id, Guid requestId, string? requestHash, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AuditProcedureCommandWorkspace.LookupAsync(db, actor, id, requestId, requestHash, ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<EngagementAuditProgramResult>>(group.MapPost("/engagements/{id:guid}/fieldwork/program", (Guid id, AdoptProgramInput input, HttpContext http) =>
      string.IsNullOrWhiteSpace(input.SourceHash) || string.IsNullOrWhiteSpace(input.ContentDigest)
        ? Task.FromResult(Invalid("Refresh and submit the exact published programme source and content identities."))
        : CommandAsync(http, (db, actor, ct) => AuditFieldworkWorkspaceQuery.AdoptPublishedAsync(db, actor,
          new AdoptAuditProgramRequest(id, input.ProgramVersionId, input.SourceHash, input.ContentDigest, input.ExpectedAdoptionId), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<ProcedureApplicabilityResult>>(group.MapPost("/procedures/{id:guid}/applicability", (Guid id, ApplicabilityInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditProgramService.DecideApplicabilityAsync(db, actor,
        new DecideProcedureApplicabilityRequest(id, i.Decision ?? "", i.Rationale, i.ExpectedApplicabilityRevision,
          i.ExpectedDefinitionRevision, i.CommandId, i.ProposalDecisionId), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<bool>>(group.MapPost("/procedures/{id:guid}/risk", (Guid id, ProcedureRiskInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditProgramService.LinkRiskAsync(db, actor, id, i.RiskId, ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<AreaAssessmentValue>>(group.MapPost("/engagements/{id:guid}/fieldwork/aggregate", (Guid id, AggregateConclusionInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.RecordAreaAssessmentAsync(db, actor, new RecordAreaAssessmentRequest(id, null, AuditAreaCodes.AuditDifferences,
        AuditAreaAssessmentKinds.AggregateDifferences, "audit-differences-aggregate.v1", "{}", null, null, null, null, null, null, null, ["aggregate-difference-schedule"], i.Conclusion ?? ""), ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<bool>>(group.MapPost("/area-assessments/{id:guid}/review", (Guid id, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.ReviewAreaAssessmentAsync(db, actor, new ReviewAreaAssessmentRequest(id, AuditAreaAssessmentStatuses.Reviewed, null), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<SamplingPreviewView>>(group.MapPost("/engagements/{id:guid}/fieldwork/sampling/preview", (Guid id, SamplingInput i, HttpContext http) =>
    {
      decimal? interval = TryDecimal(i.Interval, out var iv) ? iv : null, key = TryDecimal(i.KeyItemThreshold, out var k) ? k : null;
      if ((!string.IsNullOrWhiteSpace(i.Interval) && interval is null) || (!string.IsNullOrWhiteSpace(i.KeyItemThreshold) && key is null))
        return Task.FromResult(Invalid("Enter the interval and key-item threshold as numbers."));
      return CommandAsync(http, async (db, actor, ct) =>
      {
        var r = await AuditFieldworkService.PreviewSamplingAsync(db, actor, new RunSamplingRequest(id, i.ProcedureId, i.ScheduleId, i.Method,
          interval, key, i.SampleSize, i.Seed, i.Rationale ?? "", i.AttributeFields), ct);
        return r.Succeeded
          ? CommandResult<object>.Ok(r.Value!)
          : CommandResult<object>.Fail(r.ErrorCode!, r.Message!);
      });
    }));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<SamplingRunCreatedResponse>>(group.MapPost("/engagements/{id:guid}/fieldwork/sampling", (Guid id, SamplingInput i, HttpContext http) =>
    {
      decimal? interval = TryDecimal(i.Interval, out var iv) ? iv : null, key = TryDecimal(i.KeyItemThreshold, out var k) ? k : null;
      if ((!string.IsNullOrWhiteSpace(i.Interval) && interval is null) || (!string.IsNullOrWhiteSpace(i.KeyItemThreshold) && key is null))
        return Task.FromResult(Invalid("Enter the interval and key-item threshold as numbers."));
      return CommandAsync(http, async (db, actor, ct) =>
      {
        var r = await AuditFieldworkService.RunSamplingAsync(db, actor, new RunSamplingRequest(id, i.ProcedureId, i.ScheduleId, i.Method,
          interval, key, i.SampleSize, i.Seed, i.Rationale ?? "", i.AttributeFields, i.ExpectedPreviewDigest), ct);
        return r.Succeeded
          ? CommandResult<object>.Ok(new { r.Value!.Run.SelectedCount, r.Value.Run.PopulationCount, r.Value.Run.CoveragePercent,
            selectionId = r.Value.Run.SelectionId, previewDigest = r.Value.Run.PreviewDigest })
          : CommandResult<object>.Fail(r.ErrorCode!, r.Message!);
      });
    }), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<SampleSetView>(group.MapGet("/selections/{id:guid}/sample-set", (Guid id, int? page, int? pageSize, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AuditSamplingService.GetSampleSetAsync(db, actor, id, page ?? 1, pageSize ?? 100, ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<SelectionValue>>(group.MapPost("/selections/{id:guid}/review", (Guid id, SelectionReviewInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.ReviewSelectionAsync(db, actor,
        new ReviewSelectionRequest(id, i.Decision ?? "", i.Comment), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<ItemTestValue>>(group.MapPost("/selection-items/{id:guid}/tests", (Guid id, SamplingItemTestInput i, HttpContext http) =>
    {
      decimal? exceptionAmount = null;
      if (!string.IsNullOrWhiteSpace(i.ExceptionAmount))
      {
        if (!TryDecimal(i.ExceptionAmount, out var parsed)) return Task.FromResult(Invalid("Enter the exception amount as a decimal."));
        exceptionAmount = parsed;
      }
      return CommandAsync(http, (db, actor, ct) => AuditFieldworkService.RecordItemTestAsync(db, actor,
        new RecordItemTestRequest(id, i.WorkPerformed ?? "", i.EvidenceReferences ?? [], i.Result ?? "", exceptionAmount,
          i.ContradictoryEvidence, i.FollowUp), ct));
    }), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<bool>>(group.MapPost("/item-tests/{id:guid}/review", (Guid id, SamplingItemTestReviewInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.ReviewItemTestAsync(db, actor,
        new ReviewItemTestRequest(id, i.Decision ?? "", i.Comment), ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<CutOffTestValue>>(group.MapPost("/selection-items/{id:guid}/cut-off-test", (Guid id, CutOffTestInput i, HttpContext http) =>
    {
      if (!TryDate(i.PeriodEndDate, out var periodEnd)) return Task.FromResult(Invalid("Enter the period-end date in YYYY-MM-DD format."));
      if (!TryDate(i.TransactionDate, out var transactionDate)) return Task.FromResult(Invalid("Enter the transaction date in YYYY-MM-DD format."));
      DateOnly? documentDate = null, shipReceiveDate = null;
      if (!string.IsNullOrWhiteSpace(i.DocumentDate))
      {
        if (!TryDate(i.DocumentDate, out var document)) return Task.FromResult(Invalid("Enter the document date in YYYY-MM-DD format, or leave it blank."));
        documentDate = document;
      }
      if (!string.IsNullOrWhiteSpace(i.ShipReceiveDate))
      {
        if (!TryDate(i.ShipReceiveDate, out var shipReceive)) return Task.FromResult(Invalid("Enter the shipping/receiving date in YYYY-MM-DD format, or leave it blank."));
        shipReceiveDate = shipReceive;
      }
      return CommandAsync(http, (db, actor, ct) => AuditSamplingService.RecordCutOffTestAsync(db, actor,
        new CutOffTestRequest(id, periodEnd, transactionDate, documentDate, shipReceiveDate, i.WorkPerformed ?? "",
          i.EvidenceReferences ?? [], i.ExpectedRevision), ct));
    }), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<SubsequentMatchValue>>(group.MapPost("/selection-items/{id:guid}/subsequent-match", (Guid id, SubsequentMatchInput i, HttpContext http) =>
    {
      if (!TryDecimal(i.MatchedAmount, out var matchedAmount)) return Task.FromResult(Invalid("Enter the matched amount as a decimal."));
      DateOnly? subsequentDate = null;
      if (!string.IsNullOrWhiteSpace(i.SubsequentDate))
      {
        if (!TryDate(i.SubsequentDate, out var subsequent)) return Task.FromResult(Invalid("Enter the subsequent settlement date in YYYY-MM-DD format, or leave it blank."));
        subsequentDate = subsequent;
      }
      return CommandAsync(http, (db, actor, ct) => AuditSamplingService.MatchSubsequentTransactionAsync(db, actor,
        new SubsequentMatchRequest(id, matchedAmount, i.SubsequentSourceReference ?? "", subsequentDate,
          i.EvidenceReference ?? "", i.UnmatchedReason, i.ExpectedRevision), ct));
    }), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<Guid>>(group.MapPost("/procedures/{id:guid}/evidence", (Guid id, EvidenceLinkInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.LinkClientEvidenceAsync(db, actor, id, i.UploadIntentId, i.Note, ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<Guid>>(group.MapPost("/engagements/{id:guid}/fieldwork/physical", (Guid id, PhysicalItemInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.RegisterPhysicalItemAsync(db, actor, id, i.FileIndex ?? "", i.BoxReference ?? "", i.Description ?? "", i.Location ?? "", ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<Guid>>(group.MapPost("/physical-items/{id:guid}/link", (Guid id, PhysicalLinkInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.LinkPhysicalItemAsync(db, actor, i.ProcedureId, id, ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<bool>>(group.MapPost("/physical-items/{id:guid}/move", (Guid id, PhysicalMoveInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.MovePhysicalItemAsync(db, actor, id, i.ToLocation ?? "", "Moved from the fieldwork page", ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<Guid>>(group.MapPost("/engagements/{id:guid}/fieldwork/ad-hoc", (Guid id, AdHocInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => AuditFieldworkService.InsertAdHocProcedureAsync(db, actor, new InsertAdHocProcedureRequest(id, i.Title ?? "", i.Wording ?? "",
        i.Reason ?? "", i.SectionTitle, null), ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<bool>>(group.MapPut("/engagements/{id:guid}/fieldwork/ad-hoc/{procedureId:guid}", (Guid id, Guid procedureId, EditAdHocProcedureHttpInput i, HttpContext http) =>
      id == Guid.Empty || procedureId == Guid.Empty
        ? Task.FromResult(Invalid("Engagement and procedure identities are required."))
        : CommandAsync(http, async (db, actor, ct) =>
        {
          if (await db.AuditProcedures.AsNoTracking().AnyAsync(x => x.FirmId == actor.FirmId && x.Id == procedureId && x.EngagementId != id, ct))
            return CommandResult.Fail(ErrorCodes.ScopeDenied, "Access denied.");
          return await AuditFieldworkService.EditAdHocProcedureAsync(db, actor, procedureId, i?.Wording ?? string.Empty, ct);
        })), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<AuditAreaSummaryView>(group.MapGet("/engagements/{id:guid}/fieldwork/areas/{areaCode}/summary", (Guid id, string areaCode, HttpContext http) =>
      ReadAsync(http, (db, actor, ct) => AuditAreaSummaryQuery.GetAreaSummaryAsync(db, actor, id, areaCode, ct))), includeConflict: true);
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<Guid>>(group.MapPost("/review-notes", (ReviewNoteInput i, HttpContext http) =>
      CommandAsync(http, (db, actor, ct) => ReviewNotesService.AddNoteAsync(db, actor, new AddReviewNoteRequest(i.ResultId, i.Field, i.Excerpt, i.Body), ct))));
    UiEndpointContractMetadata.WithUiResponse<UiValueResponse<bool>>(group.MapPost("/review-notes/{id:guid}/events", (Guid id, ReviewNoteEventInput i, HttpContext http) =>
      i.Kind switch
      {
        "RESOLVED" => CommandAsync(http, (db, actor, ct) => ReviewNotesService.ResolveAsync(db, actor, id, string.IsNullOrWhiteSpace(i.Body) ? "Resolved." : i.Body, ct)),
        "RESPONSE" => CommandAsync(http, (db, actor, ct) => ReviewNotesService.RespondAsync(db, actor, id, i.Body ?? "", ct)),
        _ => Task.FromResult(Invalid("Respond to or resolve the note.")),
      }));
  }
}
