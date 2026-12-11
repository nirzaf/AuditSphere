using System.Net;
using AuditSphereOps.Domain.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace AuditSphereOps.E2E.Tests;

public sealed class AngularEngagementProfileJourneyTests
{
  [Fact]
  public async Task CommunicationRegisterRecoversTheSavedNoteAfterLosingTheResponse()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false, caseId: "ANGULAR-COMMUNICATION-REGISTER");
    var f = host.Fixture;
    Guid[] existingCommunications;
    Guid[] existingOperations;
    await using (var baseline = host.CreateDbContext())
    {
      existingCommunications = await baseline.PbcCommunications.OrderBy(item => item.Id).Select(item => item.Id).ToArrayAsync();
      existingOperations = await baseline.DurableOperations.OrderBy(item => item.Id).Select(item => item.Id).ToArrayAsync();
    }
    var origin = await host.StartApiForIdentityAsync(f.Admin, new Dictionary<string, string>
      { ["AngularUi__Enabled"] = "true", ["AngularUi__CanonicalRoutes"] = "true" });
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 320, Height = 844 } });
    var errors = new List<string>(); page.PageError += (_, error) => errors.Add(error);
    var workspace = $"/app/engagements/{f.EngagementId:D}";
    var registerPath = $"/api/ui/engagements/{f.EngagementId:D}/communication-register";
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(workspace));
    var messagesLink = page.GetByRole(AriaRole.Navigation, new() { Name = "Engagement sections" })
      .GetByRole(AriaRole.Link, new() { Name = "Messages", Exact = true });
    var sectionUrl = await messagesLink.EvaluateAsync<string>("link => link.href");
    Assert.Equal(origin + workspace + "#engagement-messages", sectionUrl);
    await page.GotoAsync("about:blank");
    await page.GotoAsync(sectionUrl);
    await Assertions.Expect(page.Locator("#engagement-messages")).ToBeFocusedAsync();
    await page.GetByText("Communication register", new() { Exact = true }).PressAsync("Enter");
    var register = page.GetByRole(AriaRole.Region, new() { Name = "Internal communication register", Exact = true });
    await register.GetByLabel("Communication type").SelectOptionAsync("PHONE_CALL");
    await register.GetByLabel("Subject").FillAsync("Synthetic follow-up call");
    await register.GetByLabel("Notes", new() { Exact = true }).FillAsync("Discussed the new schedule.");
    await register.GetByLabel("Correspondence reference").FillAsync("Synthetic call log 012");
    await register.GetByLabel("Commitment").FillAsync("Check the supplied schedule.");
    await register.GetByLabel("Follow-up due date").FillAsync(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3).ToString("yyyy-MM-dd"));
    await register.GetByLabel("Responsible staff member").SelectOptionAsync(f.Staff.Id.ToString("D"));

    var sent = 0;
    var status = 0;
    await page.RouteAsync("**/communication-register", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      sent++;
      var posted = await route.FetchAsync();
      status = posted.Status;
      await route.AbortAsync();
    });
    await register.GetByRole(AriaRole.Button, new() { Name = "Record communication", Exact = true }).ClickAsync();
    await Assertions.Expect(register).ToContainTextAsync("The note outcome is unconfirmed.");
    Assert.Equal(200, status);
    var recovered = await page.RunAndWaitForResponseAsync(() => register.GetByRole(AriaRole.Button,
      new() { Name = "Check saved receipt", Exact = true }).ClickAsync(), response =>
      response.Request.Method == "GET" && new Uri(response.Url).AbsolutePath.StartsWith(registerPath + "/receipts/", StringComparison.Ordinal));
    Assert.Equal(200, recovered.Status);
    await Assertions.Expect(register.GetByRole(AriaRole.Heading, new() { Name = "Synthetic follow-up call", Exact = true })).ToBeVisibleAsync();
    await Assertions.Expect(register).ToContainTextAsync("Check the supplied schedule.");
    await Assertions.Expect(register).ToContainTextAsync(f.Staff.DisplayName);
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));
    Assert.Equal(1, sent);
    await using var db = host.CreateDbContext();
    var note = await db.EngagementCommunicationNotes.SingleAsync();
    Assert.Equal((f.EngagementId, f.Staff.Id, "PHONE_CALL"), (note.EngagementId, note.ResponsibleUserId!.Value, note.Kind));
    Assert.Equal(existingCommunications, await db.PbcCommunications.OrderBy(item => item.Id).Select(item => item.Id).ToArrayAsync());
    Assert.Equal(existingOperations, await db.DurableOperations.OrderBy(item => item.Id).Select(item => item.Id).ToArrayAsync());
    Assert.Empty(errors);
  }

  [Fact]
  [Trait("CaseId","ANGULAR-ENGAGEMENT-PREPARATION-AUTHORITY")]
  public async Task PreparationLinksFollowTheExactRoleScopeAndDirectRoutesStayProtected()
  {
    await using var host=await OwnedHost.StartAsync(startWorker:false,caseId:"ANGULAR-ENGAGEMENT-PREPARATION-AUTHORITY");
    var f=host.Fixture;
    var origin=await host.StartApiForIdentityAsync(f.Staff,new Dictionary<string,string> {
      ["AngularUi__Enabled"]="true",["AngularUi__CanonicalRoutes"]="true" });
    using var playwright=await Playwright.CreateAsync(); await using var browser=await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context=await browser.NewContextAsync(); var page=await context.NewPageAsync();
    var errors=new List<string>(); page.PageError+=(_,e)=>errors.Add(e);
    var path="/app/engagements/"+f.EngagementId;
    const string roleGuidance = "Ask your firm administrator to confirm your AuditSphere role and client or engagement scope.";
    const string scopeUnavailable = "This information is unavailable in your current scope.";
    (string Path, string ApiSegment, string Title, string DenialText)[] preparationRoutes =
    [
      ("analysis/new", "analytical-preparation", "Prepare analytical review", roleGuidance),
      ("reconciliation/new", "reconciliation-preparation", "Prepare reconciliation", scopeUnavailable),
      ("specialists/new", "specialist-preparation", "Prepare specialist schedule", scopeUnavailable)
    ];

    await page.GotoAsync(origin+"/auth/sign-in?returnUrl="+Uri.EscapeDataString(path));
    var profile = page.GetByRole(AriaRole.Region, new() { Name = "Engagement profile", Exact = true });
    await Assertions.Expect(profile).ToContainTextAsync(f.EngagementId.ToString("D"));
    await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Engagement workflows", Exact = true }))
      .ToBeVisibleAsync();
    foreach (var route in preparationRoutes)
      await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = route.Title, Exact = true })).ToHaveCountAsync(0);

    foreach (var route in preparationRoutes)
    {
      var apiPath = $"/api/ui/engagements/{f.EngagementId:D}/{route.ApiSegment}";
      var (status, _) = await PlaywrightResponseCapture.RunAsync(page,
        request => request.Method == "GET" && new Uri(request.Url).AbsolutePath == apiPath,
        () => page.GotoAsync($"{origin}{path}/{route.Path}"));
      Assert.Equal((int)HttpStatusCode.Forbidden, status);
      await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = route.Title, Exact = true })).ToBeVisibleAsync();
      await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync(route.DenialText);
    }
    Assert.Empty(errors);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  [Trait("CaseId","ANGULAR-ENGAGEMENT-PROFILE-E2E")]
  public async Task MetadataPagedHoldsPreservedPlanningFieldsAndRevocation(bool canonical)
  {
    await using var host=await OwnedHost.StartAsync(startWorker:false,caseId:"ANGULAR-ENGAGEMENT-PROFILE-E2E");
    var f=host.Fixture; await using(var db=host.CreateDbContext()) {
      await EngagementProfileWorkspaceSeed.PopulateAsync(db,f);
      // Editing is reviewed budget-preparation authority, not Administrator authority.
      db.RoleGrants.Add(PbcSeed.Grant(f.FirmId,f.Admin,"Manager",f.ClientId,f.EngagementId));
      await db.SaveChangesAsync();
    }
    var origin=await host.StartApiForIdentityAsync(f.Admin,new Dictionary<string,string> {
      ["AngularUi__Enabled"]="true",["AngularUi__CanonicalRoutes"]=canonical.ToString() });
    var prefix=canonical?"":"/ui";
    using var playwright=await Playwright.CreateAsync(); await using var browser=await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context=await browser.NewContextAsync(); var page=await context.NewPageAsync();
    var errors=new List<string>(); page.PageError+=(_,e)=>errors.Add(e);
    var path=prefix+"/app/engagements/"+f.EngagementId;
    var planningPath=$"/api/ui/engagements/{f.EngagementId:D}/planning";
    var profile=page.GetByRole(AriaRole.Region,new(){Name="Engagement profile",Exact=true});
    var (planningStatus, planningResponseBody) = await PlaywrightResponseCapture.RunAsync(page,
      request => request.Method=="GET" && new Uri(request.Url).AbsolutePath.Equals(planningPath,StringComparison.OrdinalIgnoreCase),
      async () =>
      {
        await page.GotoAsync(origin+"/auth/sign-in?returnUrl="+Uri.EscapeDataString(path));
        await Assertions.Expect(profile).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Region,new(){Name="Engagement planning",Exact=true}))
          .ToBeVisibleAsync();
      });
    Assert.True(planningStatus is >= 200 and < 300,
      $"Engagement planning returned HTTP {planningStatus}: {planningResponseBody}");
    await Assertions.Expect(profile).ToContainTextAsync("Synthetic annual audit profile");
    await Assertions.Expect(profile).ToContainTextAsync("2026-01-02 12:30 UTC");
    await Assertions.Expect(profile).ToContainTextAsync("9007199254740993");
    await Assertions.Expect(profile.GetByRole(AriaRole.Link,new(){Name="Client profile",Exact=true})).ToBeVisibleAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Professional work blocked",Exact=true})).ToBeVisibleAsync();
    var holds=page.GetByRole(AriaRole.Region,new(){Name="Holds and clearance gates",Exact=true});
    await Assertions.Expect(holds).ToContainTextAsync("27 recorded holds · 13 active · 14 released");
    await Assertions.Expect(holds.Locator("tbody tr")).ToHaveCountAsync(10);
    var planning=page.GetByRole(AriaRole.Region,new(){Name="Engagement planning",Exact=true});
    await Assertions.Expect(planning.GetByRole(AriaRole.Heading,new(){Name="Prepare budget version",Exact=true})).ToBeVisibleAsync();
    await planning.GetByLabel("Currency",new(){Exact=true}).FillAsync("USD");
    await planning.GetByLabel("Forecast minutes",new(){Exact=true}).FillAsync("123");
    await holds.GetByRole(AriaRole.Button,new(){Name="Next holds",Exact=true}).ClickAsync();
    await Assertions.Expect(holds).ToContainTextAsync("Page 2");
    await Assertions.Expect(planning.GetByLabel("Currency",new(){Exact=true})).ToHaveValueAsync("USD");
    await Assertions.Expect(planning.GetByLabel("Forecast minutes",new(){Exact=true})).ToHaveValueAsync("123");
    await page.ReloadAsync(); await Assertions.Expect(holds).ToContainTextAsync("Page 2");
    await holds.GetByLabel("Holds per page",new(){Exact=true}).SelectOptionAsync("25");
    await Assertions.Expect(holds.Locator("tbody tr")).ToHaveCountAsync(25);
    await Assertions.Expect(holds).ToContainTextAsync("Page 1");
    await page.SetViewportSizeAsync(390,844); Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));
    await using(var db=host.CreateDbContext()) {
      await db.RoleGrants.Where(g=>g.UserId==f.Admin.Id).ExecuteUpdateAsync(s=>s.SetProperty(g=>g.RevokedAt,DateTimeOffset.UtcNow)); }
    await page.GetByRole(AriaRole.Button,new(){Name="Refresh engagement",Exact=true}).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Engagement unavailable",Exact=true})).ToBeVisibleAsync();
    Assert.DoesNotContain("Synthetic annual audit profile",await page.Locator("body").InnerTextAsync());
    Assert.DoesNotContain("USD",await page.Locator("body").InnerTextAsync()); Assert.Empty(errors);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task AdministratorStaffingAndApprovalDoNotConferBudgetPreparation(bool canonical)
  {
    await using var host=await OwnedHost.StartAsync(startWorker:false,caseId:"ANGULAR-PLANNING-AUTHORITY-E2E");
    var f=host.Fixture;
    await using(var db=host.CreateDbContext()) {
      await BudgetPreparationReviewSeed.PopulateAsync(db,f);
      var draft=await AuditSphereOps.Application.Practice.PracticeTimeService.ReviseBudgetAsync(db,
        PbcSeed.Actor(f.Staff,"Manager"),new(f.EngagementId,"QAR",[new("Senior","AUDIT",60,"PLANNING")],0));
      Assert.True(draft.Succeeded,draft.Message);
    }
    var origin=await host.StartApiForIdentityAsync(f.Admin,new Dictionary<string,string> {
      ["AngularUi__Enabled"]="true",["AngularUi__CanonicalRoutes"]=canonical.ToString() });
    using var playwright=await Playwright.CreateAsync(); await using var browser=await PlaywrightBrowser.LaunchAsync(playwright);
    var page=await browser.NewPageAsync(); var errors=new List<string>();page.PageError+=(_,e)=>errors.Add(e);
    var path=(canonical?"":"/ui")+"/app/engagements/"+f.EngagementId;
    var planningPath=$"/api/ui/engagements/{f.EngagementId:D}/planning";
    var (planningStatus,planningResponseBody)=await PlaywrightResponseCapture.RunAsync(page,
      request=>request.Method=="GET" && new Uri(request.Url).AbsolutePath.Equals(planningPath,StringComparison.OrdinalIgnoreCase),
      async()=>
      {
        await page.GotoAsync(origin+"/auth/sign-in?returnUrl="+Uri.EscapeDataString(path));
        await Assertions.Expect(page.GetByRole(AriaRole.Region,new(){Name="Engagement profile",Exact=true})).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Region,new(){Name="Engagement planning",Exact=true}))
          .ToBeVisibleAsync();
      });
    Assert.True(planningStatus is >= 200 and < 300,
      $"Engagement planning returned HTTP {planningStatus}: {planningResponseBody}");
    var planning=page.GetByRole(AriaRole.Region,new(){Name="Engagement planning",Exact=true});
    await Assertions.Expect(planning.GetByRole(AriaRole.Heading,new(){Name="Assign staff",Exact=true})).ToBeVisibleAsync();
    await Assertions.Expect(planning.GetByRole(AriaRole.Button,new(){Name="Review budget approval",Exact=true})).ToBeVisibleAsync();
    await Assertions.Expect(planning.GetByRole(AriaRole.Region,new(){Name="Budget preparation",Exact=true})).ToHaveCountAsync(0);
    await page.SetViewportSizeAsync(390,844);
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));
    Assert.Empty(errors);
  }
  [Fact]
  [Trait("CaseId", "ANGULAR-COMMUNICATION-HISTORY-BOUNDS")]
  public async Task CommunicationHistoryKeepsFullCountAndKeyboardAccessToBoundedRows()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false, caseId: "ANGULAR-COMMUNICATION-HISTORY-BOUNDS");
    var f = host.Fixture;
    var createdAt = DateTimeOffset.UtcNow.AddMinutes(-10);
    await using (var db = host.CreateDbContext())
    {
      // Explicit recorded-email fixture; this is not a provider send or a delivery assertion.
      db.PbcCommunications.Add(new AuditSphereOps.Domain.Documents.PbcCommunication
      {
        Id = Guid.NewGuid(), FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        PbcRequestId = host.RequestId, AuthorUserId = f.Staff.Id,
        Kind = AuditSphereOps.Domain.Documents.PbcCommunicationKinds.Email,
        Subject = "Synthetic recorded PBC email", RecipientEmail = "synthetic@example.test",
        PortalUrl = "https://example.test/synthetic-pbc",
        Body = "Synthetic body excluded from the timeline", CreatedAt = DateTimeOffset.UtcNow,
        DeliveryState = AuditSphereOps.Domain.Documents.PbcDeliveryStates.Queued
      });
      db.CorrespondenceDispatchRecords.AddRange(Enumerable.Range(0, 201).Select(index =>
        new AuditSphereOps.Domain.Practice.CorrespondenceDispatchRecord
        {
          Id = Guid.NewGuid(), FirmId = f.FirmId, PracticeClientId = f.ClientId, EngagementId = f.EngagementId,
          Purpose = AuditSphereOps.Domain.Practice.CorrespondencePurposes.Commercial,
          RecipientContactId = Guid.NewGuid(), RecipientName = "Synthetic liaison",
          RecipientEmail = "synthetic@example.test", DocumentType = "ENGAGEMENT_LETTER",
          DocumentReference = $"SYNTHETIC-COMMUNICATION-{index:D3}", DocumentRevision = 1,
          DocumentSha256 = new string('a', 64), DispatchedByUserId = f.Admin.Id,
          DispatchedAt = createdAt.AddSeconds(index)
        }));
      await db.SaveChangesAsync();
    }
    var origin = await host.StartApiForIdentityAsync(f.Admin, new Dictionary<string, string>
    {
      ["AngularUi__Enabled"] = "true", ["AngularUi__CanonicalRoutes"] = "true"
    });
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    var page = await browser.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, error) => errors.Add(error);
    var path = $"/app/engagements/{f.EngagementId:D}";
    var communications = page.GetByRole(AriaRole.Region, new() { Name = "Engagement communications", Exact = true });
    var (status, responseBody) = await PlaywrightResponseCapture.RunAsync(page,
      request => request.Method == "GET" && new Uri(request.Url).AbsolutePath == $"/api/ui/engagements/{f.EngagementId:D}/communications",
      async () =>
      {
        await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(path));
        var messagesLink = page.GetByRole(AriaRole.Navigation, new() { Name = "Engagement sections" })
          .GetByRole(AriaRole.Link, new() { Name = "Messages", Exact = true });
        await messagesLink.ClickAsync();
      });
    Assert.Equal(200, status);
    await Assertions.Expect(communications).ToContainTextAsync("Showing the newest 200 of 202 recorded communications.");
    Assert.DoesNotContain("Synthetic body excluded from the timeline", responseBody, StringComparison.Ordinal);
    await Assertions.Expect(communications.Locator("tbody tr")).ToHaveCountAsync(200);
    await Assertions.Expect(communications).ToContainTextAsync("SYNTHETIC-COMMUNICATION-200");
    await Assertions.Expect(communications).Not.ToContainTextAsync("SYNTHETIC-COMMUNICATION-000");
    await Assertions.Expect(communications).Not.ToContainTextAsync("Synthetic body excluded from the timeline");
    await Assertions.Expect(communications.Locator("thead th[scope='col']")).ToHaveCountAsync(6);
    await Assertions.Expect(communications.Locator("tbody th[scope='row']")).ToHaveCountAsync(200);
    await page.SetViewportSizeAsync(390, 844);
    var scroll = communications.GetByRole(AriaRole.Region,
      new() { Name = "Recorded communications table; scroll horizontally if needed", Exact = true });
    await scroll.FocusAsync();
    await Assertions.Expect(scroll).ToBeFocusedAsync();
    for (var attempt = 0; attempt < 8 && !await scroll.EvaluateAsync<bool>("element => element.scrollLeft > 0"); attempt++)
      await scroll.PressAsync("ArrowRight");
    Assert.True(await scroll.EvaluateAsync<bool>("element => element.scrollLeft > 0"));
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));
    await using (var verify = host.CreateDbContext())
      Assert.Equal(201, await verify.CorrespondenceDispatchRecords.CountAsync(x => x.EngagementId == f.EngagementId));
    Assert.Empty(errors);
    await OwnedBrowserFixtureHandoff.WaitAsync(origin, path, "communication-history");
  }

}
