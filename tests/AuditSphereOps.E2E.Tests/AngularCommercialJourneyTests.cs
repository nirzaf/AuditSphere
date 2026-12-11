using System.Text.RegularExpressions;
using System.Text.Json;
using AuditSphereOps.Application.Practice;
using AuditSphereOps.Domain.Practice;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Domain.Security;
using AuditSphereOps.Domain.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace AuditSphereOps.E2E.Tests;

public sealed class AngularCommercialJourneyTests
{
  [Fact]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-LEAD-RECOVERY-01")]
  [Trait("CompletionUnit", "WU-039")]
  public async Task LostLeadCreateResponse_ReloadResolvesSameRequestWithoutDuplicate()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "ANGULAR-COMMERCIAL-LEAD-RECOVERY-01");
    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" };
    var buildPath = Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH");
    if (!string.IsNullOrWhiteSpace(buildPath)) settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    var requestIdentity = Guid.Empty;
    var postCount = 0;
    await page.RouteAsync("**/api/ui/leads", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      using var body = JsonDocument.Parse(route.Request.PostData!);
      var seenIdentity = body.RootElement.GetProperty("requestId").GetGuid();
      if (Interlocked.Increment(ref postCount) == 1)
      {
        requestIdentity = seenIdentity;
        await using var accepted = await route.FetchAsync();
        Assert.Equal(200, accepted.Status);
        await route.AbortAsync("failed");
      }
      else
      {
        Assert.Equal(requestIdentity, seenIdentity);
        await route.ContinueAsync();
      }
    });

    var routePath = "/ui/app/practice/leads";
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(routePath));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Practice leads", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Lead name", Exact = true }).FillAsync("Synthetic lost-response lead");
    await page.GetByRole(AriaRole.Combobox, new() { Name = "Lead channel", Exact = true }).SelectOptionAsync("Referral");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Contact name", Exact = true }).FillAsync("Synthetic contact");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Contact email", Exact = true }).FillAsync("recovery@example.test");
    await page.GetByRole(AriaRole.Button, new() { Name = "Record lead", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Lead outcome unconfirmed", new() { Exact = false })).ToBeVisibleAsync();
    Assert.NotEqual(Guid.Empty, requestIdentity);

    await page.ReloadAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Practice leads", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Button,
      new() { Name = "Resolve saved lead request", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Textbox,
      new() { Name = "Lead name", Exact = true })).ToHaveValueAsync("Synthetic lost-response lead");
    await page.GetByRole(AriaRole.Button, new() { Name = "Resolve saved lead request", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Lead recorded.", new() { Exact = false })).ToBeVisibleAsync();
    Assert.Equal(2, postCount);

    await using (var db = host.CreateDbContext())
    {
      var lead = await db.Leads.SingleAsync(x => x.Id == requestIdentity);
      Assert.Equal("Synthetic lost-response lead", lead.Name);
      Assert.Equal("recovery@example.test", lead.PrimaryContactEmail);
      Assert.Equal(1, await db.Leads.CountAsync(x => x.Name == "Synthetic lost-response lead"));
    }
    Assert.Empty(errors);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-LEAD-QUALIFICATION-01")]
  public async Task LeadQualificationConfirmationIdentifiesExactRecordAndKeepsAcceptanceSeparate(bool canonical)
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "ANGULAR-COMMERCIAL-LEAD-QUALIFICATION-01");
    Guid leadId;
    Guid foreignOpportunityId;
    DateTimeOffset foreignOpportunityCreatedAt;
    const string leadName = "Synthetic qualification confirmation lead";
    await using (var db = host.CreateDbContext())
    {
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var created = await PracticeCrmService.CreateLeadAsync(db, actor, new(leadName, "Referral"));
      Assert.True(created.Succeeded, created.Message);
      leadId = created.Value;
    }

    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true", ["AngularUi__CanonicalRoutes"] = canonical.ToString() };
    if (Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH") is { Length: > 0 } buildPath)
      settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 } });
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);

    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString((canonical ? "" : "/ui") + "/app/practice/leads"));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Practice leads", Exact = true })).ToBeVisibleAsync();
    var leadsRegion = page.GetByRole(AriaRole.Region, new() { Name = "Commercial leads; scroll horizontally to see all columns", Exact = true });
    await page.GetByRole(AriaRole.Button, new() { Name = "Refresh leads", Exact = true }).PressAsync("Tab");
    await Assertions.Expect(leadsRegion).ToBeFocusedAsync();
    await leadsRegion.PressAsync("ArrowRight");
    await page.WaitForFunctionAsync("() => document.querySelector('[aria-label=\"Commercial leads; scroll horizontally to see all columns\"]').scrollLeft > 0");
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));
    await page.GetByRole(AriaRole.Button, new() { Name = $"Qualify {leadName}", Exact = true }).PressAsync("Enter");
    var confirmation = page.GetByRole(AriaRole.Alert);
    var confirmationHeading = confirmation.GetByRole(AriaRole.Heading, new() { Name = $"Qualify {leadName}?", Exact = true });
    await Assertions.Expect(confirmationHeading).ToBeFocusedAsync();
    await Assertions.Expect(confirmation.GetByText($"Record ID: {leadId:D}", new() { Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(confirmation.GetByText("This does not grant professional acceptance or client access.", new() { Exact = true })).ToBeVisibleAsync();
    var qualify = page.GetByRole(AriaRole.Button, new() { Name = $"Qualify {leadName}", Exact = true });
    await confirmationHeading.PressAsync("Tab");
    var confirmQualification = confirmation.GetByRole(AriaRole.Button, new() { Name = "Confirm qualification", Exact = true });
    await Assertions.Expect(confirmQualification).ToBeFocusedAsync();
    await confirmQualification.PressAsync("Tab");
    var cancel = confirmation.GetByRole(AriaRole.Button, new() { Name = "Cancel", Exact = true });
    await Assertions.Expect(cancel).ToBeFocusedAsync();
    await cancel.PressAsync("Enter");
    await Assertions.Expect(qualify).ToBeFocusedAsync();
    await Assertions.Expect(confirmation).ToHaveCountAsync(0);
    await using (var db = host.CreateDbContext())
      Assert.Equal(CrmStates.LeadNew, (await db.Leads.SingleAsync(x => x.Id == leadId)).Status);

    await page.GetByRole(AriaRole.Button, new() { Name = $"Qualify {leadName}", Exact = true }).PressAsync("Enter");
    await Assertions.Expect(confirmationHeading).ToBeFocusedAsync();
    await confirmationHeading.PressAsync("Tab");
    await Assertions.Expect(confirmation.GetByRole(AriaRole.Button, new() { Name = "Confirm qualification", Exact = true })).ToBeFocusedAsync();
    await confirmation.GetByRole(AriaRole.Button, new() { Name = "Confirm qualification", Exact = true }).PressAsync("Enter");
    await Assertions.Expect(page.GetByRole(AriaRole.Status).GetByText("Commercial change recorded.", new() { Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Practice leads", Exact = true })).ToBeFocusedAsync();

    await using (var db = host.CreateDbContext())
    {
      Assert.Equal(CrmStates.LeadQualified, (await db.Leads.SingleAsync(x => x.Id == leadId)).Status);
      // Real discovery commands create a long, internally consistent activity history; no proposal or professional approval is inferred.
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      for (var index = 0; index < 201; index++)
      {
        var legalName = $"Synthetic history prospect {index:D3}";
        var opportunity = await PracticeCrmService.CreateOpportunityAsync(db, actor,
          CommercialAcceptanceTestSupport.DiscoveryRequest(leadId, "FinancialStatementAudit", legalName,
            "2026-01-01", "2026-12-31"));
        Assert.True(opportunity.Succeeded, opportunity.Message);
      }
      Assert.Equal(203, await db.LeadActivityEvents.CountAsync(x => x.LeadId == leadId));
      var foreignLead = await PracticeCrmService.CreateLeadAsync(db, actor,
        new("Synthetic separate-lead cursor", "Referral"));
      Assert.True(foreignLead.Succeeded, foreignLead.Message);
      Assert.True((await PracticeCrmService.QualifyLeadAsync(db, actor, foreignLead.Value)).Succeeded);
      var foreignOpportunity = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        CommercialAcceptanceTestSupport.DiscoveryRequest(foreignLead.Value, "FinancialStatementAudit",
          "Synthetic separate-lead cursor", "2026-01-01", "2026-12-31"));
      Assert.True(foreignOpportunity.Succeeded, foreignOpportunity.Message);
      foreignOpportunityId = foreignOpportunity.Value;
      foreignOpportunityCreatedAt = await db.Opportunities.AsNoTracking()
        .Where(x => x.Id == foreignOpportunityId).Select(x => x.CreatedAt).SingleAsync();
    }
    await page.GetByRole(AriaRole.Link, new() { Name = leadName, Exact = true }).PressAsync("Enter");
    var history = page.GetByRole(AriaRole.Region, new() { Name = "Lead history", Exact = true });
    await page.GetByText("Lead activity", new() { Exact = true }).PressAsync("Enter");
    await Assertions.Expect(history.Locator("li")).ToHaveCountAsync(200);
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = leadName, Exact = true })).ToBeVisibleAsync();
    var older = history.GetByRole(AriaRole.Button, new() { Name = "Load older activity", Exact = true });
    await older.PressAsync("Enter");
    await Assertions.Expect(history.Locator("li")).ToHaveCountAsync(203);
    await Assertions.Expect(older).ToHaveCountAsync(0);
    await Assertions.Expect(history).ToBeFocusedAsync();
    await Assertions.Expect(history).ToContainTextAsync("Lead created");
    await Assertions.Expect(history).ToContainTextAsync("Lead qualified");

    var opportunities = page.GetByRole(AriaRole.Region, new() { Name = "Opportunities", Exact = true });
    var oldestScope = "Audit of the standalone financial statements of Synthetic history prospect 000.";
    await Assertions.Expect(opportunities.Locator("h3")).ToHaveCountAsync(100);
    await Assertions.Expect(opportunities.GetByText(oldestScope, new() { Exact = true })).ToHaveCountAsync(0);
    var olderOpportunities = opportunities.GetByRole(AriaRole.Button, new() { Name = "Load older opportunities", Exact = true });
    await olderOpportunities.PressAsync("Enter");
    await Assertions.Expect(opportunities.Locator("h3")).ToHaveCountAsync(200);
    await Assertions.Expect(opportunities.Locator("h3").Nth(100)).ToBeFocusedAsync();
    await Assertions.Expect(history.Locator("li")).ToHaveCountAsync(203);
    await olderOpportunities.PressAsync("Enter");
    await Assertions.Expect(opportunities.Locator("h3")).ToHaveCountAsync(201);
    await Assertions.Expect(opportunities.Locator("h3").Nth(200)).ToBeFocusedAsync();
    await Assertions.Expect(olderOpportunities).ToHaveCountAsync(0);
    await Assertions.Expect(opportunities.GetByText(oldestScope, new() { Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(history.Locator("li")).ToHaveCountAsync(203);

    // Cursor shapes and row ownership are enforced by the real HTTP boundary, not inferred from hidden controls.
    await using (var partialCursor = await context.APIRequest.GetAsync(
      $"{origin}/api/ui/leads/{leadId:D}?opportunityBeforeId={foreignOpportunityId:D}"))
    {
      Assert.Equal(400, partialCursor.Status);
      using var body = JsonDocument.Parse(await partialCursor.TextAsync());
      Assert.Equal("request.invalid", body.RootElement.GetProperty("code").GetString());
    }
    var foreignCursorTime = Uri.EscapeDataString(foreignOpportunityCreatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    await using (var foreignCursor = await context.APIRequest.GetAsync(
      $"{origin}/api/ui/leads/{leadId:D}?opportunityBeforeCreatedAt={foreignCursorTime}&opportunityBeforeId={foreignOpportunityId:D}"))
    {
      Assert.Equal(403, foreignCursor.Status);
      using var body = JsonDocument.Parse(await foreignCursor.TextAsync());
      Assert.Equal("crm.invalid", body.RootElement.GetProperty("code").GetString());
    }
    await using (var db = host.CreateDbContext())
    {
      var rows = await db.Opportunities.AsNoTracking().Where(x => x.LeadId == leadId).ToArrayAsync();
      Assert.Equal(201, rows.Length);
      Assert.All(rows, row => Assert.Equal("DISCOVERY", row.Stage));
      Assert.False(await db.Proposals.AnyAsync(p => db.Opportunities.Any(o => o.Id == p.OpportunityId && o.LeadId == leadId)));
    }
    if (canonical)
    {
      await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Opportunity pipeline", Exact = true }).ClickAsync();
      var board = page.GetByRole(AriaRole.Region, new() { Name = "Opportunity stages board", Exact = true });
      await Assertions.Expect(board).ToBeVisibleAsync();
      await page.SetViewportSizeAsync(1024, 900);
      await board.PressAsync("ArrowRight");
      await page.WaitForFunctionAsync("() => document.querySelector('.pipeline-board').scrollLeft > 0");
      var discovery = board.GetByRole(AriaRole.Region, new() { NameRegex = new Regex("^Discovery") });
      var cardIds = await discovery.EvaluateAsync<string[]>("e => [...e.querySelectorAll('[data-opportunity-id]')].map(row => row.dataset.opportunityId)");
      await page.GetByLabel("Pipeline display", new() { Exact = true }).SelectOptionAsync("table");
      var table = page.GetByRole(AriaRole.Region, new() { Name = "Discovery opportunity table", Exact = true });
      await page.SetViewportSizeAsync(320, 900);
      await table.PressAsync("ArrowRight");
      await page.WaitForFunctionAsync("() => document.querySelector('[aria-label=\"Discovery opportunity table\"]').scrollLeft > 0");
      Assert.Equal(cardIds, await table.EvaluateAsync<string[]>("e => [...e.querySelectorAll('[data-opportunity-id]')].map(row => row.dataset.opportunityId)"));
    }
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));
    Assert.Empty(errors);
  }

  [Fact]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-OPPORTUNITY-RECOVERY-01")]
  public async Task LostOpportunityCreateResponses_ReconcileCommitAndRetryUncommittedRequest()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "ANGULAR-COMMERCIAL-OPPORTUNITY-RECOVERY-01");
    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" };
    var buildPath = Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH");
    if (!string.IsNullOrWhiteSpace(buildPath)) settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);
    Guid leadId;
    await using (var db = host.CreateDbContext())
    {
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var lead = await PracticeCrmService.CreateLeadAsync(db, actor,
        new("Synthetic opportunity recovery lead", "Referral"));
      Assert.True(lead.Succeeded, lead.Message);
      Assert.True((await PracticeCrmService.QualifyLeadAsync(db, actor, lead.Value)).Succeeded);
      leadId = lead.Value;
    }

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    var requestIdentity = Guid.Empty;
    var retryIdentity = Guid.Empty;
    var postCount = 0;
    await page.RouteAsync($"**/api/ui/leads/{leadId}/opportunities", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      using var body = JsonDocument.Parse(route.Request.PostData!);
      var seenIdentity = body.RootElement.GetProperty("requestId").GetGuid();
      var call = Interlocked.Increment(ref postCount);
      if (call == 1)
      {
        requestIdentity = seenIdentity;
        await using var accepted = await route.FetchAsync();
        Assert.Equal(200, accepted.Status);
        await route.AbortAsync("failed");
      }
      else if (call == 2)
      {
        retryIdentity = seenIdentity;
        await route.AbortAsync("failed");
      }
      else
      {
        Assert.Equal(retryIdentity, seenIdentity);
        await route.ContinueAsync();
      }
    });

    var routePath = $"/ui/app/practice/leads/{leadId:D}";
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(routePath));
    var leadHeading = page.GetByRole(AriaRole.Heading,
      new() { Name = "Synthetic opportunity recovery lead", Exact = true, Level = 1 });
    await Assertions.Expect(leadHeading).ToBeVisibleAsync();
    await using (var leadResponse = await context.APIRequest.GetAsync(origin + $"/api/ui/leads/{leadId:D}"))
    {
      var leadJson = await leadResponse.TextAsync();
      Assert.True(leadResponse.Ok, $"The qualified lead workspace should load for discovery. HTTP {leadResponse.Status}: {leadJson}");
      using var leadBody = JsonDocument.Parse(leadJson);
      Assert.Equal("QUALIFIED", leadBody.RootElement.GetProperty("status").GetString());
      Assert.NotEmpty(leadBody.RootElement.GetProperty("serviceRoutes").EnumerateArray());
    }
    var discoveryForm = page.GetByText("Record discovery opportunity", new() { Exact = true });
    await Assertions.Expect(page.GetByLabel("Prospective client legal name", new() { Exact = true })).ToBeHiddenAsync();
    await discoveryForm.PressAsync("Enter");
    await page.GetByLabel("Prospective client legal name", new() { Exact = true }).FillAsync("Synthetic opportunity recovery prospect");
    await page.Locator("main").GetByRole(AriaRole.Link, new() { Name = "Leads", Exact = true }).ClickAsync();
    var discard = page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Heading, new() { Name = "Unsubmitted edits", Exact = true });
    await Assertions.Expect(discard).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Keep editing", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByLabel("Prospective client legal name", new() { Exact = true }))
      .ToHaveValueAsync("Synthetic opportunity recovery prospect");
    await page.GetByLabel("Service route", new() { Exact = true }).SelectOptionAsync("FinancialStatementAudit");
    await Assertions.Expect(page.GetByLabel("Entity scope", new() { Exact = true }))
      .ToHaveValueAsync("Audit of the standalone financial statements of Synthetic opportunity recovery prospect.");
    await page.GetByLabel("Entity scope", new() { Exact = true })
      .FillAsync("Audit of the standalone financial statements of Synthetic opportunity recovery prospect.");
    await page.GetByLabel("Period start", new() { Exact = true }).FillAsync("2026-01-01");
    await page.GetByLabel("Period end", new() { Exact = true }).FillAsync("2026-12-31");
    await page.GetByLabel("I verified the prospective client's identity and confirm this scope. Subsidiaries and additional entities are excluded unless explicitly listed above.", new() { Exact = true }).CheckAsync();
    await page.GetByLabel("I reviewed the discovery details.", new() { Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Record opportunity", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Opportunity outcome unconfirmed", new() { Exact = false })).ToBeVisibleAsync();
    Assert.NotEqual(Guid.Empty, requestIdentity);

    await page.ReloadAsync();
    await Assertions.Expect(leadHeading).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByText("Persisted result found.", new() { Exact = false })).ToBeVisibleAsync();
    var recovery = page.GetByRole(AriaRole.Button,
      new() { Name = "Resolve saved opportunity request", Exact = true });
    await Assertions.Expect(recovery).ToHaveCountAsync(0);
    Assert.Equal(1, postCount);

    await discoveryForm.PressAsync("Enter");
    await page.GetByLabel("Prospective client legal name", new() { Exact = true }).FillAsync("Synthetic opportunity recovery prospect");
    await page.GetByLabel("Service route", new() { Exact = true }).SelectOptionAsync("InternalAudit");
    await page.GetByLabel("Entity scope", new() { Exact = true }).FillAsync("Internal audit services for Synthetic opportunity recovery prospect, limited to the approved operations scope.");
    await page.GetByLabel("Period start", new() { Exact = true }).FillAsync("2026-01-01");
    await page.GetByLabel("Period end", new() { Exact = true }).FillAsync("2026-12-31");
    await page.GetByLabel("I verified the prospective client's identity and confirm this scope. Subsidiaries and additional entities are excluded unless explicitly listed above.", new() { Exact = true }).CheckAsync();
    await page.GetByLabel("I reviewed the discovery details.", new() { Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Record opportunity", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Opportunity outcome unconfirmed", new() { Exact = false })).ToBeVisibleAsync();
    Assert.NotEqual(Guid.Empty, retryIdentity);

    await page.ReloadAsync();
    await Assertions.Expect(leadHeading).ToBeVisibleAsync();
    recovery = page.GetByRole(AriaRole.Button,
      new() { Name = "Resolve saved opportunity request", Exact = true });
    await Assertions.Expect(recovery).ToBeVisibleAsync();
    await Assertions.Expect(recovery).ToBeDisabledAsync();
    await Assertions.Expect(page.GetByLabel("Entity scope", new() { Exact = true })).ToHaveValueAsync("Internal audit services for Synthetic opportunity recovery prospect, limited to the approved operations scope.");
    await page.GetByLabel("I verified the prospective client's identity and confirm this scope. Subsidiaries and additional entities are excluded unless explicitly listed above.", new() { Exact = true }).CheckAsync();
    await page.GetByLabel("I reviewed the discovery details.", new() { Exact = true }).CheckAsync();
    await recovery.ClickAsync();
    await Assertions.Expect(page.GetByText("Opportunity recorded.", new() { Exact = false })).ToBeVisibleAsync();
    Assert.Equal(3, postCount);
    var acceptanceLinks = page.GetByRole(AriaRole.Link,
      new() { Name = "Complete client acceptance", Exact = true });
    await Assertions.Expect(acceptanceLinks).ToHaveCountAsync(2);
    await Assertions.Expect(page.GetByRole(AriaRole.Button,
      new() { Name = "Prepare initial proposal", Exact = true })).ToHaveCountAsync(0);
    var scopedAcceptanceLink = page.Locator($"a[href*='{requestIdentity:D}']");
    await Assertions.Expect(scopedAcceptanceLink).ToHaveCountAsync(1);
    var acceptanceHref = await scopedAcceptanceLink.GetAttributeAsync("href");
    Assert.False(string.IsNullOrWhiteSpace(acceptanceHref));
    await page.GotoAsync(origin + acceptanceHref);
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Client acceptance checklist", Exact = true })).ToBeVisibleAsync();
    var opportunityScope = page.GetByRole(AriaRole.Region,
      new() { Name = "Opportunity acceptance scope", Exact = true });
    await Assertions.Expect(opportunityScope).ToContainTextAsync("FinancialStatementAudit · 2026-01-01 to 2026-12-31");
    await Assertions.Expect(opportunityScope).ToContainTextAsync(
      "Audit of the standalone financial statements of Synthetic opportunity recovery prospect.");
    await Assertions.Expect(opportunityScope).ToContainTextAsync("Additional entities are not included unless expressly named in its scope.");

    await using (var db = host.CreateDbContext())
    {
      var opportunity = await db.Opportunities.SingleAsync(x => x.Id == requestIdentity);
      Assert.Equal(leadId, opportunity.LeadId);
      Assert.Equal("Audit of the standalone financial statements of Synthetic opportunity recovery prospect.", opportunity.EntityScope);
      Assert.Null(opportunity.ExpectedFee);
      Assert.Null(opportunity.Currency);
      var retry = await db.Opportunities.SingleAsync(x => x.Id == retryIdentity);
      Assert.Equal("Internal audit services for Synthetic opportunity recovery prospect, limited to the approved operations scope.", retry.EntityScope);
      Assert.Null(retry.ExpectedFee);
      Assert.Null(retry.Currency);
      Assert.Equal(2, await db.Opportunities.CountAsync(x => x.LeadId == leadId));
      Assert.Empty(await db.Proposals.Where(x => x.FirmId == host.Fixture.FirmId &&
        (x.OpportunityId == requestIdentity || x.OpportunityId == retryIdentity)).ToListAsync());
    }
    Assert.Empty(errors);
  }

  [Fact]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-PROPOSAL-RECOVERY-01")]
  public async Task LostProposalCreateResponses_ReconcileCommitAndRetrySameRequest()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "ANGULAR-COMMERCIAL-PROPOSAL-RECOVERY-01");
    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" };
    var buildPath = Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH");
    if (!string.IsNullOrWhiteSpace(buildPath)) settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);
    Guid leadId, committedOpportunityId, retryOpportunityId;
    await using (var db = host.CreateDbContext())
    {
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var lead = await PracticeCrmService.CreateLeadAsync(db, actor,
        new("Synthetic proposal recovery lead", "Referral"));
      Assert.True(lead.Succeeded, lead.Message);
      Assert.True((await PracticeCrmService.QualifyLeadAsync(db, actor, lead.Value)).Succeeded);
      leadId = lead.Value;
      var committed = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        CommercialAcceptanceTestSupport.DiscoveryRequest(leadId, "FinancialStatementAudit", "Committed synthetic prospect",
          "2026-01-01", "2026-12-31"));
      var retry = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        CommercialAcceptanceTestSupport.DiscoveryRequest(leadId, "FinancialStatementAudit", "Retry synthetic prospect",
          "2026-01-01", "2026-12-31"));
      Assert.True(committed.Succeeded, committed.Message);
      Assert.True(retry.Succeeded, retry.Message);
      committedOpportunityId = committed.Value;
      retryOpportunityId = retry.Value;
      foreach (var opportunityId in new[] { committedOpportunityId, retryOpportunityId })
      {
        var acceptance = await CommercialAcceptanceTestSupport.AcceptOpportunityAsync(db,
          PbcSeed.Actor(host.Fixture.Admin, "Manager"), PbcSeed.Actor(host.Fixture.Reviewer, "Partner"),
          host.Fixture.FirmId, opportunityId);
        Assert.True(acceptance.Succeeded, acceptance.Message);
      }
    }

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    var committedRequestId = Guid.Empty;
    var retryRequestId = Guid.Empty;
    var proposalPosts = 0;
    Guid committedTargetOpportunityId = Guid.Empty;
    Guid retryTargetOpportunityId = Guid.Empty;
    await page.RouteAsync("**/api/ui/opportunities/*/proposals", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      using var body = JsonDocument.Parse(route.Request.PostData!);
      var seenIdentity = body.RootElement.GetProperty("requestId").GetGuid();
      var segments = new Uri(route.Request.Url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
      var opportunityIndex = Array.IndexOf(segments, "opportunities");
      Assert.InRange(opportunityIndex, 0, segments.Length - 2);
      var seenOpportunityId = Guid.Parse(segments[opportunityIndex + 1]);
      var call = Interlocked.Increment(ref proposalPosts);
      if (call == 1)
      {
        committedTargetOpportunityId = seenOpportunityId;
        committedRequestId = seenIdentity;
        await using var accepted = await route.FetchAsync();
        Assert.Equal(200, accepted.Status);
        await route.AbortAsync("failed");
      }
      else if (call == 2)
      {
        retryTargetOpportunityId = seenOpportunityId;
        retryRequestId = seenIdentity;
        await route.AbortAsync("failed");
      }
      else
      {
        Assert.Equal(retryTargetOpportunityId, seenOpportunityId);
        Assert.Equal(retryRequestId, seenIdentity);
        await route.ContinueAsync();
      }
    });

    var routePath = $"/ui/app/practice/leads/{leadId:D}";
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(routePath));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Synthetic proposal recovery lead", Exact = true, Level = 1 })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Prepare initial proposal", Exact = true }).First.ClickAsync();
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Service profile", Exact = true }).FillAsync("Committed recovery profile");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Deliverables", Exact = true }).FillAsync("Committed recovery report");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Proposal fee", Exact = true }).FillAsync("1000.00");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Currency", Exact = true }).FillAsync("QAR");
    await page.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed the proposal terms.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Create initial draft", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Proposal outcome unconfirmed", new() { Exact = false })).ToBeVisibleAsync();
    Assert.NotEqual(Guid.Empty, committedRequestId);

    await page.ReloadAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Proposal", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByText("Financial Statement Audit · Committed recovery profile",
      new() { Exact = true })).ToBeVisibleAsync();
    Assert.Equal(1, proposalPosts);
    Assert.Contains(committedTargetOpportunityId, new[] { committedOpportunityId, retryOpportunityId });
    await using (var db = host.CreateDbContext())
    {
      var proposal = await db.Proposals.SingleAsync(x => x.OpportunityId == committedTargetOpportunityId);
      Assert.Equal(committedRequestId, proposal.Id);
      Assert.Equal("Committed recovery report", proposal.Deliverables);
    }

    await page.GotoAsync(origin + $"/ui/app/practice/leads/{leadId:D}");
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Synthetic proposal recovery lead", Exact = true, Level = 1 })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Prepare initial proposal", Exact = true }).ClickAsync();
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Service profile", Exact = true }).FillAsync("Retry recovery profile");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Deliverables", Exact = true }).FillAsync("Retry recovery report");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Proposal fee", Exact = true }).FillAsync("1200.00");
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Currency", Exact = true }).FillAsync("QAR");
    await page.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed the proposal terms.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Create initial draft", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Proposal outcome unconfirmed", new() { Exact = false })).ToBeVisibleAsync();
    Assert.NotEqual(Guid.Empty, retryRequestId);

    await page.ReloadAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Button,
      new() { Name = "Resolve saved proposal request", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Textbox,
      new() { Name = "Service profile", Exact = true })).ToHaveValueAsync("Retry recovery profile");
    await page.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed the proposal terms.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Resolve saved proposal request", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Proposal", Exact = true })).ToBeVisibleAsync();
    Assert.Equal(3, proposalPosts);
    Assert.NotEqual(committedTargetOpportunityId, retryTargetOpportunityId);
    Assert.Contains(retryTargetOpportunityId, new[] { committedOpportunityId, retryOpportunityId });
    await using (var db = host.CreateDbContext())
    {
      var proposal = await db.Proposals.SingleAsync(x => x.OpportunityId == retryTargetOpportunityId);
      Assert.Equal(retryRequestId, proposal.Id);
      Assert.Equal("Retry recovery report", proposal.Deliverables);
      Assert.Equal(2, await db.Proposals.CountAsync(x =>
        x.OpportunityId == committedTargetOpportunityId || x.OpportunityId == retryTargetOpportunityId));
    }
    Assert.Empty(errors);
  }

  [Fact]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-PROPOSAL-REVISION-RECOVERY-01")]
  public async Task LostProposalRevisionResponses_ReconcileCommitAndRetrySameRequest()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "ANGULAR-COMMERCIAL-PROPOSAL-REVISION-RECOVERY-01");
    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" };
    var buildPath = Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH");
    if (!string.IsNullOrWhiteSpace(buildPath)) settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);
    Guid proposalId, opportunityId;
    string acceptedScope;
    await using (var db = host.CreateDbContext())
    {
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var lead = await PracticeCrmService.CreateLeadAsync(db, actor,
        new("Synthetic proposal revision recovery lead", "Referral"));
      Assert.True(lead.Succeeded, lead.Message);
      Assert.True((await PracticeCrmService.QualifyLeadAsync(db, actor, lead.Value)).Succeeded);
      var opportunity = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        CommercialAcceptanceTestSupport.DiscoveryRequest(lead.Value, "FinancialStatementAudit", "Synthetic proposal revision recovery lead",
          "2026-01-01", "2026-12-31"));
      Assert.True(opportunity.Succeeded, opportunity.Message);
      opportunityId = opportunity.Value;
      var acceptance = await CommercialAcceptanceTestSupport.AcceptOpportunityAsync(db,
        PbcSeed.Actor(host.Fixture.Admin, "Manager"), PbcSeed.Actor(host.Fixture.Reviewer, "Partner"), host.Fixture.FirmId, opportunityId);
      Assert.True(acceptance.Succeeded, acceptance.Message);
      acceptedScope = (await db.Opportunities.AsNoTracking().SingleAsync(x => x.Id == opportunityId)).EntityScope;
      var proposal = await PracticeCrmService.ReviseProposalAsync(db, actor,
        new(opportunityId, "Standard", acceptedScope, "", "Original report", "", 1000m,
          "QAR", "2026-01-01", "2026-12-31", 0));
      Assert.True(proposal.Succeeded, proposal.Message);
      proposalId = proposal.Value;
    }

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    var committedRequestId = Guid.Empty;
    var retryRequestId = Guid.Empty;
    var committedBody = "";
    var retryBody = "";
    var committedHttpStatus = 0;
    var committedResponseBody = "";
    var committedResponseObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var revisionPosts = 0;
    await page.RouteAsync($"**/api/ui/opportunities/{opportunityId:D}/proposals", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      var body = route.Request.PostData!;
      using var document = JsonDocument.Parse(body);
      var seenIdentity = document.RootElement.GetProperty("requestId").GetGuid();
      switch (Interlocked.Increment(ref revisionPosts))
      {
        case 1:
          committedBody = body;
          committedRequestId = seenIdentity;
          await using (var accepted = await route.FetchAsync())
          {
            committedHttpStatus = accepted.Status;
            committedResponseBody = await accepted.TextAsync();
            committedResponseObserved.TrySetResult();
          }
          await route.AbortAsync("failed");
          break;
        case 2:
          retryBody = body;
          retryRequestId = seenIdentity;
          await route.AbortAsync("failed");
          break;
        default:
          Assert.Equal(retryRequestId, seenIdentity);
          Assert.Equal(retryBody, body);
          await route.ContinueAsync();
          break;
      }
    });

    var routePath = $"/ui/app/practice/proposals/{proposalId:D}";
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(routePath));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Proposal", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Workflow", Exact = true }).ClickAsync();
    await page.GetByText("Create a revised proposal", new() { Exact = true }).ClickAsync();
    await page.GetByLabel("Scope", new() { Exact = true }).FillAsync(acceptedScope);
    await page.GetByLabel("Deliverables", new() { Exact = true }).FillAsync("Committed revision report");
    await page.GetByLabel("Fee", new() { Exact = true }).FillAsync("1100.25");
    await page.GetByRole(AriaRole.Checkbox,
      new() { Name = "I reviewed the revised terms and confirm this new revision.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Create reviewed revision", Exact = true }).ClickAsync();
    await committedResponseObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.True(committedHttpStatus == 200, $"Expected proposal revision success, received {committedHttpStatus}: {committedResponseBody}");
    using (var response = JsonDocument.Parse(committedResponseBody))
      Assert.Equal(committedRequestId, response.RootElement.GetProperty("id").GetGuid());
    await Assertions.Expect(page.GetByText("Outcome unconfirmed. Check persisted proposal revisions before retrying.",
      new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = 20000 });
    Assert.NotEqual(Guid.Empty, committedRequestId);
    await page.GetByRole(AriaRole.Button,
      new() { Name = "Check saved proposal revision", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByLabel("Scope", new() { Exact = true }))
      .ToHaveValueAsync(acceptedScope);
    await Assertions.Expect(page.GetByLabel("Deliverables", new() { Exact = true }))
      .ToHaveValueAsync("Committed revision report");
    await using (var proof = host.CreateDbContext())
    {
      var committed = await proof.Proposals.AsNoTracking().SingleOrDefaultAsync(x => x.FirmId == host.Fixture.FirmId &&
        x.Id == committedRequestId);
      Assert.NotNull(committed);
      Assert.Equal(acceptedScope, committed!.Scope);
    }
    await Assertions.Expect(page).ToHaveURLAsync(new Regex($"/proposals/{Regex.Escape(committedRequestId.ToString("D"))}$",
      RegexOptions.IgnoreCase));
    Assert.Equal(1, revisionPosts);

    await page.GetByRole(AriaRole.Button, new() { Name = "Workflow", Exact = true }).ClickAsync();
    await page.GetByText("Create a revised proposal", new() { Exact = true }).ClickAsync();
    await page.GetByLabel("Scope", new() { Exact = true }).FillAsync(acceptedScope);
    await page.GetByLabel("Deliverables", new() { Exact = true }).FillAsync("Retried revision report");
    await page.GetByLabel("Fee", new() { Exact = true }).FillAsync("1200.50");
    await page.GetByRole(AriaRole.Checkbox,
      new() { Name = "I reviewed the revised terms and confirm this new revision.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Create reviewed revision", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Outcome unconfirmed. Check persisted proposal revisions before retrying.",
      new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = 20000 });
    Assert.NotEqual(Guid.Empty, retryRequestId);
    Assert.NotEqual(committedRequestId, retryRequestId);

    await page.ReloadAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Proposal recovery", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByLabel("Scope", new() { Exact = true }))
      .ToHaveValueAsync(acceptedScope);
    await Assertions.Expect(page.GetByRole(AriaRole.Button,
      new() { Name = "Retry saved proposal revision", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Checkbox,
      new() { Name = "I reviewed the revised terms and confirm this new revision.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button,
      new() { Name = "Retry saved proposal revision", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByLabel("Scope", new() { Exact = true }))
      .ToHaveValueAsync(acceptedScope);
    await Assertions.Expect(page.GetByLabel("Deliverables", new() { Exact = true }))
      .ToHaveValueAsync("Retried revision report");
    await Assertions.Expect(page).ToHaveURLAsync(new Regex($"/proposals/{Regex.Escape(retryRequestId.ToString("D"))}$",
      RegexOptions.IgnoreCase));
    Assert.Equal(3, revisionPosts);
    Assert.NotEqual("", committedBody);

    await using (var db = host.CreateDbContext())
    {
      var proposals = await db.Proposals.Where(x => x.OpportunityId == opportunityId)
        .OrderBy(x => x.Revision).ToListAsync();
      Assert.Equal(3, proposals.Count);
      Assert.Equal(new long[] { 1, 2, 3 }, proposals.Select(x => x.Revision).ToArray());
      Assert.Equal(committedRequestId, proposals[1].Id);
      Assert.Equal(retryRequestId, proposals[2].Id);
      Assert.Equal(proposals[0].Id, proposals[1].SupersedesId);
      Assert.Equal(proposals[1].Id, proposals[2].SupersedesId);
      Assert.All(proposals.Skip(1), p => Assert.Matches("^[a-f0-9]{64}$", p.CreateRequestHash!));
      Assert.Equal(acceptedScope, proposals[1].Scope);
      Assert.Equal(acceptedScope, proposals[2].Scope);
      Assert.Equal("Committed revision report", proposals[1].Deliverables);
      Assert.Equal("Retried revision report", proposals[2].Deliverables);
    }
    await page.GetByRole(AriaRole.Button, new() { Name = "Workflow", Exact = true }).ClickAsync();
    await page.GetByText("Create a revised proposal", new() { Exact = true }).ClickAsync();
    await page.GetByLabel("Deliverables", new() { Exact = true }).FillAsync("Unsubmitted comparison draft");
    await page.GetByRole(AriaRole.Button, new() { Name = "History", Exact = true }).ClickAsync();
    await page.GetByLabel("Compare recorded revision", new() { Exact = true }).SelectOptionAsync(proposalId.ToString("D"));
    var comparison = page.Locator("table.revision-comparison");
    await Assertions.Expect(comparison).ToContainTextAsync(acceptedScope);
    await Assertions.Expect(comparison).ToContainTextAsync("Retried revision report");
    await Assertions.Expect(comparison).ToContainTextAsync("1000");
    await page.GetByRole(AriaRole.Button, new() { Name = "Workflow", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByLabel("Deliverables", new() { Exact = true }))
      .ToHaveValueAsync("Unsubmitted comparison draft");
    Assert.Equal(3, revisionPosts);
    await OwnedBrowserFixtureHandoff.WaitAsync(origin, $"/ui/app/practice/proposals/{retryRequestId:D}", "axelor-proposal-comparison");
    Assert.Empty(errors);
  }

  [Fact]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-E2E-01")]
  public async Task QuotationPreview_Save_AndApprovalUsePersistedServerState()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false, caseId: "ANGULAR-COMMERCIAL-E2E-01");
    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" };
    var buildPath = Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH");
    if (!string.IsNullOrWhiteSpace(buildPath)) settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);
    Guid proposalId;
    await using (var db = host.CreateDbContext())
    {
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var lead = await PracticeCrmService.CreateLeadAsync(db, actor, new("Angular quotation client", "Referral", "Synthetic contact", "contact@example.test"));
      Assert.True(lead.Succeeded, lead.Message);
      Assert.True((await PracticeCrmService.QualifyLeadAsync(db, actor, lead.Value)).Succeeded);
      var opportunity = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        CommercialAcceptanceTestSupport.DiscoveryRequest(lead.Value, "FinancialStatementAudit", "Angular quotation client",
          "2026-01-01", "2026-12-31"));
      Assert.True(opportunity.Succeeded, opportunity.Message);
      var acceptance = await CommercialAcceptanceTestSupport.AcceptOpportunityAsync(db,
        PbcSeed.Actor(host.Fixture.Admin, "Manager"), PbcSeed.Actor(host.Fixture.Reviewer, "Partner"), host.Fixture.FirmId, opportunity.Value);
      Assert.True(acceptance.Succeeded, acceptance.Message);
      var scope = (await db.Opportunities.AsNoTracking().SingleAsync(x => x.Id == opportunity.Value)).EntityScope;
      var proposal = await PracticeCrmService.ReviseProposalAsync(db, actor,
        new(opportunity.Value, "Standard", scope, "", "Report", "", 1m, "QAR", "2026-01-01", "2026-12-31", 0,
          Timeline: "Synthetic fieldwork in March; report by April"));
      Assert.True(proposal.Succeeded, proposal.Message);
      proposalId = proposal.Value;
      db.RateCardVersions.Add(new RateCardVersion
      {
        Id = Guid.NewGuid(), FirmId = host.Fixture.FirmId, Role = "Manager", Activity = "Audit", Version = 1,
        Currency = "QAR", RatePerHour = 750m, Status = PracticeTimeStates.RateApproved,
        CreatedByUserId = host.Fixture.Admin.Id, ApprovedByUserId = host.Fixture.Reviewer.Id,
        CreatedAt = DateTimeOffset.UtcNow, ApprovedAt = DateTimeOffset.UtcNow
      });
      await db.SaveChangesAsync();
      var approvedRates = await QuotationService.ListRateOptionsAsync(db, actor, "QAR");
      Assert.True(approvedRates.Succeeded, approvedRates.Message);
      Assert.Contains(approvedRates.Value!, rate => rate.Role == "Manager" && rate.Activity == "Audit");
      Assert.True((await CommercialDocumentService.SaveProfileAsync(db, actor,
        new("Synthetic Angular Firm", "Address", "", "", "#0F766E", "Closing", "Reviewed history", "Reviewed credentials", "Reviewed methodology"))).Succeeded);
    }
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString("/ui/app/practice/proposals/" + proposalId));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Proposal", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Angular quotation client", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Quotation", Exact = true }).ClickAsync();
    var quotation = page.Locator("audit-quotation");
    await Assertions.Expect(quotation.GetByRole(AriaRole.Heading, new() { Name = "Calculated quotation", Exact = true })).ToBeVisibleAsync();
    var documents = page.Locator("audit-commercial-documents");
    await page.GetByRole(AriaRole.Button, new() { Name = "Documents", Exact = true }).ClickAsync();
    await documents.GetByText("Prepare comprehensive proposal", new() { Exact = true }).ClickAsync();
    await documents.GetByRole(AriaRole.Textbox, new() { Name = "Assigned Partner and team CVs", Exact = true })
      .FillAsync("Unsubmitted synthetic team");
    var fees = page.Locator("audit-fee-agreement");
    await page.GetByRole(AriaRole.Button, new() { Name = "Billing", Exact = true }).ClickAsync();
    var quoteBlocker = fees.GetByText("Approve the current quotation and match the accepted proposal fee.", new() { Exact = true });
    await Assertions.Expect(quoteBlocker).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Quotation", Exact = true }).ClickAsync();
    var quotationSavePosts = 0;
    await page.RouteAsync($"**/api/ui/proposals/{proposalId:D}/quotation", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      if (Interlocked.Increment(ref quotationSavePosts) == 1)
      {
        await using (var accepted = await route.FetchAsync()) Assert.Equal(200, accepted.Status);
        await route.AbortAsync("failed");
        return;
      }
      await route.ContinueAsync();
    });
    await quotation.GetByRole(AriaRole.Textbox, new() { Name = "Hours 1", Exact = true }).FillAsync("10");
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Calculate preview", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation.GetByText("Server preview:", new() { Exact = false })).ToContainTextAsync("7500");
    await quotation.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed these inputs and the server-calculated total.", Exact = true }).CheckAsync();
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Save quotation version", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation.GetByText("Outcome unconfirmed. Refresh and review persisted versions before another command.", new() { Exact = true })).ToBeVisibleAsync();
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Refresh quotation", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation.GetByRole(AriaRole.Heading, new() { NameRegex = new Regex(@"^Revision 1 · DRAFT · ") })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Overview", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".proposal-fee")).ToHaveTextAsync("QAR 7,500.00");
    await page.GetByRole(AriaRole.Button, new() { Name = "Quotation", Exact = true }).ClickAsync();
    await quotation.GetByRole(AriaRole.Button, new() { Name = "I reviewed the persisted outcome", Exact = true }).ClickAsync();
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Calculate preview", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation.GetByText("Server preview:", new() { Exact = false })).ToContainTextAsync("7500");
    await quotation.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed these inputs and the server-calculated total.", Exact = true }).CheckAsync();
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Save quotation version", Exact = true }).ClickAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Overview", Exact = true }).ClickAsync();
    await Assertions.Expect(page.Locator(".proposal-fee")).ToHaveTextAsync("QAR 7,500.00");
    await page.GetByRole(AriaRole.Button, new() { Name = "Quotation", Exact = true }).ClickAsync();
    // Inspect the persisted fee on Overview and return to the mounted quotation.
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Proposal", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(quotation.GetByRole(AriaRole.Button, new() { Name = "Approve quotation (no matrix approval required)", Exact = true })).ToBeVisibleAsync();
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Approve quotation (no matrix approval required)", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation.GetByRole(AriaRole.Heading, new() { Name = "Revision 1 · APPROVED", Exact = false })).ToBeVisibleAsync();
    await using (var db = host.CreateDbContext())
    {
      var version = Assert.Single(await db.QuotationVersions.Where(x => x.ProposalId == proposalId).ToListAsync());
      Assert.Equal(7500m, version.Fee);
      Assert.Equal("APPROVED", version.Status);
      Assert.Equal(7500m, (await db.Proposals.SingleAsync(p => p.Id == proposalId)).Fee);
    }
    Assert.Equal(2, quotationSavePosts);
    await page.GetByRole(AriaRole.Button, new() { Name = "Billing", Exact = true }).ClickAsync();
    await Assertions.Expect(quoteBlocker).ToHaveCountAsync(0);
    await page.GetByRole(AriaRole.Button, new() { Name = "Documents", Exact = true }).ClickAsync();
    await Assertions.Expect(documents.GetByRole(AriaRole.Textbox,
      new() { Name = "Assigned Partner and team CVs", Exact = true })).ToHaveValueAsync("Unsubmitted synthetic team");
    await Assertions.Expect(documents.GetByText("Record client commercial acceptance and convert the proposal to a prospect client.", new() { Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(documents.GetByRole(AriaRole.Button, new() { Name = "Generate engagement letter", Exact = true })).ToBeDisabledAsync();
    var documentGenerationPosts = 0;
    await page.RouteAsync($"**/api/ui/proposals/{proposalId:D}/documents/quotation", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      if (Interlocked.Increment(ref documentGenerationPosts) == 1)
      {
        await using (var accepted = await route.FetchAsync()) Assert.Equal(200, accepted.Status);
        await route.AbortAsync("failed");
        return;
      }
      await route.ContinueAsync();
    });
    await documents.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed this quotation, firm profile and document action.", Exact = true }).CheckAsync();
    await documents.GetByRole(AriaRole.Button, new() { Name = "Generate brief quotation", Exact = true }).ClickAsync();
    await Assertions.Expect(documents.GetByText("Outcome unconfirmed. Refresh and review persisted artifacts before another command.", new() { Exact = true })).ToBeVisibleAsync();
    await documents.GetByRole(AriaRole.Button, new() { Name = "Refresh document state", Exact = true }).ClickAsync();
    var downloadLink = documents.GetByRole(AriaRole.Link, new() { NameRegex = new Regex(@"^Quotation-.*\.docx$") });
    await Assertions.Expect(downloadLink).ToBeVisibleAsync();
    await documents.GetByRole(AriaRole.Button, new() { Name = "I reviewed the persisted document outcome", Exact = true }).ClickAsync();
    await documents.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed this quotation, firm profile and document action.", Exact = true }).CheckAsync();
    await documents.GetByRole(AriaRole.Button, new() { Name = "Generate brief quotation", Exact = true }).ClickAsync();
    await Assertions.Expect(documents.GetByText("Immutable document available. An existing document is reused for the same quotation.", new() { Exact = true })).ToBeVisibleAsync();
    Assert.Equal(2, documentGenerationPosts);
    var downloaded = await page.RunAndWaitForDownloadAsync(() => downloadLink.ClickAsync());
    Assert.EndsWith(".docx", downloaded.SuggestedFilename);
    Assert.Null(await downloaded.FailureAsync());
    await using (var db = host.CreateDbContext())
    {
      var artifact = Assert.Single(await db.CommercialDocuments.Where(d => d.ProposalId == proposalId).ToListAsync());
      Assert.Equal("QUOTATION", artifact.Kind);
      Assert.Equal(64, artifact.Sha256Hex.Length);
      Assert.NotEmpty(artifact.Bytes);
    }
    // Move the synthetic fixture through existing commercial commands with an independent reviewer.
    await using (var db = host.CreateDbContext())
    {
      if (!await db.RoleGrants.AnyAsync(x => x.FirmId == host.Fixture.FirmId &&
          x.UserId == host.Fixture.Reviewer.Id && x.Role == "Partner" && x.ClientId == null &&
          x.EngagementId == null && x.RevokedAt == null))
      {
        db.RoleGrants.Add(new RoleGrant { Id = Guid.NewGuid(), FirmId = host.Fixture.FirmId,
          UserId = host.Fixture.Reviewer.Id, Role = "Partner", GrantedAt = DateTimeOffset.UtcNow,
          GrantedByUserId = host.Fixture.Admin.Id });
        await db.SaveChangesAsync();
      }
      var reviewer = PbcSeed.Actor(host.Fixture.Reviewer, "Partner");
      Assert.True((await PracticeCrmService.ApproveProposalAsync(db, reviewer, proposalId)).Succeeded);
    }
    await page.ReloadAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Workflow", Exact = true }).ClickAsync();
    var dispatchPreview = page.GetByRole(AriaRole.Region, new() { Name = "Proposal dispatch preview", Exact = true });
    await Assertions.Expect(dispatchPreview).ToBeVisibleAsync();
    await Assertions.Expect(dispatchPreview).ToContainTextAsync("COMMERCIAL");
    await Assertions.Expect(dispatchPreview).ToContainTextAsync("Synthetic contact");
    await Assertions.Expect(dispatchPreview).ToContainTextAsync("contact@example.test");
    await Assertions.Expect(dispatchPreview.GetByText("CURRENT", new() { Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed this revision and confirm the selected commercial action.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Queue offer for sending", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Workflow", Exact = true }).GetByText(new Regex(@"Email queued for contact@example\.test"))).ToBeVisibleAsync();
    await using (var db = host.CreateDbContext())
    {
      var author = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var offerSha = (await db.Proposals.AsNoTracking().SingleAsync(x => x.Id == proposalId)).SentOfferSha256;
      Assert.True((await PracticeCrmService.RecordProposalResponseAsync(db, author, proposalId,
        new("ACCEPTED", null, offerSha, "Synthetic contact", "contact@example.test", "Signed acceptance letter", Channel: ProposalResponseChannels.Email))).Succeeded);
      var converted = await PracticeCrmService.ConvertToClientDraftAsync(db, author, new(proposalId, "Angular quotation client"));
      Assert.True(converted.Succeeded, converted.Message);
    }
    await page.ReloadAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Angular quotation client", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Overview", Exact = true }).ClickAsync();
    await page.GetByText("Technical details / evidence", new() { Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText(new Regex(@"Recorded by .+prospect primary contact frozen at dispatch"))).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Billing", Exact = true }).ClickAsync();
    await Assertions.Expect(fees.GetByRole(AriaRole.Heading, new() { Name = "Agreed fee and billing milestones", Exact = true })).ToBeVisibleAsync();
    await fees.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed this fee, milestone, payment details and selected action.", Exact = true }).CheckAsync();
    var feeAgreementPosts = 0;
    await page.RouteAsync($"**/api/ui/proposals/{proposalId:D}/fee-agreement", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      if (Interlocked.Increment(ref feeAgreementPosts) == 1)
      {
        await using (var accepted = await route.FetchAsync()) Assert.Equal(200, accepted.Status);
        await route.AbortAsync("failed");
        return;
      }
      await route.ContinueAsync();
    });
    await fees.GetByRole(AriaRole.Button, new() { Name = "Create fee agreement", Exact = true }).ClickAsync();
    await Assertions.Expect(fees.GetByText("Outcome unconfirmed. Refresh and compare persisted invoices/payments before another command.", new() { Exact = true })).ToBeVisibleAsync();
    await fees.GetByRole(AriaRole.Button, new() { Name = "Refresh fee agreement", Exact = true }).ClickAsync();
    await Assertions.Expect(fees.GetByRole(AriaRole.Table, new() { Name = "Persisted fee milestones", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(fees.Locator("tbody tr")).ToHaveCountAsync(2);
    await fees.GetByRole(AriaRole.Button, new() { Name = "I reviewed the persisted fee outcome", Exact = true }).ClickAsync();
    Assert.Equal(1, feeAgreementPosts);
    Assert.Equal(0, await fees.GetByRole(AriaRole.Button, new() { Name = "Create fee agreement", Exact = true }).CountAsync());
    await fees.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed this fee, milestone, payment details and selected action.", Exact = true }).CheckAsync();
    await Assertions.Expect(fees.GetByText("A current FinanceManager or FinanceReviewer assignment for this client is required for invoice and payment commands.", new() { Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(fees.GetByRole(AriaRole.Button, new() { Name = "Draft advance invoice", Exact = true })).ToBeDisabledAsync();
    await using (var db = host.CreateDbContext())
    {
      var agreement = Assert.Single(await db.EngagementFeeAgreements.Where(a => a.ProposalId == proposalId).ToListAsync());
      Assert.Equal(7500m, agreement.AgreedFee);
      Assert.Equal(50m, agreement.AdvancePercent);
      Assert.All(await db.FeeMilestones.Where(m => m.AgreementId == agreement.Id).ToListAsync(), m => Assert.Equal(3750m, m.Amount));
    }
    // Continue this same accepted offer through its own client, blocked engagement and exact advance source.
    // Distinct synthetic finance actors retain the existing maker/checker boundary.
    var f = host.Fixture;
    Guid advanceInvoiceId, agreementId, draftEngagementId;
    int operationsBeforeReads, sitesBeforeReads;
    await using (var db = host.CreateDbContext())
    {
      db.RoleGrants.AddRange(PbcSeed.Grant(f.FirmId, f.Staff, "FinanceManager"),
        PbcSeed.Grant(f.FirmId, f.Reviewer, "FinanceReviewer"));
      db.FirmFinanceProfiles.Add(new FirmFinanceProfile { Id = Guid.NewGuid(), FirmId = f.FirmId,
        FunctionalCurrency = "QAR", ProfileKind = BillingStates.TestProfile, Approved = true,
        ApprovedByUserId = f.Reviewer.Id, ApprovedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow });
      await db.SaveChangesAsync();
      var agreement = await db.EngagementFeeAgreements.SingleAsync(x => x.ProposalId == proposalId);
      agreementId = agreement.Id;
      var commercial = PbcSeed.Actor(f.Admin, "Administrator");
      var partner = PbcSeed.Actor(f.Reviewer, "Partner");
      var draft = await AuditSphereOps.Application.Acceptance.EngagementLifecycleService.CreateDraftAsync(db, partner,
        new(agreement.PracticeClientId, "FinancialStatementAudit", "2026-01-01", "2026-12-31", "Standard"));
      Assert.True(draft.Succeeded, draft.Message);
      draftEngagementId = draft.Value;
      Assert.True((await FeeAgreementService.LinkEngagementAsync(db, commercial, agreementId, draftEngagementId)).Succeeded);
      await CommercialAcceptanceTestSupport.SeedCurrentEngagementLetterAsync(db, f.FirmId,
        agreement.PracticeClientId, partner.UserId, proposalId);
      var maker = PbcSeed.Actor(f.Staff, "FinanceManager");
      var checker = PbcSeed.Actor(f.Reviewer, "FinanceReviewer");
      var advance = await FeeAgreementService.IssueAdvanceInvoiceAsync(db, maker, agreementId);
      Assert.True(advance.Succeeded, advance.Message);
      advanceInvoiceId = advance.Value;
      Assert.Equal(advanceInvoiceId, (await FeeAgreementService.IssueAdvanceInvoiceAsync(db, maker, agreementId)).Value);
      Assert.True((await BillingService.SubmitInvoiceAsync(db, maker, advanceInvoiceId)).Succeeded);
      Assert.False((await BillingService.ApproveInvoiceAsync(db, maker, advanceInvoiceId)).Succeeded);
      Assert.True((await BillingService.ApproveInvoiceAsync(db, checker, advanceInvoiceId)).Succeeded);
      Assert.True((await BillingService.PostInvoiceAsync(db, maker, advanceInvoiceId)).Succeeded);
      var invoice = await db.Invoices.AsNoTracking().SingleAsync(x => x.Id == advanceInvoiceId);
      var receipt = await BillingService.RecordReceiptAsync(db, maker,
        new(invoice.BillingAccountId, 3750m, "SYN-AXELOR-ADVANCE-RECEIPT", RequestId: Guid.NewGuid()));
      Assert.True(receipt.Succeeded, receipt.Message);
      var allocation = new AllocateReceiptRequest(receipt.Value, advanceInvoiceId, 3750m, Guid.NewGuid());
      Assert.True((await BillingService.AllocateReceiptAsync(db, maker, allocation)).Succeeded);
      Assert.True((await BillingService.AllocateReceiptAsync(db, maker, allocation)).Succeeded);
      var balance = await BillingService.GetInvoiceBalanceAsync(db, maker, advanceInvoiceId);
      Assert.True(balance.Succeeded, balance.Message);
      Assert.Equal(0m, balance.Value!.Outstanding);
      Assert.Single(await db.ReceiptAllocations.Where(x => x.InvoiceId == advanceInvoiceId).ToListAsync());
      var engagement = await db.Engagements.AsNoTracking().SingleAsync(x => x.Id == draftEngagementId);
      Assert.Equal(agreement.PracticeClientId, engagement.PracticeClientId);
      Assert.Equal("Draft", engagement.Status);
      Assert.True(engagement.ProfessionalWorkBlocked);
      Assert.False((await AuditSphereOps.Application.Acceptance.EngagementLifecycleService.ActivateAsync(db, partner, draftEngagementId)).Succeeded);
      var source = await BillingInvoiceWorkspaceQuery.GetAsync(db, maker, advanceInvoiceId);
      Assert.True(source.Succeeded, source.Message);
      var retained = Assert.Single(source.Value!.LineSources!);
      var milestone = await db.FeeMilestones.AsNoTracking().SingleAsync(x => x.AgreementId == agreementId && x.Kind == FeeMilestoneKinds.Advance);
      Assert.Equal(milestone.Id, retained.SourceId);
      Assert.Equal(agreementId, retained.FeeAgreementId);
      operationsBeforeReads = await db.DurableOperations.CountAsync();
      sitesBeforeReads = await db.ClientSharePointSites.CountAsync();
    }
    var financeOrigin = await host.StartApiForIdentityAsync(f.Staff, settings);
    var financePage = await browser.NewPageAsync();
    financePage.PageError += (_, error) => errors.Add(error);
    await financePage.GotoAsync(financeOrigin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString($"/ui/app/practice/invoices/{advanceInvoiceId:D}"));
    await financePage.GetByText("Source evidence · FEE_MILESTONE", new() { Exact = true }).ClickAsync();
    await financePage.GetByRole(AriaRole.Link, new() { Name = "Open exact fee settlement", Exact = true }).ClickAsync();
    await Assertions.Expect(financePage.GetByRole(AriaRole.Heading, new() { Name = "Client fee settlement", Exact = true })).ToBeVisibleAsync();
    await using (var db = host.CreateDbContext())
    {
      Assert.Equal(operationsBeforeReads, await db.DurableOperations.CountAsync());
      Assert.Equal(sitesBeforeReads, await db.ClientSharePointSites.CountAsync());
      Assert.Single(await db.Invoices.Where(x => x.Id == advanceInvoiceId).ToListAsync());
    }
    await page.GotoAsync(origin + "/ui/app/practice/commercial-settings");
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Commercial settings", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Legal name", Exact = true }).FillAsync("Synthetic Angular Revised Firm");
    await page.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed this firm profile and confirm the new version.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Save letterhead version", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByText("Version 2", new() { Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Textbox, new() { Name = "Discount threshold", Exact = true }).FillAsync("5");
    await page.GetByRole(AriaRole.Combobox, new() { Name = "Required approver role", Exact = true }).SelectOptionAsync("Manager");
    await page.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed the effect on future quotation approvals.", Exact = true }).CheckAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Save approval rule", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Review deactivation", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Review deactivation", Exact = true }).ClickAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Confirm deactivation", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Cell, new() { Name = "No configured rules. The safe default described above applies.", Exact = true })).ToBeVisibleAsync();
    await using (var db = host.CreateDbContext())
    {
      Assert.Equal(2, await db.FirmCommercialProfiles.Where(p => p.FirmId == host.Fixture.FirmId).CountAsync());
      Assert.Equal(0, await db.CommercialApprovalRules.Where(r => r.FirmId == host.Fixture.FirmId && r.Active).CountAsync());
      Assert.Equal(1, (await db.CommercialDocuments.SingleAsync(d => d.ProposalId == proposalId)).ProfileVersion);
    }
    Assert.Empty(errors);
  }
  [Fact]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-DRAFT-E2E-01")]
  public async Task EmbeddedDrafts_RecoverOnlyFields_AfterGuardedNavigation()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false, caseId: "ANGULAR-COMMERCIAL-DRAFT-E2E-01");
    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" };
    var buildPath = Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH");
    if (!string.IsNullOrWhiteSpace(buildPath)) settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);
    Guid proposalId;
    await using (var db = host.CreateDbContext())
    {
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var lead = await PracticeCrmService.CreateLeadAsync(db, actor, new("Angular quotation client", "Referral", "Synthetic contact", "contact@example.test"));
      Assert.True(lead.Succeeded, lead.Message);
      Assert.True((await PracticeCrmService.QualifyLeadAsync(db, actor, lead.Value)).Succeeded);
      var opportunity = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        CommercialAcceptanceTestSupport.DiscoveryRequest(lead.Value, "FinancialStatementAudit", "Angular quotation client",
          "2026-01-01", "2026-12-31"));
      Assert.True(opportunity.Succeeded, opportunity.Message);
      var acceptance = await CommercialAcceptanceTestSupport.AcceptOpportunityAsync(db,
        PbcSeed.Actor(host.Fixture.Admin, "Manager"), PbcSeed.Actor(host.Fixture.Reviewer, "Partner"), host.Fixture.FirmId, opportunity.Value);
      Assert.True(acceptance.Succeeded, acceptance.Message);
      var scope = (await db.Opportunities.AsNoTracking().SingleAsync(x => x.Id == opportunity.Value)).EntityScope;
      var proposal = await PracticeCrmService.ReviseProposalAsync(db, actor,
        new(opportunity.Value, "Standard", scope, "", "Report", "", 1m, "QAR", "2026-01-01", "2026-12-31", 0));
      Assert.True(proposal.Succeeded, proposal.Message);
      proposalId = proposal.Value;
      db.RateCardVersions.Add(new RateCardVersion
      {
        Id = Guid.NewGuid(), FirmId = host.Fixture.FirmId, Role = "Manager", Activity = "Audit", Version = 1,
        Currency = "QAR", RatePerHour = 750m, Status = PracticeTimeStates.RateApproved,
        CreatedByUserId = host.Fixture.Admin.Id, ApprovedByUserId = host.Fixture.Reviewer.Id,
        CreatedAt = DateTimeOffset.UtcNow, ApprovedAt = DateTimeOffset.UtcNow
      });
      await db.SaveChangesAsync();
      Assert.True((await CommercialDocumentService.SaveProfileAsync(db, actor,
        new("Synthetic Angular Firm", "Address", "", "", "#0F766E", "Closing", "Reviewed history", "Reviewed credentials", "Reviewed methodology"))).Succeeded);
    }

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    var url = origin + "/ui/app/practice/proposals/" + proposalId;
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString("/ui/app/practice/proposals/" + proposalId + "?section=invalid"));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Proposal", Exact = true })).ToBeVisibleAsync();
    var overview = page.GetByRole(AriaRole.Button, new() { Name = "Overview", Exact = true });
    await Assertions.Expect(overview).ToHaveAttributeAsync("aria-pressed", "true");
    await Assertions.Expect(page.Locator("audit-quotation")).ToHaveCountAsync(0);
    foreach (var width in new[] { 1440, 1024, 768, 390, 320 })
    {
      await page.SetViewportSizeAsync(width, 900);
      Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
    }
    await page.SetViewportSizeAsync(1280, 900);
    await page.GetByRole(AriaRole.Button, new() { Name = "Check quotation readiness", Exact = true }).ClickAsync();
    var quotation = page.Locator("audit-quotation");
    var quotationHeading = quotation.GetByRole(AriaRole.Heading, new() { Name = "Calculated quotation", Exact = true });
    await Assertions.Expect(quotationHeading).ToBeFocusedAsync();
    var quotationState = await quotation.InnerTextAsync();
    Assert.DoesNotContain("No approved rates", quotationState);
    Assert.DoesNotContain("Quotation unavailable", quotationState);
    await quotation.GetByRole(AriaRole.Textbox, new() { Name = "Hours 1", Exact = true }).FillAsync("12.25");
    await page.GetByRole(AriaRole.Button, new() { Name = "Documents", Exact = true }).ClickAsync();
    await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"[?&]section=documents(?:&|$)"));
    await page.GoBackAsync();
    await Assertions.Expect(quotation.GetByRole(AriaRole.Textbox, new() { Name = "Hours 1", Exact = true })).ToHaveValueAsync("12.25");
    await page.GoForwardAsync();
    var documents = page.Locator("audit-commercial-documents");
    await documents.GetByText("Prepare comprehensive proposal", new() { Exact = true }).ClickAsync();
    await documents.GetByRole(AriaRole.Textbox, new() { Name = "Assigned Partner and team CVs", Exact = true }).FillAsync("Synthetic reviewed team draft");
    await documents.GetByRole(AriaRole.Textbox, new() { Name = "Deliverables timeline", Exact = true }).FillAsync("Synthetic delivery draft");
    foreach (var panel in new[] { "Documents", "Billing", "Workflow", "History", "Quotation" })
    {
      await page.GetByRole(AriaRole.Button, new() { Name = panel, Exact = true }).ClickAsync();
      foreach (var width in new[] { 1440, 1024, 768, 390, 320 })
      {
        await page.SetViewportSizeAsync(width, 900);
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"),
          $"{panel} has page-level overflow at {width}px.");
      }
    }
    await page.SetViewportSizeAsync(1280, 900);
    await page.GetByRole(AriaRole.Button, new() { Name = "Documents", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation).ToBeHiddenAsync();
    var quotationSection = page.GetByRole(AriaRole.Button, new() { Name = "Quotation", Exact = true });
    await quotationSection.PressAsync("Enter");
    await Assertions.Expect(quotation.GetByRole(AriaRole.Textbox, new() { Name = "Hours 1", Exact = true })).ToHaveValueAsync("12.25");
    await page.GetByRole(AriaRole.Button, new() { Name = "Documents", Exact = true }).ClickAsync();
    await page.Locator("audit-proposal").GetByRole(AriaRole.Link, new() { Name = "Leads", Exact = true }).ClickAsync();
    var dialog = page.GetByRole(AriaRole.Dialog);
    await Assertions.Expect(dialog.GetByRole(AriaRole.Heading, new() { Name = "Unsubmitted edits", Exact = true })).ToBeVisibleAsync();
    await dialog.GetByRole(AriaRole.Button, new() { Name = "Keep editing", Exact = true }).ClickAsync();
    await Assertions.Expect(documents.GetByRole(AriaRole.Textbox, new() { Name = "Deliverables timeline", Exact = true })).ToHaveValueAsync("Synthetic delivery draft");
    await page.Locator("audit-proposal").GetByRole(AriaRole.Link, new() { Name = "Leads", Exact = true }).ClickAsync();
    await dialog.GetByRole(AriaRole.Button, new() { Name = "Save draft and continue", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Practice leads", Exact = true })).ToBeVisibleAsync();
    await page.GotoAsync(url + "?section=quotation");
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Quotation", Exact = true }))
      .ToHaveAttributeAsync("aria-pressed", "true");
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Recover quotation tab draft", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation.GetByRole(AriaRole.Textbox, new() { Name = "Hours 1", Exact = true })).ToHaveValueAsync("12.25");
    await Assertions.Expect(quotation.GetByText("Server preview:", new() { Exact = false })).ToHaveCountAsync(0);
    await quotation.GetByRole(AriaRole.Button, new() { Name = "Calculate preview", Exact = true }).ClickAsync();
    await Assertions.Expect(quotation.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed these inputs and the server-calculated total.", Exact = true })).Not.ToBeCheckedAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Documents", Exact = true }).ClickAsync();
    await documents.GetByRole(AriaRole.Button, new() { Name = "Recover document tab draft", Exact = true }).ClickAsync();
    await Assertions.Expect(documents.GetByRole(AriaRole.Textbox, new() { Name = "Deliverables timeline", Exact = true })).ToHaveValueAsync("Synthetic delivery draft");
    await Assertions.Expect(documents.GetByRole(AriaRole.Checkbox, new() { Name = "I reviewed this quotation, firm profile and document action.", Exact = true })).Not.ToBeCheckedAsync();
    await using (var db = host.CreateDbContext())
    {
      Assert.Empty(await db.QuotationVersions.Where(x => x.ProposalId == proposalId).ToListAsync());
      Assert.Empty(await db.CommercialDocuments.Where(x => x.ProposalId == proposalId).ToListAsync());
    }
    Assert.Empty(errors);
  }

  [Fact]
  [Trait("CaseId", "ANGULAR-COMMERCIAL-TENDER-INPUTS-01")]
  public async Task TenderGeneration_RefusesChangedReviewedInputsAndKeepsRetainedArtifact()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "ANGULAR-COMMERCIAL-TENDER-INPUTS-01");
    var settings = new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" };
    var buildPath = Environment.GetEnvironmentVariable("AUDITSPHERE_TEST_UI_BUILD_PATH");
    if (!string.IsNullOrWhiteSpace(buildPath)) settings["AngularUi__BuildPath"] = buildPath;
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Admin, settings);

    Guid proposalId;
    Guid quotationId;
    const string teamCvs = "Synthetic assigned Partner and team CV detail for the reviewed proposal";
    const string timeline = "Synthetic deliverables: fieldwork in March and report by 30 April";
    await using (var db = host.CreateDbContext())
    {
      var actor = PbcSeed.Actor(host.Fixture.Admin, "Administrator");
      var now = DateTimeOffset.UtcNow;
      db.RateCardVersions.Add(new RateCardVersion
      {
        Id = Guid.NewGuid(), FirmId = host.Fixture.FirmId, Role = "Partner", Activity = "Audit", Version = 1,
        Currency = "QAR", RatePerHour = 1200m, Status = PracticeTimeStates.RateApproved,
        CreatedByUserId = host.Fixture.Admin.Id, ApprovedByUserId = host.Fixture.Reviewer.Id,
        CreatedAt = now, ApprovedAt = now
      });
      await db.SaveChangesAsync();

      var lead = await PracticeCrmService.CreateLeadAsync(db, actor,
        new("Synthetic tender input client", "Referral", "Synthetic contact", "tender-contact@example.test"));
      Assert.True(lead.Succeeded, lead.Message);
      Assert.True((await PracticeCrmService.QualifyLeadAsync(db, actor, lead.Value)).Succeeded);
      var opportunity = await PracticeCrmService.CreateOpportunityAsync(db, actor,
        CommercialAcceptanceTestSupport.DiscoveryRequest(lead.Value, "FinancialStatementAudit", "Synthetic tender input client",
          "2026-01-01", "2026-12-31"));
      Assert.True(opportunity.Succeeded, opportunity.Message);
      var acceptance = await CommercialAcceptanceTestSupport.AcceptOpportunityAsync(db,
        PbcSeed.Actor(host.Fixture.Admin, "Manager"), PbcSeed.Actor(host.Fixture.Reviewer, "Partner"), host.Fixture.FirmId, opportunity.Value);
      Assert.True(acceptance.Succeeded, acceptance.Message);
      var scope = (await db.Opportunities.AsNoTracking().SingleAsync(x => x.Id == opportunity.Value)).EntityScope;
      var proposal = await PracticeCrmService.ReviseProposalAsync(db, actor,
        new(opportunity.Value, "Standard", scope, "", "Synthetic annual accounts workplan",
          "Client supplies accounting records", 1200m, "QAR", "2026-01-01", "2026-12-31", ExpectedRevision: 0,
          Timeline: "Synthetic fieldwork after year end"));
      Assert.True(proposal.Succeeded, proposal.Message);
      proposalId = proposal.Value;

      var quotation = await QuotationService.SaveAsync(db, actor,
        new(proposalId, [new("Partner", "Audit", 1m)], 1m, 0m, 0m, false, null));
      Assert.True(quotation.Succeeded, quotation.Message);
      quotationId = quotation.Value;
      Assert.True((await QuotationService.SubmitAsync(db, actor, quotationId)).Succeeded);
      Assert.True((await CommercialDocumentService.SaveProfileAsync(db, actor,
        new("Synthetic tender firm", "Synthetic address", "", "", "#0F766E", "",
          "Synthetic firm history and registrations", "Synthetic industry credentials", "Synthetic audit methodology"))).Succeeded);
    }

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 } });
    var page = await context.NewPageAsync();
    var pageErrors = new List<string>();
    page.PageError += (_, error) => pageErrors.Add(error);
    var proposalPath = $"/ui/app/practice/proposals/{proposalId:D}";
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(proposalPath));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Proposal", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,
      new() { Name = "Synthetic tender input client", Exact = true })).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Button, new() { Name = "Documents", Exact = true }).ClickAsync();
    var documents = page.Locator("audit-commercial-documents");
    await Assertions.Expect(documents.GetByRole(AriaRole.Heading,
      new() { Name = "Commercial documents", Exact = true })).ToBeVisibleAsync(new() { Timeout = 15000 });
    await documents.GetByText("Prepare comprehensive proposal", new() { Exact = true }).ClickAsync();
    var cvInput = documents.GetByRole(AriaRole.Textbox, new() { Name = "Assigned Partner and team CVs", Exact = true });
    var timelineInput = documents.GetByRole(AriaRole.Textbox, new() { Name = "Deliverables timeline", Exact = true });
    var assent = documents.GetByRole(AriaRole.Checkbox,
      new() { Name = "I reviewed this quotation, firm profile and document action.", Exact = true });
    var generate = documents.GetByRole(AriaRole.Button, new() { Name = "Generate comprehensive proposal", Exact = true });
    const string tenderSuccess = "Immutable document available. Exact reviewed inputs reuse the retained artifact.";

    await cvInput.FillAsync(teamCvs);
    await timelineInput.FillAsync(timeline);
    await assent.CheckAsync();
    await generate.ClickAsync();
    await Assertions.Expect(documents.GetByText(tenderSuccess, new() { Exact = true })).ToBeVisibleAsync();
    var tenderLink = documents.GetByRole(AriaRole.Link,
      new() { NameRegex = new Regex(@"^ComprehensiveProposal-.*\.docx$", RegexOptions.IgnoreCase) });
    await Assertions.Expect(tenderLink).ToBeVisibleAsync();

    CommercialDocument retained;
    await using (var db = host.CreateDbContext())
    {
      retained = Assert.Single(await db.CommercialDocuments.AsNoTracking().Where(x => x.ProposalId == proposalId &&
        x.QuotationVersionId == quotationId && x.Kind == CommercialDocumentKinds.ComprehensiveProposal).ToListAsync());
      Assert.Equal<Guid?>(quotationId, retained.QuotationVersionId);
      Assert.NotEmpty(retained.Bytes);
      Assert.Equal(Hashing.Sha256Hex(retained.Bytes), retained.Sha256Hex);
    }
    var downloadHref = await tenderLink.GetAttributeAsync("href");
    Assert.Equal($"/api/commercial/documents/{retained.Id:D}/download", downloadHref);
    var tenderDownload = await page.RunAndWaitForDownloadAsync(() => tenderLink.ClickAsync());
    Assert.EndsWith(".docx", tenderDownload.SuggestedFilename);
    Assert.Null(await tenderDownload.FailureAsync());
    await using (var stream = await tenderDownload.CreateReadStreamAsync())
    using (var downloadedBytes = new MemoryStream())
    {
      await stream.CopyToAsync(downloadedBytes);
      Assert.Equal(retained.Bytes, downloadedBytes.ToArray());
    }

    await Assertions.Expect(cvInput).ToHaveValueAsync(teamCvs);
    await Assertions.Expect(timelineInput).ToHaveValueAsync(timeline);
    await assent.CheckAsync();
    await generate.ClickAsync();
    await Assertions.Expect(documents.GetByText(tenderSuccess, new() { Exact = true })).ToBeVisibleAsync();
    // The success text is retained from the first generation; wait for this replay's
    // refresh to replace the reviewed form before editing the next request.
    await Assertions.Expect(assent).Not.ToBeCheckedAsync();
    await Assertions.Expect(tenderLink).ToHaveAttributeAsync("href", $"/api/commercial/documents/{retained.Id:D}/download");
    await using (var db = host.CreateDbContext())
    {
      var artifacts = await db.CommercialDocuments.AsNoTracking().Where(x => x.ProposalId == proposalId &&
        x.Kind == CommercialDocumentKinds.ComprehensiveProposal).ToListAsync();
      var replayed = Assert.Single(artifacts);
      Assert.Equal(retained.Id, replayed.Id);
      Assert.Equal(retained.Sha256Hex, replayed.Sha256Hex);
      Assert.Equal(retained.Bytes, replayed.Bytes);
    }

    await cvInput.FillAsync("Changed synthetic assigned team CV detail");
    await assent.CheckAsync();
    await generate.ClickAsync();
    await Assertions.Expect(documents.GetByText(
      "Generation refused. Review current quotation/profile and retained artifacts. Changed or unverifiable tender inputs require a newly approved quotation revision.",
      new() { Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(documents.GetByRole(AriaRole.Status)).ToBeFocusedAsync();
    await documents.GetByRole(AriaRole.Button, new() { Name = "Refresh document state", Exact = true }).ClickAsync();
    await Assertions.Expect(tenderLink).ToBeVisibleAsync();
    await Assertions.Expect(tenderLink).ToHaveAttributeAsync("href", $"/api/commercial/documents/{retained.Id:D}/download");
    await using (var db = host.CreateDbContext())
    {
      var artifacts = await db.CommercialDocuments.AsNoTracking().Where(x => x.ProposalId == proposalId &&
        x.Kind == CommercialDocumentKinds.ComprehensiveProposal).ToListAsync();
      var unchanged = Assert.Single(artifacts);
      Assert.Equal(retained.Id, unchanged.Id);
      Assert.Equal(retained.Sha256Hex, unchanged.Sha256Hex);
      Assert.Equal(retained.Bytes, unchanged.Bytes);
      Assert.Equal(Hashing.Sha256Hex(unchanged.Bytes), unchanged.Sha256Hex);
    }
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= window.innerWidth + 1"));
    Assert.Empty(pageErrors);
    await OwnedBrowserFixtureHandoff.WaitAsync(origin, proposalPath, "tender-reviewed-inputs");
  }

}
