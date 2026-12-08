using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuditSphereOps.Domain.Tests;
using AuditSphereOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using AuditSphereOps.Testing;

namespace AuditSphereOps.Api.Tests;

/// <summary>
/// WU-003: Angular request paths and verbs are compared with the emitted contract, including source-backed
/// variants assembled from route parameters; the HTTP boundary rejects malformed payloads, missing antiforgery
/// proof and out-of-scope routes without a success or server-error response.
/// </summary>
[Trait("CompletionUnit", "WU-003")]
public sealed partial class CompletionContractTraceTests(Xunit.Abstractions.ITestOutputHelper output)
{
  [Fact]
  public void AngularApiCallers_ResolveToEmittedContractPaths()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var templates = contract.RootElement.GetProperty("paths").EnumerateObject()
      .Select(path => path.Name).Where(path => path != "/")
      .Select(path => PathParameter().Replace(path, "*").Trim('/').Split('/')).ToList();

    var callers = 0;
    var unmatched = new List<string>();
    var app = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    foreach (var file in Directory.EnumerateFiles(app, "*.ts", SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts")))
    {
      var lines = File.ReadAllLines(file);
      for (var index = 0; index < lines.Length; index++)
        foreach (Match literal in ApiLiteral().Matches(lines[index]))
        {
          callers++;
          // A nested template literal in a query can end this simple scanner mid-interpolation.
          // Discard only that incomplete trailing expression; path parameters remain validated below.
          var sourceUrl = TrailingPartialInterpolation().Replace(literal.Groups[1].Value, "");
          var url = sourceUrl.Split('?')[0];
          url = TrailingQueryInterpolation().Replace(url, "");     // `${query}` glued to the last segment
          url = Interpolation().Replace(url, "*");
          var isPrefix = url.EndsWith('/');
          // Arrow-function base helpers may put their returned literal on the next line.
          var declaration = index > 0 && lines[index - 1].TrimEnd().EndsWith("=>", StringComparison.Ordinal)
            ? lines[index - 1] + lines[index] : lines[index];
          var segments = url.Trim('/').Split('/');
          // A literal matches a template of equal length, or is the base of a longer one that callers extend.
          if (!templates.Any(template => template.Length >= segments.Length && segments.Zip(template).All(pair => SegmentMatches(pair.First, pair.Second))
              && (isPrefix || template.Length == segments.Length || IsBaseUrl(declaration))))
            unmatched.Add($"{Path.GetRelativePath(root, file)}:{index + 1} {url}");
        }
    }
    output.WriteLine($"Angular API literals: {callers}; contract paths: {templates.Count}; unmatched: {unmatched.Count}");
    Assert.True(callers > 400, $"Only {callers} Angular API literals found; the trace would be vacuous.");
    Assert.True(unmatched.Count == 0, string.Join(Environment.NewLine, unmatched));
  }

  [Fact]
  public void AngularDirectHttpCalls_UseEmittedContractOperations()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var operations = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    foreach (var path in contract.RootElement.GetProperty("paths").EnumerateObject())
    {
      var normalizedPath = ContractOperationPath().Replace(path.Name, "*").TrimEnd('/');
      if (!operations.TryGetValue(normalizedPath, out var verbs))
        operations[normalizedPath] = verbs = new(StringComparer.OrdinalIgnoreCase);
      foreach (var operation in path.Value.EnumerateObject())
        if (operation.Name is "get" or "post" or "put" or "patch" or "delete") verbs.Add(operation.Name);
    }

    var checkedCalls = 0;
    var dynamicFragments = 0;
    var mismatches = new List<string>();
    var app = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    foreach (var file in Directory.EnumerateFiles(app, "*.ts", SearchOption.AllDirectories).Where(f => !f.EndsWith(".spec.ts")))
    {
      var source = File.ReadAllText(file);
      foreach (Match call in DirectHttpCall().Matches(source))
      {
        var path = DirectRequestPath(source, call);
        // A path/path-prefix variable can represent several operations. Those values are checked
        // explicitly by AngularDynamicRouteVariants_ResolveToEmittedContractOperations.
        if (path.Contains("**", StringComparison.Ordinal))
        {
          dynamicFragments++;
          continue;
        }

        var verb = call.Groups["verb"].Value;
        checkedCalls++;
        var line = source[..call.Index].Count(character => character == '\n') + 1;
        if (!operations.TryGetValue(path, out var allowedVerbs) || !allowedVerbs.Contains(verb))
          mismatches.Add($"{Path.GetRelativePath(root, file)}:{line} {verb.ToUpperInvariant()} {path}");
      }
    }

    output.WriteLine($"Angular direct API calls checked: {checkedCalls}; dynamic route fragments checked separately: {dynamicFragments}; verb/path mismatches: {mismatches.Count}");
    if (mismatches.Count > 0) output.WriteLine(string.Join(Environment.NewLine, mismatches));
    Assert.Equal(164, checkedCalls);
    Assert.Equal(12, dynamicFragments);
    Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
  }

  [Fact]
  public void AngularDynamicRouteVariants_ResolveToEmittedContractOperations()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var operations = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    foreach (var path in contract.RootElement.GetProperty("paths").EnumerateObject())
    {
      var normalizedPath = ContractOperationPath().Replace(path.Name, "*").TrimEnd('/');
      if (!operations.TryGetValue(normalizedPath, out var verbs))
        operations[normalizedPath] = verbs = new(StringComparer.OrdinalIgnoreCase);
      foreach (var operation in path.Value.EnumerateObject())
        if (operation.Name is "get" or "post" or "put" or "patch" or "delete") verbs.Add(operation.Name);
    }

