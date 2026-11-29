using System.Text.Json.Nodes;
using AuditSphereOps.Application.Completion;
using AuditSphereOps.Application.Reviews;
using AuditSphereOps.Application.Security;
using AuditSphereOps.Domain.Audit;
using AuditSphereOps.Domain.Completion;
using AuditSphereOps.Domain.Engagements;
using AuditSphereOps.Domain.Records;
using AuditSphereOps.Domain.Shared;
using AuditSphereOps.Domain.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace AuditSphereOps.E2E.Tests;

[Trait("Category", "ReleaseAndRecords")]
public sealed class AngularReleaseParityJourneyTests
{
  [Fact]
  [Trait("CaseId", "AS-PAR-002-ANGULAR-RELEASE-01")]
  public async Task ExpiredProtectionBlocksIssueAndReleaseDetailsClearOnScopeChangeAndRevocation()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "AS-PAR-002-ANGULAR-RELEASE-01", requireProtectionAttestation: true);
    var f = host.Fixture;
    var artifact = "synthetic-angular-release-artifact"u8.ToArray();
    var digest = Hashing.Sha256Hex(artifact);
    var workpaperId = Guid.NewGuid();
    var siblingEngagementId = Guid.NewGuid();
    var siblingStaff = PbcSeed.User(f.FirmId, "Staff");
    Guid candidateId;
    var reviewer = PbcSeed.Actor(f.Reviewer, "Reviewer");
    var partner = PbcSeed.Actor(f.Admin, "Administrator");

    await using (var db = host.CreateDbContext())
    {
      db.RoleGrants.Add(PbcSeed.Grant(f.FirmId, f.Staff, "Partner", f.ClientId, f.EngagementId));
      db.Engagements.Add(new Engagement
      {
        Id = siblingEngagementId, FirmId = f.FirmId, PracticeClientId = f.ClientId,
        Status = "Active", ProfessionalWorkBlocked = false, CreatedAt = DateTimeOffset.UtcNow
      });
      db.Users.Add(siblingStaff);
      db.RoleGrants.Add(PbcSeed.Grant(f.FirmId, siblingStaff, "Staff", f.ClientId, siblingEngagementId));
      db.Workpapers.Add(new Workpaper
      {
        Id = workpaperId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        ActorId = f.Staff.Id, Index = "R-ANGULAR-RELEASE", Title = "Synthetic Angular release candidate",
        Objective = "Exercise Angular release evidence gates", TemplateVersion = "SYNTHETIC-v1",
        Procedure = "Synthetic procedure", Status = WorkpaperStatuses.Working, CreatedAt = DateTimeOffset.UtcNow
      });
      await db.SaveChangesAsync();

      var approval = await ApprovalService.CreateAsync(db, reviewer,
        new CreateApprovalRequest("WORKPAPER", workpaperId, 1, 1, 1, digest));
      Assert.True(approval.Succeeded, approval.Message);
      var candidate = await ReleaseService.CreateCandidateAsync(db, partner,
        new CreateReleaseCandidateRequest(approval.Value!, "WORKPAPER", workpaperId, 1, 1, 1, digest));
      Assert.True(candidate.Succeeded, candidate.Message);
      candidateId = candidate.Value;

      var checkpointStore = new LocalAppendOnlyCheckpointStore(Path.Combine(host.RunRoot, "checkpoints"));
      var checkpoint = await ReleaseCheckpointService.RecordCheckpointDirectAsync(db, checkpointStore, partner,
        new RecordReleaseCheckpointRequest(candidateId, 1, "synthetic-angular-release-checkpoint", digest, artifact));
      Assert.True(checkpoint.Succeeded, checkpoint.Message);
      db.ProtectionAttestations.Add(new ProtectionAttestation
      {
        Id = Guid.CreateVersion7(), FirmId = f.FirmId, ClientId = f.ClientId,
        EngagementId = f.EngagementId, ArtifactId = workpaperId, ArtifactHash = digest,
        Binding = "synthetic://audit-sphere-test/records", ProfileId = "AUDITSPHERE-SYNTHETIC-RECORD",
        ProfileVersion = 1, ObservedState = "PROTECTED", VerificationTime = DateTimeOffset.UtcNow.AddDays(-2),
        Verifier = "synthetic-fixture", ExpiryTime = DateTimeOffset.UtcNow.AddMinutes(-1),
        RecheckRule = "TEST_ONLY", CreatedAt = DateTimeOffset.UtcNow.AddDays(-2)
      });
      await db.SaveChangesAsync();
    }

    await using (var db = host.CreateDbContext())
    {
      var blocked = await ReleaseService.IssueAsync(db, partner,
        new IssueReleaseRequest(candidateId, 1, digest, "synthetic-angular-release-checkpoint"),
        new ReleaseSafetyOptions { RequireExternalCheckpointBeforeDelivery = true, RequireProtectionAttestation = true });
      Assert.False(blocked.Succeeded);
      Assert.Contains("Protection attestation has expired", blocked.Message, StringComparison.Ordinal);
    }
    await using (var db = host.CreateDbContext())
      Assert.Empty(await db.Releases.AsNoTracking().Where(x => x.ReleaseCandidateId == candidateId).ToListAsync());

    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    var siblingOrigin = await host.StartApiForIdentityAsync(siblingStaff);
    await using (var siblingContext = await browser.NewContextAsync())
    {
      var siblingPage = await siblingContext.NewPageAsync();
      var path = $"/app/releases/{candidateId:D}";
      await siblingPage.GotoAsync(siblingOrigin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(path));
      await Assertions.Expect(siblingPage.GetByRole(AriaRole.Alert))
        .ToContainTextAsync("The candidate is not available in the current firm scope.");
      var siblingBody = await siblingPage.Locator("main").InnerTextAsync();
      Assert.DoesNotContain(digest, siblingBody, StringComparison.Ordinal);
      Assert.DoesNotContain(candidateId.ToString("D"), siblingBody, StringComparison.OrdinalIgnoreCase);
      Assert.DoesNotContain("AUDITSPHERE-SYNTHETIC-RECORD", siblingBody, StringComparison.Ordinal);
      Assert.DoesNotContain("synthetic-angular-release-checkpoint", siblingBody, StringComparison.Ordinal);
    }

    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var pageErrors = new List<string>();
    page.PageError += (_, error) => pageErrors.Add(error);
    var route = $"/app/releases/{candidateId:D}";
    await page.GotoAsync(host.StaffUrl + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(route));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Release candidate", Exact = true }))
      .ToBeVisibleAsync();
    await page.GetByText(digest, new() { Exact = true }).WaitForAsync(new() { Timeout = 15000 });
    var candidateReads = 0;
    var issuePosts = 0;
    page.Request += (_, request) =>
    {
      if (request.Method == "GET" && request.Url.EndsWith($"/api/ui/releases/{candidateId:D}", StringComparison.Ordinal)) candidateReads++;
      if (request.Method == "POST" && request.Url.Contains("/issue", StringComparison.Ordinal)) issuePosts++;
    };
    await page.RunAndWaitForResponseAsync(
      () => page.GetByRole(AriaRole.Button, new() { Name = "Refresh candidate", Exact = true }).ClickAsync(),
      response => response.Request.Method == "GET" && response.Url.EndsWith($"/api/ui/releases/{candidateId:D}", StringComparison.Ordinal));
    await page.GetByText(digest, new() { Exact = true }).WaitForAsync();
    Assert.True(candidateReads > 0);
    Assert.Equal(0, issuePosts);
    var body = await page.Locator("main").InnerTextAsync();
    Assert.Contains("expired — Profile AUDITSPHERE-SYNTHETIC-RECORD", body, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("No external records-provider acceptance is claimed", body, StringComparison.Ordinal);
    Assert.DoesNotContain("verified — Profile AUDITSPHERE-SYNTHETIC-RECORD", body, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("Required preflight evidence is incomplete.", body, StringComparison.Ordinal);
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Issue release", Exact = true }))
      .ToBeDisabledAsync();

    foreach (var width in new[] { 320, 390, 760, 1024, 1440, 1920 })
    {
      await page.SetViewportSizeAsync(width, 900);
      await page.WaitForFunctionAsync("expected => document.documentElement.clientWidth === expected", width);
      var documentWidth = await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth");
      Assert.True(documentWidth <= width + 1, $"Release page is {documentWidth}px wide at {width}px.");
    }
    var checkpointPanel = page.GetByRole(AriaRole.Region, new() { Name = "Request exact external checkpoint", Exact = true });
    var releaseKey = page.GetByRole(AriaRole.Region, new() { Name = "Issue exact package", Exact = true })
      .GetByLabel("Authorized release key", new() { Exact = true });
    var portfolioLink = page.GetByRole(AriaRole.Navigation, new() { Name = "Breadcrumb", Exact = true })
      .GetByRole(AriaRole.Link, new() { Name = "Portfolio", Exact = true });
    await portfolioLink.FocusAsync();
    await page.Keyboard.PressAsync("Tab");
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Refresh candidate", Exact = true })).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Tab");
    await Assertions.Expect(checkpointPanel.GetByLabel("Exact candidate manifest file", new() { Exact = true })).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Tab");
    await Assertions.Expect(checkpointPanel.GetByLabel("Authorized release key", new() { Exact = true })).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Tab");
    await Assertions.Expect(checkpointPanel.GetByRole(AriaRole.Checkbox)).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Tab");
    await Assertions.Expect(releaseKey).ToBeFocusedAsync();
    await Assertions.Expect(releaseKey).ToHaveCSSAsync("outline-style", "solid");

    // A well-formed response for another candidate must not expose its evidence or issue controls.
    var readPattern = $"**/api/ui/releases/{candidateId:D}";
    await page.RouteAsync(readPattern, async intercepted =>
    {
      await using var response = await intercepted.FetchAsync();
      var json = JsonNode.Parse(await response.TextAsync())!.AsObject();
      json["id"] = Guid.NewGuid().ToString("D");
      await intercepted.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = json.ToJsonString() });
    });
    await page.GetByRole(AriaRole.Button, new() { Name = "Refresh candidate", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Unsupported response.");
    Assert.DoesNotContain(digest, await page.Locator("main").InnerTextAsync(), StringComparison.Ordinal);
    await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Issue release", Exact = true })).ToHaveCountAsync(0);
    await page.UnrouteAsync(readPattern);
    await page.GetByRole(AriaRole.Button, new() { Name = "Refresh candidate", Exact = true }).ClickAsync();
    await page.GetByText(digest, new() { Exact = true }).WaitForAsync();
    await page.RouteAsync(readPattern, intercepted => intercepted.FulfillAsync(new() { Status = 503, ContentType = "application/json", Body = "{}" }));
    await page.GetByRole(AriaRole.Button, new() { Name = "Refresh candidate", Exact = true }).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Temporarily unavailable. Retry shortly.");
    Assert.DoesNotContain(digest, await page.Locator("main").InnerTextAsync(), StringComparison.Ordinal);
    await page.UnrouteAsync(readPattern);
    await page.GetByRole(AriaRole.Button, new() { Name = "Refresh candidate", Exact = true }).ClickAsync();
    await page.GetByText(digest, new() { Exact = true }).WaitForAsync();
    Assert.Equal(0, issuePosts);

    var documentToken = Guid.NewGuid().ToString("N");
    await page.EvaluateAsync("token => window.__releaseParityToken = token", documentToken);
    await page.EvaluateAsync("path => { history.pushState({}, '', path); dispatchEvent(new PopStateEvent('popstate')); }",
      $"/app/releases/{Guid.NewGuid():D}");
    await Assertions.Expect(page.GetByRole(AriaRole.Alert))
      .ToContainTextAsync("The candidate is not available in the current firm scope.");
    body = await page.Locator("main").InnerTextAsync();
    Assert.DoesNotContain(digest, body, StringComparison.Ordinal);
    Assert.DoesNotContain("AUDITSPHERE-SYNTHETIC-RECORD", body, StringComparison.Ordinal);
    Assert.DoesNotContain("synthetic-angular-release-checkpoint", body, StringComparison.Ordinal);
    Assert.Equal(documentToken, await page.EvaluateAsync<string>("() => window.__releaseParityToken"));

    await page.EvaluateAsync("path => { history.pushState({}, '', path); dispatchEvent(new PopStateEvent('popstate')); }", route);
    await page.GetByText(digest, new() { Exact = true }).WaitForAsync(new() { Timeout = 15000 });
    await using (var db = host.CreateDbContext())
    {
      var grants = await db.RoleGrants.Where(x => x.FirmId == f.FirmId && x.UserId == f.Staff.Id &&
        x.RevokedAt == null && (x.Role == "Partner" || x.Role == "Staff")).ToListAsync();
      Assert.NotEmpty(grants);
      foreach (var grant in grants)
      {
        var revoked = await RoleAdministrationService.RevokeRoleGrantAsync(db, partner,
          new RevokeRoleGrantRequest(grant.Id));
        Assert.True(revoked.Succeeded, revoked.Message);
      }
    }
    await page.ReloadAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToBeVisibleAsync(new() { Timeout = 15000 });
    body = await page.Locator("main").InnerTextAsync();
    Assert.DoesNotContain(digest, body, StringComparison.Ordinal);
    Assert.DoesNotContain("AUDITSPHERE-SYNTHETIC-RECORD", body, StringComparison.Ordinal);
    Assert.DoesNotContain("synthetic-angular-release-checkpoint", body, StringComparison.Ordinal);
    Assert.DoesNotContain(pageErrors, x => x.Contains("unhandled", StringComparison.OrdinalIgnoreCase));
    await using (var db = host.CreateDbContext())
      Assert.Empty(await db.Releases.AsNoTracking().Where(x => x.ReleaseCandidateId == candidateId).ToListAsync());
  }

  [Fact]
  [Trait("CaseId", "AS-PAR-002-ANGULAR-RELEASE-RECOVERY-01")]
  public async Task VerifiedCandidateLostIssueResponseReconcilesWithoutRetainingKeyOrDuplicatingRelease()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false,
      caseId: "AS-PAR-002-ANGULAR-RELEASE-RECOVERY-01", requireProtectionAttestation: true);
    var f = host.Fixture;
    var artifact = "synthetic-angular-release-recovery-artifact"u8.ToArray();
    var digest = Hashing.Sha256Hex(artifact);
    var workpaperId = Guid.NewGuid();
    var reviewer = PbcSeed.Actor(f.Reviewer, "Reviewer");
    var partner = PbcSeed.Actor(f.Admin, "Administrator");
    const string issueKey = "synthetic-angular-release-recovery";
    const string wrongIssueKey = "synthetic-angular-release-recovery-wrong-key";
    var now = DateTimeOffset.UtcNow;
    Guid candidateId;

    await using (var db = host.CreateDbContext())
    {
      db.RoleGrants.Add(PbcSeed.Grant(f.FirmId, f.Staff, "Partner", f.ClientId, f.EngagementId));
      db.Workpapers.Add(new Workpaper
      {
        Id = workpaperId, FirmId = f.FirmId, ClientId = f.ClientId, EngagementId = f.EngagementId,
        ActorId = f.Staff.Id, Index = "R-ANGULAR-RELEASE-RECOVERY", Title = "Synthetic Angular release recovery",
        Objective = "Exercise verified release and uncertain-result recovery", TemplateVersion = "SYNTHETIC-v1",
        Procedure = "Synthetic procedure", Status = WorkpaperStatuses.Working, CreatedAt = now
      });
      await db.SaveChangesAsync();

      var approval = await ApprovalService.CreateAsync(db, reviewer,
        new CreateApprovalRequest("WORKPAPER", workpaperId, 1, 1, 1, digest));
      Assert.True(approval.Succeeded, approval.Message);
      var candidate = await ReleaseService.CreateCandidateAsync(db, partner,
        new CreateReleaseCandidateRequest(approval.Value!, "WORKPAPER", workpaperId, 1, 1, 1, digest));
      Assert.True(candidate.Succeeded, candidate.Message);
      candidateId = candidate.Value;

      var checkpointStore = new LocalAppendOnlyCheckpointStore(Path.Combine(host.RunRoot, "checkpoints"));
      var checkpoint = await ReleaseCheckpointService.RecordCheckpointDirectAsync(db, checkpointStore, partner,
        new RecordReleaseCheckpointRequest(candidateId, 1, issueKey, digest, artifact));
      Assert.True(checkpoint.Succeeded, checkpoint.Message);
      db.ProtectionAttestations.Add(new ProtectionAttestation
      {
        Id = Guid.CreateVersion7(), FirmId = f.FirmId, ClientId = f.ClientId,
        EngagementId = f.EngagementId, ArtifactId = workpaperId, ArtifactHash = digest,
        Binding = "synthetic://audit-sphere-test/records", ProfileId = "AUDITSPHERE-SYNTHETIC-RECORD",
        ProfileVersion = 1, ObservedState = "PROTECTED", VerificationTime = now,
        Verifier = "synthetic-fixture", ExpiryTime = now.AddDays(1),
        RecheckRule = "TEST_ONLY", CreatedAt = now
      });
      await db.SaveChangesAsync();
    }

    var origin = host.StaffUrl;
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var pageErrors = new List<string>();
    page.PageError += (_, error) => pageErrors.Add(error);
    var path = $"/app/releases/{candidateId:D}";
    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString(path));
    await Assertions.Expect(page.GetByText("verified — Profile AUDITSPHERE-SYNTHETIC-RECORD", new() { Exact = false }))
      .ToBeVisibleAsync();
    var keyInput = page.GetByRole(AriaRole.Region, new() { Name = "Issue exact package", Exact = true })
      .GetByLabel("Authorized release key", new() { Exact = true });
    var issueButton = page.GetByRole(AriaRole.Button, new() { Name = "Issue release", Exact = true });
    var posts = 0;
    var responseStatuses = new List<int>();
    var responseBodies = new List<string>();
    await page.RouteAsync($"**/api/ui/releases/{candidateId:D}/issue", async route =>
    {
      if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
      var attempt = Interlocked.Increment(ref posts);
      await using var response = await route.FetchAsync();
      responseStatuses.Add(response.Status);
      responseBodies.Add(await response.TextAsync());
      if (attempt == 1)
      {
        Assert.Equal(400, response.Status);
        await route.FulfillAsync(new() { Response = response });
        return;
      }

      Assert.Equal(200, response.Status);
      await Assertions.Expect(keyInput).ToHaveValueAsync("");
      await route.AbortAsync("failed");
    });

    await keyInput.FillAsync(wrongIssueKey);
    await Assertions.Expect(issueButton).ToBeEnabledAsync();
    await issueButton.ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToBeVisibleAsync();
    await Assertions.Expect(keyInput).ToHaveValueAsync("");
    Assert.Contains("READY", await page.GetByLabel("Release candidate status").InnerTextAsync(),
      StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain(wrongIssueKey,
      await page.EvaluateAsync<string>("() => JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage)])"),
      StringComparison.Ordinal);

    await using (var db = host.CreateDbContext())
    {
      Assert.Equal(ReleaseStates.Ready,
        (await db.ReleaseCandidates.AsNoTracking().SingleAsync(x => x.Id == candidateId)).Status);
      Assert.Empty(await db.Releases.AsNoTracking().Where(x => x.ReleaseCandidateId == candidateId).ToListAsync());
      Assert.Empty(await db.DurableOperations.AsNoTracking().Where(x =>
        x.OperationKind == "ReleaseDelivery.v1" && x.TargetId == candidateId).ToListAsync());
      Assert.Equal(issueKey,
        (await db.ReleaseCheckpoints.AsNoTracking().SingleAsync(x => x.ReleaseCandidateId == candidateId))
        .AuthorizedReleaseKey);
    }

    await keyInput.FillAsync(issueKey);
    await Assertions.Expect(issueButton).ToBeEnabledAsync();
    await issueButton.ClickAsync();

    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Issued", Exact = true }))
      .ToBeVisibleAsync(new() { Timeout = 15000 });
    await Assertions.Expect(page.GetByText("Release confirmed: the current candidate is issued.", new() { Exact = true }))
      .ToBeVisibleAsync();
    Assert.Equal(2, posts);
    Assert.Equal(2, responseStatuses.Count);
    Assert.InRange(responseStatuses[0], 400, 499);
    Assert.Equal(200, responseStatuses[1]);
    foreach (var body in responseBodies)
    {
      Assert.DoesNotContain(wrongIssueKey, body, StringComparison.Ordinal);
      Assert.DoesNotContain(issueKey, body, StringComparison.Ordinal);
    }
    Assert.Equal(0, await page.GetByLabel("Authorized release key", new() { Exact = true }).CountAsync());
    var browserStorage = await page.EvaluateAsync<string>("() => JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage)])");
    Assert.DoesNotContain(issueKey, browserStorage, StringComparison.Ordinal);
    Assert.DoesNotContain(wrongIssueKey, browserStorage, StringComparison.Ordinal);
    Assert.Empty(pageErrors);

    await using (var db = host.CreateDbContext())
    {
      var release = await db.Releases.AsNoTracking().SingleAsync(x => x.ReleaseCandidateId == candidateId);
      Assert.Equal(ReleaseStates.Issued, (await db.ReleaseCandidates.AsNoTracking().SingleAsync(x => x.Id == candidateId)).Status);
      Assert.Single(await db.DurableOperations.AsNoTracking().Where(x => x.TargetId == release.Id &&
        x.OperationKind == "ReleaseDelivery.v1").ToListAsync());
    }
  }
}