    var app = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    var variants = new (string File, string Verb, string Path, string SourceMarker)[]
    {
      ("features/clients/engagement-create.ts", "GET", "/api/ui/clients/*/annual-engagement/*", "`/api/ui/clients/${this.id()}/annual-engagement/${this.annualSourceId()}`"),
      ("features/clients/engagement-create.ts", "GET", "/api/ui/clients/*/engagement-creation", "return this.id() ? '/api/ui/clients/' + this.id() + '/engagement-creation' : null;"),
      ("features/clients/engagement-create.ts", "POST", "/api/ui/clients/*/engagement-creation/preview", "this.api.command(this.base() + '/preview', r)"),
      ("features/clients/engagement-create.ts", "POST", "/api/ui/clients/*/engagement-creation", "this.api.command(this.base()!, {"),
      ("features/clients/engagement-create.ts", "GET", "/api/ui/clients/*/engagement-creation/receipts/*", "this.base() + '/receipts/' + p.requestId"),
      ("core/workspace-context.ts", "GET", "/api/ui/accounting/packages/*", "'accounting/packages'"),
      ("core/workspace-context.ts", "GET", "/api/ui/audit/workpapers/*", "'audit/workpapers'"),
      ("core/workspace-context.ts", "GET", "/api/ui/audit/populations/*", "'audit/populations'"),
      ("core/workspace-context.ts", "GET", "/api/ui/findings/*", "'findings'"),
      ("core/workspace-context.ts", "GET", "/api/ui/reviews/*", "'reviews'"),
      ("core/workspace-context.ts", "GET", "/api/ui/records/archives/*", "'records/archives'"),
      ("features/accounting/sales-invoice-workflow.ts", "POST", "/api/ui/accounting/clients/*/sales-invoices/*/credit-notes", "`/sales-invoices/${p.invoice}/credit-notes`"),
      ("features/accounting/sales-invoice-workflow.ts", "POST", "/api/ui/accounting/clients/*/sales-credit-note-reviews", "'/sales-credit-note-reviews'"),
      ("features/accounting/account-roles.ts", "POST", "/api/ui/accounting/clients/*/account-roles", "this.command('/account-roles'"),
      ("features/accounting/account-roles.ts", "POST", "/api/ui/accounting/clients/*/account-roles/*/review", "`/account-roles/${c.id}/review`"),
      ("features/accounting/charts.ts", "POST", "/api/ui/accounting/clients/*/charts", "this.mutate('/charts'"),
      ("features/accounting/charts.ts", "POST", "/api/ui/accounting/clients/*/charts/*/accounts", "'/charts/' + chart.id + '/accounts'"),
      ("features/accounting/charts.ts", "POST", "/api/ui/accounting/clients/*/charts/*/aliases", "'/charts/' + chart.id + '/aliases'"),
      ("features/accounting/charts.ts", "POST", "/api/ui/accounting/clients/*/charts/*/publish", "'/charts/' + p.chartId + '/publish'"),
      ("features/accounting/counterparty-history.ts", "POST", "/api/ui/accounting/clients/*/counterparties/*/amendments", "this.command(`/amendments`"),
      ("features/accounting/counterparty-history.ts", "POST", "/api/ui/accounting/clients/*/counterparties/*/amendments/*/review", "`/amendments/${a.id}/review`"),
      ("features/accounting/operational-journals.ts", "POST", "/api/ui/accounting/clients/*/operational-journals/*/submit", "this.act(journal, 'submit'"),
      ("features/accounting/operational-journals.ts", "POST", "/api/ui/accounting/clients/*/operational-journals/*/return", "this.act(journal, 'return'"),
      ("features/commercial/documents.ts", "POST", "/api/ui/proposals/*/documents/quotation", "generate('quotation'"),
      ("features/commercial/documents.ts", "POST", "/api/ui/proposals/*/documents/letter", "generate('letter'"),
      ("features/commercial/documents.ts", "POST", "/api/ui/proposals/*/documents/tender", "generate('tender'"),
      ("features/audit/records.ts", "POST", "/api/ui/records/archives/*/build", "action: 'build' | 'review'"),
      ("features/audit/records.ts", "POST", "/api/ui/records/archives/*/review", "action: 'build' | 'review'"),
      ("features/commercial/settings.ts", "POST", "/api/ui/commercial-settings/pricing-policy", "policyCommand('',"),
      ("features/commercial/settings.ts", "POST", "/api/ui/commercial-settings/pricing-policy/*/submit", "policyCommand('/' + p.id + '/submit'"),
      ("features/commercial/settings.ts", "POST", "/api/ui/commercial-settings/pricing-policy/*/approve", "policyCommand('/' + p.id + '/approve'"),
      ("features/commercial/settings.ts", "POST", "/api/ui/commercial-settings/profile", "this.command('/profile'"),
      ("features/commercial/settings.ts", "POST", "/api/ui/commercial-settings/rules", "this.command('/rules'"),
      ("features/commercial/settings.ts", "POST", "/api/ui/commercial-settings/rules/*/deactivate", "'/rules/' + r.id + '/deactivate'"),
      ("features/commercial/leads.ts", "POST", "/api/ui/leads/*/qualify", "this.command('/' + id + '/qualify'")
    };

    foreach (var variant in variants)
    {
      var source = File.ReadAllText(Path.Combine(app, variant.File));
      Assert.True(source.Contains(variant.SourceMarker, StringComparison.Ordinal),
        $"Dynamic route source marker was not found: {variant.File} contains {variant.SourceMarker}");
      var path = ContractOperationPath().Replace(variant.Path, "*").TrimEnd('/');
      Assert.True(operations.TryGetValue(path, out var verbs) && verbs.Contains(variant.Verb),
        $"{variant.File} resolves {variant.Verb} {variant.Path} to no emitted OpenAPI operation.");
    }
    output.WriteLine($"Angular dynamic route variants checked: {variants.Length}; contract-operation mismatches: 0");
  }

  [Fact]
  public void ActivationResponseDecoderPropertySets_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var decoderPath = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "engagements", "activation-contracts.ts");
    var decoderSource = File.ReadAllText(decoderPath);
    var shapes = new (string Decoder, string Schema)[]
    {
      ("const decision = obj({", "ActivationDecisionView"),
      ("const state = obj({", "EngagementActivationState"),
      ("const commercial = obj({", "ActivationCommercialView"),
      ("activation: nullable(obj({", "RetainedActivationView"),
      ("blockers: arr(obj({", "ActivationBlocker"),
      ("export const decodeActivationPreview = obj({", "EngagementActivationPreview"),
      ("const receipt = obj({", "EngagementActivationReceipt"),
      ("const lookup = obj({", "EngagementActivationLookup")
    };

    foreach (var (decoder, schemaName) in shapes)
    {
      var decoderProperties = TypeScriptObjectDecoderProperties(decoderSource, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    var commercialProperties = schemas.GetProperty("ActivationCommercialView").GetProperty("properties");
    foreach (var revision in new[] { "proposalRevision", "quotationRevision" })
    {
      Assert.Equal("string", commercialProperties.GetProperty(revision).GetProperty("type").GetString());
      Assert.Contains($"{revision}: generation", decoderSource, StringComparison.Ordinal);
    }

    output.WriteLine("Eight activation decoder property sets match emitted OpenAPI; proposal and quotation revisions remain decimal strings.");
  }

  [Fact]
  public void ProgressResponseDecoderPropertySets_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var shapes = new (string File, string Decoder, string Schema)[]
    {
      ("features/portfolio/portfolio-contracts.ts", "const clientProgressFilter = obj({", "ClientProgressFilter"),
      ("features/portfolio/portfolio-contracts.ts", "const progressRow = obj({", "PortfolioClientProgressRow"),
      ("features/portfolio/portfolio-contracts.ts", "const progressPage = obj({", "PortfolioClientProgressPage"),
      ("features/portfolio/portfolio-contracts.ts", "const progressDetail = obj({", "ClientProgressEngagementPage"),
      ("features/practice/engagement-progress.ts", "const progress = obj({", "EngagementProgressView"),
      ("features/practice/engagement-progress.ts", "const step = obj({", "EngagementProgressStepView"),
    };

    foreach (var (file, decoder, schemaName) in shapes)
    {
      var source = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", file));
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    var progressRequired = schemas.GetProperty("EngagementProgressView").GetProperty("required")
      .EnumerateArray().Select(property => property.GetString()).ToHashSet(StringComparer.Ordinal);
    var progressDecoder = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app",
      "features", "practice", "engagement-progress.ts"));
    Assert.Contains("canonicalStage", progressRequired);
    Assert.DoesNotContain("evaluationComplete", progressRequired);
    Assert.Contains("evaluationComplete: (value, path) => value === undefined || bool(value, path)",
      progressDecoder, StringComparison.Ordinal);
    output.WriteLine("Six portfolio-progress decoder property sets match emitted OpenAPI; canonicalStage is required and evaluationComplete remains optional.");
  }

  [Fact]
  public void EngagementLibraryAndWorkpaperResponseDecoders_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var ui = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    var shapes = new (string File, string Declaration, string Schema)[]
    {
      ("features/engagements/engagement-contracts.ts", "const decoder = obj({", "EngagementWorkspace"),
      ("features/engagements/engagement-contracts.ts", "holdMetrics: obj({", "EngagementHoldMetrics"),
      ("features/engagements/engagement-contracts.ts", "holds: arr(", "WorkspaceHold"),
      ("features/engagements/engagement-contracts.ts", "paging: obj({", "EngagementWorkspacePaging"),
      ("features/audit/library.ts", "const versionSummary = obj({", "AuditProgramVersionSummary"),
      ("features/audit/library.ts", "const libraryShape = obj({", "AuditProgramLibraryView"),
      ("features/audit/library.ts", "sections: arr(obj({", "AuditProgramSectionSummary"),
      ("features/audit/library.ts", "const sectionShape = obj({", "AuditProgramSectionPage"),
      ("features/audit/library.ts", "items: arr(obj({", "AuditProgramProcedureView"),
      ("features/audit/workpaper.ts", "const draft = obj({", "WorkpaperDraftView"),
      ("features/audit/workpaper.ts", "const evidenceItem = obj({", "ProcedureEvidenceView"),
      ("features/audit/workpaper.ts", "submissions: arr(obj({", "WorkpaperSubmissionView"),
      ("features/audit/workpaper.ts", "const workpaperShape = obj({", "WorkpaperRecordView"),
    };

    foreach (var (file, declaration, schemaName) in shapes)
    {
      var source = File.ReadAllText(Path.Combine(ui, file));
      var decoderProperties = TypeScriptObjectDecoderProperties(source, declaration);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {file} declaration {declaration} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    output.WriteLine($"{shapes.Length} engagement, audit-library and workpaper response shapes match emitted OpenAPI property sets.");
  }

  [Fact]
  public void AccountingWorkspaceProjectionProperties_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var source = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "accounting", "workspace.ts"));
    var shapes = new (string Declaration, string Schema)[]
    {
      ("interface ClientPage {", "AccountingClientPage"),
      ("items: {", "AccountingClientItem"),
      ("interface TaskOwnerSummary {", "AccountingTaskOwnerSummary"),
      ("owners: {", "AccountingTaskOwnerRow"),
      ("interface Workspace {", "AccountingClientWorkspace"),
      ("interface Profile {", "AccountingProfileItem"),
      ("interface Period {", "AccountingPeriodItem"),
      ("interface Book {", "AccountingBookItem"),
      ("interface Amendment {", "AccountingAmendmentItem"),
      ("interface Opening {", "AccountingOpeningItem"),
    };

    foreach (var (declaration, schemaName) in shapes)
    {
      var declaredProperties = TypeScriptObjectDecoderProperties(source, declaration);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      Assert.True(schemaProperties.SetEquals(declaredProperties),
        $"{schemaName} and accounting UI declaration {declaration} disagree. " +
        $"Missing UI properties: [{string.Join(", ", schemaProperties.Except(declaredProperties).Order(StringComparer.Ordinal))}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", declaredProperties.Except(schemaProperties).Order(StringComparer.Ordinal))}].");
    }

    var decoderRanges = new (string Start, string End, string[] Schemas)[]
    {
      ("export function decodeClients(", "function decodeTaskOwnerSummary(", ["AccountingClientPage", "AccountingClientItem"]),
      ("function decodeTaskOwnerSummary(", "export function decodeWorkspace(", ["AccountingTaskOwnerSummary", "AccountingTaskOwnerRow"]),
      ("export function decodeWorkspace(", "function isDefiniteProfileRejection(", [
        "AccountingClientWorkspace", "AccountingProfileItem", "AccountingPeriodItem", "AccountingBookItem",
        "AccountingAmendmentItem", "AccountingOpeningItem"]),
    };
    foreach (var (startMarker, endMarker, schemaNames) in decoderRanges)
    {
      var start = source.IndexOf(startMarker, StringComparison.Ordinal);
      var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
      Assert.True(start >= 0 && end > start, $"Accounting decoder range was not found: {startMarker}");
      var body = source[start..end];
      foreach (var schemaName in schemaNames)
        foreach (var property in schemas.GetProperty(schemaName).GetProperty("properties").EnumerateObject())
          Assert.Contains($"'{property.Name}'", body, StringComparison.Ordinal);
    }

    Assert.Contains("exactDecimal(b[k])", source, StringComparison.Ordinal);
    output.WriteLine($"{shapes.Length} accounting model shapes match OpenAPI and every projected field is referenced by its runtime decoder; exact opening-balance decimals remain string-validated.");
  }

  [Fact]
  public void AuditLibraryAndWorkpaperCommandPayloads_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var paths = contract.RootElement.GetProperty("paths");
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var ui = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    var shapes = new (string File, string Declaration, string Path, string Schema)[]
    {
      ("features/audit/library.ts", "this.api.command('/api/ui/audit/library/versions/prepare',", "/api/ui/audit/library/versions/prepare", "PrepareAuditProgramInput"),
      ("features/audit/library.ts", "this.api.command(`/api/ui/audit/library/versions/${versionId}/publish`,", "/api/ui/audit/library/versions/{versionId}/publish", "PublishAuditProgramInput"),
    };

    foreach (var (file, declaration, path, schemaName) in shapes)
    {
      var operation = paths.GetProperty(path).GetProperty("post");
      var schemaRef = operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
        .GetProperty("schema").GetProperty("$ref").GetString();
      Assert.Equal($"#/components/schemas/{schemaName}", schemaRef);
      var source = File.ReadAllText(Path.Combine(ui, file));
      var payloadProperties = TypeScriptObjectDecoderProperties(source, declaration);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      Assert.True(schemaProperties.SetEquals(payloadProperties),
        $"{path} payload and {schemaName} disagree. Missing payload properties: [{string.Join(", ", schemaProperties.Except(payloadProperties).Order(StringComparer.Ordinal))}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", payloadProperties.Except(schemaProperties).Order(StringComparer.Ordinal))}].");
    }

    var workpaperSchema = "WorkpaperCommandRequest";
    foreach (var action in new[] { "prepare-save", "preview", "actions" })
    {
      var workpaperPath = $"/api/ui/audit/workpapers/{{id}}/commands/{action}";
      var workpaperOperation = paths.GetProperty(workpaperPath).GetProperty("post");
      var workpaperRef = workpaperOperation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
        .GetProperty("schema").GetProperty("$ref").GetString();
      Assert.Equal($"#/components/schemas/{workpaperSchema}", workpaperRef);
    }
    var commandSource = File.ReadAllText(Path.Combine(ui, "features", "audit", "workpaper-command-contracts.ts"));
    var commandShapes = new (string Declaration, string Schema)[]
    {
      ("const saveFields = obj({", "WorkpaperSaveFields"),
      ("const submitFields = obj({", "WorkpaperSubmitFields"),
      ("const discardFields = obj({", "WorkpaperDiscardFields"),
      ("const fieldsShape = obj({", "WorkpaperCommandFields"),
    };
    foreach (var (declaration, schemaName) in commandShapes)
    {
      var decoderProperties = TypeScriptObjectDecoderProperties(commandSource, declaration);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      Assert.True(schemaProperties.SetEquals(decoderProperties),
        $"{schemaName} and workpaper decoder {declaration} disagree.");
    }

    var commandStateSource = File.ReadAllText(Path.Combine(ui, "features", "audit", "workpaper-command-state.ts"));
    var requestProperties = TypeScriptObjectDecoderProperties(commandStateSource, "const request = {");
    var requestSchemaProperties = schemas.GetProperty(workpaperSchema).GetProperty("properties")
      .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    Assert.True(requestSchemaProperties.SetEquals(requestProperties), "The workpaper command envelope differs from WorkpaperCommandRequest.");
    var actionProperties = TypeScriptObjectDecoderProperties(commandStateSource,
      "this.api.command(this.base(pending.workpaperId) + '/actions', {");
    Assert.True(requestSchemaProperties.SetEquals(actionProperties), "The final workpaper action envelope differs from WorkpaperCommandRequest.");
    output.WriteLine("Audit-library prepare/publish inputs and workpaper command fields/envelopes match their emitted OpenAPI request schemas.");
  }

  [Fact]
  public void ConsolidationScopeWorkspaceDecoderPropertySets_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var decoderSource = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app",
      "features", "consolidation", "scope-contracts.ts"));
    var shapes = new (string Decoder, string Schema)[]
    {
      ("const decodeConsolidationComponentShape = obj({", "ConsolidationComponentDto"),
      ("const decodeScopeWorkspaceShape = obj({", "ConsolidationScopeWorkspaceDto")
    };

    foreach (var (decoder, schemaName) in shapes)
    {
      var decoderProperties = TypeScriptObjectDecoderProperties(decoderSource, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    var workspaceSchema = schemas.GetProperty("ConsolidationScopeWorkspaceDto");
    Assert.DoesNotContain("accessReason", workspaceSchema.GetProperty("required").EnumerateArray()
      .Select(property => property.GetString()));
    Assert.Contains("null", workspaceSchema.GetProperty("properties").GetProperty("accessReason")
      .GetProperty("type").EnumerateArray().Select(type => type.GetString()));
    Assert.Contains("accessReason: nullable(text)", decoderSource, StringComparison.Ordinal);
    output.WriteLine("Consolidation component and scope-workspace decoder property sets match emitted OpenAPI; accessReason remains optional and nullable.");
  }

  [Fact]
  public void ReadOnlyAccessReasonDecoderShapes_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var ui = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    var shapes = new (string File, string Decoder, string Schema, string ViewModel)[]
    {
      ("features/consolidation/advanced.ts", "export const decodeAdvanced = requireReadOnlyReason(obj({", "AdvancedConsolidationWorkspace", "w"),
      ("features/consolidation/group-membership.ts", "export const decodeConsolidationGroupMembership = requireReadOnlyReason(obj({", "ConsolidationGroupMembershipWorkspace", "w"),
      ("features/consolidation/ownership.ts", "const ownershipShape = requireReadOnlyReason(obj({", "ConsolidationOwnershipWorkspace", "w"),
      ("features/finance/books.ts", "export const decodeBooks = requireReadOnlyReason(obj({", "FirmBooksWorkspace", "b"),
      ("features/finance/ledger.ts", "export const decodeLedger = requireReadOnlyReason(obj({", "FinanceWorkspaceResponse", "l"),
      ("features/finance/invoice.ts", "export const decodeInvoice = requireReadOnlyReason(obj({", "FinanceInvoiceWorkspaceResponse", "i"),
      ("features/finance/invoices.ts", "const page = requireReadOnlyReason(obj({", "BillingWorkbenchPage", "v")
    };

    foreach (var (file, decoder, schemaName, viewModel) in shapes)
    {
      var source = File.ReadAllText(Path.Combine(ui, file));
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schema = schemas.GetProperty(schemaName);
      var schemaProperties = schema.GetProperty("properties");
      var expectedProperties = schemaProperties.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = expectedProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(expectedProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
      Assert.DoesNotContain("accessReason", schema.GetProperty("required").EnumerateArray()
        .Select(property => property.GetString()));
      var reasonTypes = schemaProperties.GetProperty("accessReason").GetProperty("type").EnumerateArray()
        .Select(type => type.GetString()).ToHashSet(StringComparer.Ordinal);
      Assert.Contains("string", reasonTypes);
      Assert.Contains("null", reasonTypes);
      Assert.Contains("accessReason: nullable(text)", source, StringComparison.Ordinal);
      Assert.Contains($"{{{{ {viewModel}.accessReason }}}}", source, StringComparison.Ordinal);
    }

    output.WriteLine("Seven consolidation and finance READ_ONLY decoders match OpenAPI and render the projected access reason.");
  }

  [Fact]
  public void AnalyticsOperationsAndUserAccessDecoders_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var ui = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    var shapes = new (string File, string Decoder, string Schema)[]
    {
      ("features/finance/books.ts", "export const decodeTrialBalance = obj({", "FirmTrialBalanceView"),
      ("features/practice/analytics.ts", "const analyticsProjection = obj({", "PracticeAnalyticsView"),
      ("features/admin/operations.ts", "export const decodeOperations = obj({", "UiOperationsResponse"),
      ("features/admin/operations.ts", "const decodeOperationDiscovery = obj({", "UiOperationDiscoveryResponse"),
      ("features/admin/operations.ts", "export const decodeOperations = obj({ operatingMode: text, retryableStates: arr(text, 50),\n  operations: arr(obj({", "UiOperationSummary"),
      ("features/admin/operations.ts", "const decodeOperationDiscovery = obj({ state: nullable(text), operationId: nullable(guid),\n  operations: arr(obj({", "UiDiscoveredOperationSummary"),
      ("features/admin/operations-command-contracts.ts", "export const decodeOperationState = obj({", "OperationCommandState"),
      ("features/admin/operations-command-contracts.ts", "export const decodeOperationSnapshot = obj({", "OperationCommandSnapshot"),
      ("features/admin/operations-command-contracts.ts", "export const decodeOperatorOperation = obj({", "OperatorOperationSnapshot"),
      ("features/admin/access-contracts.ts", "export const accessWorkspace = obj({", "UserAccessWorkspace"),
      ("features/admin/access-contracts.ts", "export const accessUser = obj({", "UserAccessRow"),
      ("features/admin/access-contracts.ts", "export const accessLine = obj({", "AccessLine"),
      ("features/admin/access-contracts.ts", "export const accessGrantEvidence = obj({", "AccessGrantEvidenceRow"),
      ("features/admin/access-contracts.ts", "operations: arr(obj({", "ExternalOperationRow"),
      ("features/admin/access-contracts.ts", "groups: arr(obj({", "ManagedGroupRow"),
      ("features/admin/access-contracts.ts", "history: arr(obj({", "AccessHistoryRow"),
      ("features/admin/access-contracts.ts", "const scope = obj({", "ScopeOption"),
    };

    foreach (var (file, decoder, schemaName) in shapes)
    {
      var source = File.ReadAllText(Path.Combine(ui, file));
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {file} decoder {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    output.WriteLine($"Analytics, operations and user-access decoders match emitted OpenAPI across {shapes.Length} exact response shapes.");
  }

  [Fact]
  public void PracticeManagementResponseDecoderPropertySets_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var ui = Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app");
    var shapes = new (string File, string Decoder, string Schema)[]
    {
      ("features/portfolio/portfolio-contracts.ts", "const renewalRow = obj({", "RenewalRow"),
      ("features/portfolio/portfolio-contracts.ts", "const renewalPage = obj({", "RenewalPage"),
      ("features/portfolio/portfolio-contracts.ts", "counts: obj({", "RenewalCounts"),
      ("features/engagements/pbc.ts", "export const decodePbcInbox = obj({", "PbcInboxWorkspace"),
      ("features/engagements/pbc.ts", "requests: arr(obj({", "PbcRequestRow"),
      ("features/engagements/pbc.ts", "intents: arr(obj({", "PbcIntentRow"),
      ("features/engagements/pbc.ts", "timeline: arr(obj({", "PbcTimelineItem"),
      ("features/engagements/pbc.ts", "acceptance: nullable(obj({", "PbcAcceptanceRow"),
      ("features/engagements/pbc.ts", "const person = obj({", "PbcPerson"),
      ("features/portfolio/deadline-centre.ts", "const calendarShape = obj({", "PortfolioDeadlinePage"),
      ("features/portfolio/deadline-centre.ts", "items: arr(obj({", "PortfolioDeadlineRow"),
      ("features/practice/practice-forecast.ts", "const forecastShape = obj({", "PracticeForecastPage"),
      ("features/practice/practice-forecast.ts", "items: arr(obj({", "EngagementForecast"),
      ("features/practice/practice-forecast.ts", "resources: arr(obj({", "ForecastResource"),
      ("features/search/search.ts", "interface Hit {", "GlobalSearchHit"),
      ("features/search/search.ts", "interface SearchResult {", "GlobalSearchResult"),
      ("features/engagements/communication-register.ts", "const pageShape = obj({", "EngagementCommunicationRegisterPage"),
      ("features/engagements/communication-register.ts", "entries: arr(obj({", "EngagementCommunicationNoteView"),
      ("features/engagements/communication-register.ts", "eligibleStaff: arr(obj({", "CommunicationFollowUpStaff"),
      ("features/engagements/communication-register.ts", "const receiptShape = obj({", "EngagementCommunicationNoteReceipt"),
      ("features/audit/fieldwork-investigations.ts", "const page = obj({", "AuditInvestigationPage"),
      ("features/audit/fieldwork-investigations.ts", "groups: arr(obj({", "AuditInvestigationGroup"),
      ("features/audit/fieldwork-investigations.ts", "const suggestion = obj({", "AuditInvestigationItem"),
      ("features/engagements/engagement-task-plan.ts", "const packReview = obj({", "WorkflowPbcPackReview"),
      ("features/engagements/engagement-task-plan.ts", "items: arr(obj({", "WorkflowPbcPackReviewItem"),
      ("features/engagements/engagement-workflow-contracts.ts", "const workflowTaskMappingOptionsDecoder = obj({", "WorkflowTaskMappingOptions"),
    };

    foreach (var (file, decoder, schemaName) in shapes)
    {
      var source = File.ReadAllText(Path.Combine(ui, file));
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {file} decoder {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    var partialProjections = new (string File, string Decoder, string Schema, string[] ExpectedProperties)[]
    {
      ("features/portfolio/deadline-centre.ts", "tasks: arr(obj({", "WorkflowTaskQueueRow",
        ["taskId", "engagementId", "clientName", "engagementServiceRoute", "engagementPeriod", "title", "assigneeDisplayName", "dueDate"]),
      ("features/portfolio/deadline-centre.ts", "reviews: arr(obj({", "ProcedureReviewInboxRow",
        ["resultId", "engagementId", "clientName", "serviceRoute", "engagementPeriod", "procedureTitle", "preparedByDisplayName", "submittedAt"]),
    };
    foreach (var (file, decoder, schemaName, expectedProperties) in partialProjections)
    {
      var source = File.ReadAllText(Path.Combine(ui, file));
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var absentFromSchema = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(expectedProperties.ToHashSet(StringComparer.Ordinal).SetEquals(decoderProperties),
        $"{file} projection {decoder} no longer matches its reviewed UI field set.");
      Assert.True(absentFromSchema.Length == 0,
        $"{file} projection {decoder} uses fields absent from {schemaName}: [{string.Join(", ", absentFromSchema)}].");
    }

    var planSource = File.ReadAllText(Path.Combine(ui, "features", "engagements", "engagement-task-plan.ts"));
    var pbcDefinition = TypeScriptObjectDecoderProperties(planSource, "definition: obj({");
    Assert.True(pbcDefinition.Remove("pbcDefinitionFields"), "PBC pack definition must include the shared field contract.");
    pbcDefinition.UnionWith(TypeScriptObjectDecoderProperties(planSource, "const pbcDefinitionFields = {"));
    var pbcSchema = schemas.GetProperty("WorkflowTemplatePbcDefinition").GetProperty("properties")
      .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    Assert.True(pbcSchema.SetEquals(pbcDefinition), "WorkflowTemplatePbcDefinition and the PBC pack decoder disagree.");
    output.WriteLine($"Practice-management decoders matched emitted OpenAPI: {shapes.Length + 1} exact shapes, including the six-shape PBC inbox, and {partialProjections.Length} exact UI subsets; no mismatches.");
  }

  [Fact]
  public void AnnualEngagementPreparationDecoders_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var source = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "clients", "engagement-create-contracts.ts"));
    var shapes = new (string Decoder, string Schema)[]
    {
      ("const annualPreparation = obj({", "AnnualEngagementPreparationState"),
      ("export const decodeEngagementCreationState = obj({", "EngagementCreationState"),
      ("export const decodeEngagementCreationPreview = obj({", "EngagementCreationPreview"),
      ("export const decodeEngagementCreationReceipt = obj({", "EngagementCreationReceipt"),
      ("const lookup = obj({", "EngagementCreationLookup")
    };

    foreach (var (decoder, schemaName) in shapes)
    {
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    var workspaceSource = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "clients", "engagement-create.ts"));
    var requestProperties = TypeScriptObjectDecoderProperties(workspaceSource, "type Request = {");
    var requestSchemaProperties = schemas.GetProperty("EngagementCreationRequest").GetProperty("properties")
      .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    Assert.True(requestSchemaProperties.SetEquals(requestProperties),
      "The annual engagement creation request shape disagrees with the emitted EngagementCreationRequest schema.");

    var fieldProperties = TypeScriptObjectDecoderProperties(source, "export interface EngagementFields {");
    var fieldSchemaProperties = schemas.GetProperty("EngagementCreationFields").GetProperty("properties")
      .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    Assert.True(fieldSchemaProperties.SetEquals(fieldProperties),
      "The annual engagement field editor disagrees with the emitted EngagementCreationFields schema.");

    output.WriteLine("Five annual-engagement response decoders plus the request and nested field interfaces match emitted OpenAPI.");
  }

  [Fact]
  public void PbcCommandPayloadProperties_MatchEmittedOpenApiRequestSchemas()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var paths = contract.RootElement.GetProperty("paths");
    var source = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "engagements", "pbc.ts"));
    var commands = new (string Caller, string Path, string Schema)[]
    {
      ("this.cmd.run(`/api/ui/engagements/${this.id()}/pbc`, {", "/api/ui/engagements/{id}/pbc", "PbcCreateInput"),
      ("this.cmd.run(`/api/ui/pbc-requests/${requestId}/more-files`, {", "/api/ui/pbc-requests/{id}/more-files", "PbcMoreInput"),
      ("this.cmd.run(`/api/ui/pbc-requests/${requestId}/state`, {", "/api/ui/pbc-requests/{id}/state", "PbcStateInput"),
      ("this.cmd.run(`/api/ui/pbc-uploads/${intentId}/complete`, {", "/api/ui/pbc-uploads/{id}/complete", "PbcCompleteInput")
    };
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");

    foreach (var (caller, path, schemaName) in commands)
    {
      var operation = paths.GetProperty(path).GetProperty("post");
      var schemaRef = operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
        .GetProperty("schema").GetProperty("$ref").GetString();
      Assert.Equal($"#/components/schemas/{schemaName}", schemaRef);

      var callerProperties = TypeScriptObjectDecoderProperties(source, caller);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(callerProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = callerProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{path} request {schemaName} and Angular payload {caller} disagree. Missing properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    output.WriteLine($"Four PBC Angular command payloads map to their emitted OpenAPI request schemas with exact property sets; no mismatches.");
  }

  [Fact]
  public void WorkflowPbcPackCommandPayloadProperties_MatchEmittedOpenApiRequestSchemas()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var paths = contract.RootElement.GetProperty("paths");
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var source = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "engagements", "engagement-task-plan.ts"));

    var previewPath = "/api/ui/engagements/{engagementId}/task-plan/pbc-pack/preview";
    var previewSchema = "WorkflowPlanPbcPackPreviewInput";
    var previewRef = paths.GetProperty(previewPath).GetProperty("post").GetProperty("requestBody")
      .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
    Assert.Equal($"#/components/schemas/{previewSchema}", previewRef);

    var previewPayload = TypeScriptObjectDecoderProperties(source,
      "this.api.command<unknown>(this.planUrl('pbc-pack/preview'), {");
    var previewProperties = schemas.GetProperty(previewSchema).GetProperty("properties")
      .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    Assert.True(previewProperties.SetEquals(previewPayload),
      $"{previewPath} request {previewSchema} and Angular preview payload disagree. Contract: [{string.Join(", ", previewProperties.Order(StringComparer.Ordinal))}]; " +
      $"caller: [{string.Join(", ", previewPayload.Order(StringComparer.Ordinal))}].");

    var draftPath = "/api/ui/engagements/{engagementId}/task-plan/pbc-drafts";
    var draftSchema = "WorkflowPlanPbcDraftsInput";
    var draftRef = paths.GetProperty(draftPath).GetProperty("post").GetProperty("requestBody")
      .GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
    Assert.Equal($"#/components/schemas/{draftSchema}", draftRef);

    var draftPayload = TypeScriptObjectDecoderProperties(source,
      "this.api.command<unknown>(this.planUrl('pbc-drafts'), {");
    var draftProperties = schemas.GetProperty(draftSchema).GetProperty("properties")
      .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    Assert.Contains("pack", draftProperties);
    Assert.DoesNotContain("pack", schemas.GetProperty(draftSchema).GetProperty("required")
      .EnumerateArray().Select(property => property.GetString()));
    draftProperties.Remove("pack");
    Assert.True(draftProperties.SetEquals(draftPayload),
      $"{draftPath} base payload and {draftSchema} disagree. Contract without conditional pack: [{string.Join(", ", draftProperties.Order(StringComparer.Ordinal))}]; " +
      $"caller: [{string.Join(", ", draftPayload.Order(StringComparer.Ordinal))}].");
    Assert.Contains("...(pack ? { pack: pack.selection } : {})", source, StringComparison.Ordinal);

    var selectionProperties = TypeScriptObjectDecoderProperties(source,
      "private readonly packSelection = computed<PackSelection>(() => ({");
    var selectionSchemaProperties = schemas.GetProperty("WorkflowPbcPackSelection").GetProperty("properties")
      .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
    Assert.True(selectionSchemaProperties.SetEquals(selectionProperties),
      "The selected PBC pack payload and WorkflowPbcPackSelection disagree.");
    output.WriteLine("PBC pack preview, conditional draft submission and pack selection match their emitted OpenAPI request schemas.");
  }

  [Fact]
  public void OpenItemControlReconciliationDecoderPropertySets_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var source = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "accounting", "open-item-allocations.ts"));
    var shapes = new (string Decoder, string Schema)[]
    {
      ("const reconciliationRowShape = obj({", "ClientOpenItemControlReconciliationRow"),
      ("const reconciliationShape = obj({", "ClientOpenItemControlReconciliationView")
    };

    foreach (var (decoder, schemaName) in shapes)
    {
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    output.WriteLine("Client open-item reconciliation row and report decoders match emitted OpenAPI property sets.");
  }

  [Fact]
  public void ManualSettlementOptionsDecoderPropertySets_MatchEmittedOpenApi()
  {
    var root = RepositoryRoot();
    using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "contracts", "auditsphere-openapi.json")));
    var schemas = contract.RootElement.GetProperty("components").GetProperty("schemas");
    var source = File.ReadAllText(Path.Combine(root, "src", "AuditSphereOps.Ui", "src", "app", "features", "accounting", "open-item-allocations.ts"));
    var shapes = new (string Decoder, string Schema)[]
    {
      ("const settlementPeriodOptionShape = obj({", "ClientReportingPeriodOption"),
      ("const settlementCounterpartyOptionShape = obj({", "ClientCounterpartyOption"),
      ("const settlementCashAccountOptionShape = obj({", "ClientCashAccountOption"),
      ("const settlementOptionsShape = obj({", "ClientManualSettlementOptions"),
      ("const settlementPreviewShape = obj({", "ClientManualSettlementPreview")
    };

    foreach (var (decoder, schemaName) in shapes)
    {
      var decoderProperties = TypeScriptObjectDecoderProperties(source, decoder);
      var schemaProperties = schemas.GetProperty(schemaName).GetProperty("properties")
        .EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
      var missing = schemaProperties.Except(decoderProperties).Order(StringComparer.Ordinal).ToArray();
      var extra = decoderProperties.Except(schemaProperties).Order(StringComparer.Ordinal).ToArray();
      Assert.True(missing.Length == 0 && extra.Length == 0,
        $"{schemaName} and {decoder} disagree. Missing decoder properties: [{string.Join(", ", missing)}]; " +
        $"properties absent from OpenAPI: [{string.Join(", ", extra)}].");
    }

    Assert.Contains("periods: arr(settlementPeriodOptionShape)", source);
    Assert.Contains("counterparties: arr(settlementCounterpartyOptionShape)", source);
    Assert.Contains("cashAccounts: arr(settlementCashAccountOptionShape)", source);
    output.WriteLine("Manual settlement option and preview decoders match emitted OpenAPI property sets.");
  }

  [Fact]
  public async Task CommandBoundary_RejectsMalformedPayloadMissingProofAndOutOfScopeRoute()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("WU-003-CONTRACT-NEGATIVE");
    var seed = await PbcSeed.SeedAsync(pg);
    using var factory = new StandaloneApiApplicationFactory(new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = pg.ConnectionString,
      ["DevelopmentIdentity:Enabled"] = "true", ["DevelopmentIdentity:Subject"] = seed.Staff.Subject,
      ["DevelopmentIdentity:TenantId"] = seed.Staff.TenantId,
      ["Application:AllowSimulationAdapters"] = "true", ["ExternalEffects:Enabled"] = "false"
    });
    using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/auth/sign-in?returnUrl=%2Fui%2Fapp")).StatusCode);
    using var session = await client.GetAsync("/api/ui/session");
    var token = Uri.UnescapeDataString(session.Headers.GetValues("Set-Cookie")
      .Single(h => h.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal)).Split(';')[0]["XSRF-TOKEN=".Length..]);
    var preview = $"/api/ui/engagements/{seed.EngagementId}/audit-plan/commands/preview";

    // Malformed JSON with valid proof: a client error, never success and never a server error.
    using var malformed = new HttpRequestMessage(HttpMethod.Post, preview) { Content = new StringContent("{\"command\":", Encoding.UTF8, "application/json") };
    malformed.Headers.Add("X-XSRF-TOKEN", token);
    Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(malformed)).StatusCode);

    // A null allocation line collection is malformed input, not an unhandled server error.
    using var nullAllocationLines = new HttpRequestMessage(HttpMethod.Post,
      $"/api/ui/accounting/clients/{seed.ClientId}/open-item-allocations/preview")
    {
      Content = JsonContent.Create(new
      {
        commandId = Guid.NewGuid(), sourceKind = "CUSTOMER_RECEIPT", sourceItemId = Guid.NewGuid(),
        disposition = "ALLOCATE", reference = "TEST-NULL-LINES", reason = "Boundary test",
        lines = (object?)null, previewDigest = "", reviewed = false
      })
    };
    nullAllocationLines.Headers.Add("X-XSRF-TOKEN", token);
    using (var invalidAllocation = await client.SendAsync(nullAllocationLines))
    {
      Assert.Equal(HttpStatusCode.BadRequest, invalidAllocation.StatusCode);
      using var body = JsonDocument.Parse(await invalidAllocation.Content.ReadAsStringAsync());
      Assert.Equal("request.invalid", body.RootElement.GetProperty("code").GetString());
    }

    // Missing antiforgery proof on a state-changing route is refused before any command runs.
    using var unproven = await client.PostAsJsonAsync(preview, new { });
    Assert.InRange((int)unproven.StatusCode, 400, 403);

    // A staff identity without accounting grants is denied the client accounting command even with valid proof.
    using var denied = new HttpRequestMessage(HttpMethod.Post, $"/api/ui/accounting/clients/{seed.ClientId}/profile")
    {
      Content = JsonContent.Create(new { profileId = (Guid?)null, revision = "0", jurisdiction = "QA", currency = "QAR",
        fiscalMonth = 1, fiscalDay = 1, sourceSystem = "TEST", sourceIdentifier = "TEST", reviewed = true })
    };
    denied.Headers.Add("X-XSRF-TOKEN", token);
    // Antiforgery passes here, so the 403 comes from the scope decision itself, as the contract declares.
    using var deniedResponse = await client.SendAsync(denied);
    Assert.Equal(HttpStatusCode.Forbidden, deniedResponse.StatusCode);
    Assert.Contains("scope.denied", await deniedResponse.Content.ReadAsStringAsync());
  }

  [Fact]
  public async Task EqrDecisionBoundary_RejectsMissingReviewedBasis()
  {
    await using var pg = await OwnedPostgresDatabase.CreateAsync("EQR-REVIEW-BASIS");
    var seed = await PbcSeed.SeedAsync(pg);
    using var factory = new StandaloneApiApplicationFactory(new Dictionary<string, string?>
    {
      ["ConnectionStrings:AuditSphere"] = pg.ConnectionString,
      ["DevelopmentIdentity:Enabled"] = "true", ["DevelopmentIdentity:Subject"] = seed.Admin.Subject,
      ["DevelopmentIdentity:TenantId"] = seed.Admin.TenantId,
      ["Application:AllowSimulationAdapters"] = "true", ["ExternalEffects:Enabled"] = "false"
    });
    using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
    Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/auth/sign-in?returnUrl=%2Fui%2Fapp")).StatusCode);
    using var session = await client.GetAsync("/api/ui/session");
    var token = Uri.UnescapeDataString(session.Headers.GetValues("Set-Cookie")
      .Single(h => h.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal)).Split(';')[0]["XSRF-TOKEN=".Length..]);
    using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ui/engagements/{seed.EngagementId}/completion/eqr-decision")
    {
      Content = JsonContent.Create(new { status = "IN_PROGRESS", notes = "Review started", findingsDiscussed = false,
        requestKey = Guid.NewGuid().ToString("D"), expectedCaseRevision = 0 })
    };
    request.Headers.Add("X-XSRF-TOKEN", token);
    using var response = await client.SendAsync(request);
    Assert.InRange((int)response.StatusCode, 400, 499);
    Assert.Contains("audit-planning.invalid", await response.Content.ReadAsStringAsync());
    await using var db = new AuditSphereDbContext(pg.Options);
    Assert.Empty(await db.EqrDecisions.Where(x => x.EngagementId == seed.EngagementId).ToListAsync());
  }

  private static bool SegmentMatches(string caller, string template) =>
    caller == "*" || template == "*" || caller == template ||
    (caller.Contains('*') && Regex.IsMatch(template, "^" + Regex.Escape(caller).Replace("\\*", ".+") + "$"));

  private static HashSet<string> TypeScriptObjectDecoderProperties(string source, string declaration)
  {
    var declarationStart = source.IndexOf(declaration, StringComparison.Ordinal);
    Assert.True(declarationStart >= 0, $"TypeScript decoder declaration was not found: {declaration}");
    var openBrace = source.IndexOf('{', declarationStart + declaration.Length - 1);
    Assert.True(openBrace >= 0, $"TypeScript decoder object was not found: {declaration}");
    var properties = new HashSet<string>(StringComparer.Ordinal);
    var objectDepth = 0;
    var parentheses = 0;
    var brackets = 0;
    var expectingProperty = true;
    for (var index = openBrace + 1; index < source.Length;)
    {
      var current = source[index];
      if (current is '\'' or '"' or '`')
      {
        var quote = current;
        index++;
        while (index < source.Length && source[index] != quote)
        {
          if (source[index] == '\\' && index + 1 < source.Length) index += 2;
          else index++;
        }
        if (index < source.Length) index++;
        continue;
      }

      if (current == '/' && index + 1 < source.Length && source[index + 1] == '/')
      {
        index += 2;
        while (index < source.Length && source[index] is not '\r' and not '\n') index++;
        continue;
      }
      if (current == '/' && index + 1 < source.Length && source[index + 1] == '*')
      {
        index += 2;
        while (index + 1 < source.Length && !(source[index] == '*' && source[index + 1] == '/')) index++;
        index = Math.Min(index + 2, source.Length);
        continue;
      }

      if (objectDepth == 0 && parentheses == 0 && brackets == 0)
      {
        if (current is ',' or ';')
        {
          expectingProperty = true;
          index++;
          continue;
        }
        if (current == '}') return properties;
        if (expectingProperty && (char.IsLetter(current) || current is '_' or '$'))
        {
          var start = index++;
          while (index < source.Length && (char.IsLetterOrDigit(source[index]) || source[index] is '_' or '$')) index++;
          var end = index;
          while (index < source.Length && char.IsWhiteSpace(source[index])) index++;
          if (index < source.Length && source[index] == '?') index++;
          while (index < source.Length && char.IsWhiteSpace(source[index])) index++;
          if (index < source.Length && source[index] == ':')
          {
            properties.Add(source[start..end]);
            expectingProperty = false;
            continue;
          }
          if (index < source.Length && source[index] is ',' or '}')
          {
            properties.Add(source[start..end]);
            continue;
          }
          continue;
        }
      }

      if (current == '{') objectDepth++;
      else if (current == '}' && objectDepth > 0) objectDepth--;
      else if (current == '(') parentheses++;
      else if (current == ')' && parentheses > 0) parentheses--;
      else if (current == '[') brackets++;
      else if (current == ']' && brackets > 0) brackets--;
      index++;
    }
    throw new InvalidOperationException($"TypeScript decoder object was not closed: {declaration}");
  }

  private static string DirectRequestPath(string source, Match call)
  {
    var open = source.IndexOf('(', call.Index);
    if (open < 0) return "";
    var path = new StringBuilder();
    var parentheses = 0;
    var brackets = 0;
    var braces = 0;
    for (var i = open + 1; i < source.Length;)
    {
      var current = source[i];
      if (current is '\'' or '"' or '`')
      {
        var quote = current;
        i++;
        while (i < source.Length && source[i] != quote)
        {
          if (source[i] == '\\' && i + 1 < source.Length)
          {
            path.Append(source[i + 1]);
            i += 2;
            continue;
          }
          if (quote == '`' && source.AsSpan(i).StartsWith("${", StringComparison.Ordinal))
          {
            var end = TemplateExpressionEnd(source, i + 2);
            AppendDynamicPathPart(path, source[(i + 2)..end]);
            i = end + 1;
            continue;
          }
          path.Append(source[i++]);
        }
        if (i < source.Length) i++;
        continue;
      }
      if (current == ',' && parentheses == 0 && brackets == 0 && braces == 0) break;
      if (current == ')' && parentheses == 0 && brackets == 0 && braces == 0) break;
      if (char.IsLetter(current) || current is '_' or '$')
      {
        var start = i++;
        while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] is '_' or '$')) i++;
        AppendDynamicPathPart(path, source[start..i]);
        continue;
      }
      if (current == '(') parentheses++;
      else if (current == ')') parentheses--;
      else if (current == '[') brackets++;
      else if (current == ']') brackets--;
      else if (current == '{') braces++;
      else if (current == '}') braces--;
      i++;
    }

    return path.ToString().Split('?')[0].TrimEnd('/');
  }

  private static int TemplateExpressionEnd(string source, int start)
  {
    var depth = 1;
    for (var i = start; i < source.Length; i++)
    {
      if (source[i] == '{') depth++;
      else if (source[i] == '}' && --depth == 0) return i;
    }
    throw new InvalidOperationException("Unclosed template expression in Angular API route.");
  }

  private static void AppendDynamicPathPart(StringBuilder path, string expression)
  {
    if (Regex.IsMatch(expression, @"(?:^|\.)(?:endpoint|path|action|kind)$", RegexOptions.IgnoreCase))
    {
      while (path.Length > 0 && path[^1] == '*') path.Length--;
      path.Append("**");
    }
    else if (path.Length == 0 || path[^1] != '*') path.Append('*');
  }

  // `const base = '/api/…'` or `return `/api/…`` helpers name a path family the caller extends.
  private static bool IsBaseUrl(string line) => BaseHelper().IsMatch(line);

  private static string RepositoryRoot()
  {
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
      if (File.Exists(Path.Combine(dir.FullName, "AuditSphereOps.slnx"))) return dir.FullName;
    throw new InvalidOperationException("Repository root (AuditSphereOps.slnx) not found.");
  }

  [GeneratedRegex(@"[`'""](/api/[^`'""\s]*)")] private static partial Regex ApiLiteral();
  [GeneratedRegex("""\b(?:this\.)?(?:api|http)\s*\.\s*(?<verb>get|post|put|patch|delete)\s*(?:<[^>]+>)?\s*\(\s*(?<quote>['"\x60])(?<url>/api/[^'"\x60]*)\k<quote>""", RegexOptions.IgnoreCase)] private static partial Regex DirectHttpCall();
  [GeneratedRegex(@"\{[^}]+\}")] private static partial Regex ContractOperationPath();
  [GeneratedRegex(@"\{[^}]+\}")] private static partial Regex PathParameter();
  [GeneratedRegex(@"\$\{[^}]*\}")] private static partial Regex Interpolation();
  [GeneratedRegex(@"(?<=[^/])\$\{[^}]*\}$")] private static partial Regex TrailingQueryInterpolation();
  [GeneratedRegex(@"(?<=[^/])\$\{[^}]*$")] private static partial Regex TrailingPartialInterpolation();
  [GeneratedRegex(@"\b(const|let)\s+\w*[bB]ase\w*\s*=|\bbase\w*\s*\([^)]*\)\s*(:\s*string\s*)?\{?\s*(return\s+)?[`'""]/api/|private\s+\w*[bB]ase\w*\(")] private static partial Regex BaseHelper();
}
