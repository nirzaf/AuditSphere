using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;

namespace AuditSphereOps.E2E.Tests;

public sealed class AngularShellNavigationJourneyTests
{
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  [Trait("CaseId", "ANGULAR-SHELL-NAVIGATION")]
  public async Task ResponsiveMenu_KeyboardFocus_ContextAndRevocation(bool canonical)
  {
    await using var host = await OwnedHost.StartAsync(startWorker:false, caseId:"ANGULAR-SHELL-NAVIGATION");
    var settings = new Dictionary<string,string>{["AngularUi__Enabled"]="true",["AngularUi__CanonicalRoutes"]=canonical.ToString()};
    var prefix = canonical ? "" : "/ui";
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Staff, settings);
    using var playwright = await Playwright.CreateAsync(); await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync(new(){ViewportSize=new(){Width=390,Height=844},ReducedMotion=ReducedMotion.Reduce});
    var page = await context.NewPageAsync(); var errors = new List<string>(); page.PageError += (_,error) => errors.Add(error);
    var progressReads = new List<string>();
    page.Request += (_, request) => {
      if (new Uri(request.Url).AbsolutePath == "/api/ui/portfolio/client-progress") progressReads.Add(request.Method);
    };
    await page.GotoAsync(origin+"/auth/sign-in?returnUrl="+Uri.EscapeDataString(prefix+"/app"));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Portfolio",Exact=true})).ToBeVisibleAsync();
    await Assertions.Expect(page.Locator("aside:has(> audit-workspace-navigation)")).ToBeHiddenAsync();
    var searchButton = page.GetByRole(AriaRole.Button, new() { Name = "Search", Exact = true });
    var accountMenu = page.Locator("audit-user-account summary[aria-label='Your account and profile']");
    await Assertions.Expect(searchButton).ToBeVisibleAsync();
    await searchButton.FocusAsync();
    await page.Keyboard.PressAsync("Tab");
    await Assertions.Expect(accountMenu).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Enter");
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Your profile", Exact = true })).ToBeVisibleAsync();
    await page.Keyboard.PressAsync("Escape");
    await Assertions.Expect(accountMenu).ToBeFocusedAsync();
    var menu = page.GetByRole(AriaRole.Button,new(){Name="Open navigation",Exact=true});
    await menu.FocusAsync(); await menu.PressAsync("Enter");
    var dialog = page.GetByRole(AriaRole.Dialog,new(){Name="Workspace navigation",Exact=true});
    await Assertions.Expect(dialog).ToBeVisibleAsync();
    var navigation = dialog.GetByRole(AriaRole.Navigation, new() { Name = "Workspace navigation", Exact = true });
    await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Workspace navigation", Exact = true })).ToHaveCountAsync(1);
    var portfolio = dialog.GetByRole(AriaRole.Link,new(){Name="Portfolio",Exact=true});
    var technicalLibrary = dialog.GetByRole(AriaRole.Link,new(){Name="Technical library",Exact=true});
    // Destination links arrive from the session-bound availability query after the dialog opens.
    // Wait for that server projection before asserting its role-specific omissions or tab order.
    await Assertions.Expect(portfolio).ToBeVisibleAsync();
    await Assertions.Expect(portfolio).ToHaveAttributeAsync("aria-current", "page");
    var close = dialog.GetByRole(AriaRole.Button,new(){Name="Close navigation",Exact=true});
    await Assertions.Expect(close).ToBeFocusedAsync();
    var groups = navigation.GetByRole(AriaRole.Button).And(navigation.Locator("button.disclosure"));
    foreach (var group in await groups.AllAsync())
    {
      if (await group.GetAttributeAsync("aria-expanded") == "false") await group.ClickAsync();
      await Assertions.Expect(group).ToHaveAttributeAsync("aria-expanded", "true");
      await Assertions.Expect(dialog.GetByRole(AriaRole.Link,new(){Name="Operations",Exact=true})).ToHaveCountAsync(0);
      await Assertions.Expect(dialog.GetByRole(AriaRole.Link,new(){Name="Accounting",Exact=true})).ToHaveCountAsync(0);
    }
    var knowledge = dialog.GetByRole(AriaRole.Button, new() { Name = "Knowledge Library", Exact = true });
    if (await knowledge.GetAttributeAsync("aria-expanded") == "true") await knowledge.ClickAsync();
    await Assertions.Expect(knowledge).ToHaveAttributeAsync("aria-expanded", "false");
    await knowledge.FocusAsync();
    await Assertions.Expect(knowledge).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Space");
    await Assertions.Expect(knowledge).ToHaveAttributeAsync("aria-expanded", "true");
    await Assertions.Expect(technicalLibrary).ToBeVisibleAsync();
    // Material correctly hides the background from accessibility while its modal is open.
    await Assertions.Expect(page.Locator("button.navigation-toggle")).ToHaveAttributeAsync("aria-expanded","true");
    var lastVisibleControl = navigation.Locator("a:visible, button:visible").Last;
    await Assertions.Expect(lastVisibleControl).ToBeVisibleAsync();
    await close.PressAsync("Shift+Tab");
    await Assertions.Expect(lastVisibleControl).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Tab"); await Assertions.Expect(close).ToBeFocusedAsync();
    await page.Keyboard.PressAsync("Escape"); await Assertions.Expect(dialog).ToHaveCountAsync(0); await Assertions.Expect(menu).ToBeFocusedAsync();
    await menu.PressAsync("Enter");
    await dialog.GetByRole(AriaRole.Button, new() { Name = "Firm Finance & Time", Exact = true }).ClickAsync();
    await dialog.GetByRole(AriaRole.Link,new(){Name="Time",Exact=true}).ClickAsync();
    await Assertions.Expect(dialog).ToHaveCountAsync(0);
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Practice time & task records",Exact=true})).ToBeVisibleAsync();
    await Assertions.Expect(page.Locator("main")).ToBeFocusedAsync();
    Assert.Equal(origin+prefix+"/app/practice/time",page.Url);
    await menu.ClickAsync(); await dialog.GetByRole(AriaRole.Link,new(){Name="Portfolio",Exact=true}).ClickAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Portfolio",Exact=true})).ToBeVisibleAsync();
    await page.GoBackAsync(); await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Practice time & task records",Exact=true})).ToBeVisibleAsync();
    await page.GoForwardAsync(); await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Portfolio",Exact=true})).ToBeVisibleAsync();
    Assert.Empty(progressReads);
    await page.GotoAsync(origin + prefix + "/app?search=synthetic&page=1");
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Portfolio", Exact = true })).ToBeVisibleAsync();
    await menu.ClickAsync();
    await Assertions.Expect(portfolio).ToHaveAttributeAsync("aria-current", "page");
    var progress = dialog.GetByRole(AriaRole.Link, new() { Name = "Client progress", Exact = true });
    await Assertions.Expect(progress).ToHaveAttributeAsync("href", prefix + "/app?view=progress");
    await progress.ClickAsync();
    await Assertions.Expect(dialog).ToHaveCountAsync(0);
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Client progress tracker", Exact = true })).ToBeVisibleAsync();
    Assert.Equal(origin + prefix + "/app?view=progress", page.Url);
    await menu.ClickAsync();
    await Assertions.Expect(navigation.Locator("a[aria-current='page']")).ToHaveCountAsync(1);
    await Assertions.Expect(progress).ToHaveAttributeAsync("aria-current", "page");
    await page.Keyboard.PressAsync("Escape");
    await page.GoBackAsync();
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Portfolio", Exact = true })).ToBeVisibleAsync();
    await menu.ClickAsync(); await Assertions.Expect(dialog).ToBeVisibleAsync(); await page.SetViewportSizeAsync(1100,800);
    await Assertions.Expect(dialog).ToHaveCountAsync(0); await Assertions.Expect(page.Locator("aside:has(> audit-workspace-navigation)")).ToBeVisibleAsync();
    await Assertions.Expect(menu).ToBeHiddenAsync(); await Assertions.Expect(page.Locator("main")).ToBeFocusedAsync();
    await VerifyDesktopAndMobileDensityAsync(page, menu, dialog, host.EvidenceRoot, canonical);
    await page.SetViewportSizeAsync(320,800);
    await page.GotoAsync(origin+prefix+"/app/accounting/journals");
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Adjustment journals",Exact=true})).ToBeVisibleAsync();
    await page.GetByRole(AriaRole.Link,new(){Name="Skip to main content",Exact=true}).PressAsync("Enter");
    await page.Keyboard.PressAsync("Tab");
    var backToAccounting=page.GetByRole(AriaRole.Link,new(){Name="← Back to accounting workspace",Exact=true});
    await Assertions.Expect(backToAccounting).ToBeFocusedAsync();
    Assert.True(await backToAccounting.EvaluateAsync<bool>("""
      element => {
        const rect=element.getBoundingClientRect();
        const hit=document.elementFromPoint(rect.x+rect.width/2,rect.y+rect.height/2);
        return rect.top>=0 && rect.bottom<=innerHeight && (hit===element || element.contains(hit));
      }
      """), "The first control after skip navigation must be visible, not covered by the shell header.");
    await page.GotoAsync(origin+prefix+"/app");
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Portfolio",Exact=true})).ToBeVisibleAsync();
    await menu.ClickAsync();
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));
    await Assertions.Expect(close).ToBeInViewportAsync();
    await using(var db=host.CreateDbContext())
    {var user=await db.Users.SingleAsync(x=>x.Id==host.Fixture.Staff.Id);user.SessionEpoch++;await db.SaveChangesAsync();}
    await Assertions.Expect(dialog).ToHaveCountAsync(0,new(){Timeout=15000});
    await Assertions.Expect(page.GetByRole(AriaRole.Heading,new(){Name="Access unavailable",Exact=true})).ToBeVisibleAsync();
    Assert.DoesNotContain("PBC TEST CLIENT",await page.Locator("body").InnerTextAsync());
    await Assertions.Expect(menu).ToHaveCountAsync(0);
    var clientOrigin=await host.StartApiForIdentityAsync(host.Fixture.Client,settings);
    await using var clientContext=await browser.NewContextAsync(new(){ViewportSize=new(){Width=390,Height=844}});
    var clientPage=await clientContext.NewPageAsync();
    await clientPage.GotoAsync(clientOrigin+"/auth/sign-in?returnUrl="+Uri.EscapeDataString(prefix+"/portal"));
    await Assertions.Expect(clientPage.GetByRole(AriaRole.Heading,new(){Name="Client portal",Exact=true})).ToBeVisibleAsync();
    await clientPage.GetByRole(AriaRole.Button,new(){Name="Open navigation",Exact=true}).ClickAsync();
    var clientDialog=clientPage.GetByRole(AriaRole.Dialog,new(){Name="Workspace navigation",Exact=true});
    await Assertions.Expect(clientDialog.GetByRole(AriaRole.Link)).ToHaveCountAsync(1);
    await Assertions.Expect(clientDialog.GetByRole(AriaRole.Link,new(){Name="Client portal",Exact=true})).ToHaveAttributeAsync("href",prefix+"/portal");
    Assert.DoesNotContain("Administration",await clientDialog.InnerTextAsync());
    Assert.DoesNotContain("Client progress",await clientDialog.InnerTextAsync());
    await clientPage.Keyboard.PressAsync("Escape");
    await Assertions.Expect(clientPage.GetByRole(AriaRole.Button,new(){Name="Open navigation",Exact=true})).ToBeFocusedAsync();
    Assert.Empty(errors);
  }

  private static async Task VerifyDesktopAndMobileDensityAsync(IPage page, ILocator menu, ILocator dialog, string evidence, bool canonical)
  {
    var sidebar = page.Locator("aside#workspace-navigation");
    var toggle = page.GetByRole(AriaRole.Button, new() { Name = "Compact sidebar navigation", Exact = true });
    await page.SetViewportSizeAsync(1440, 900);
    await Assertions.Expect(sidebar.GetByRole(AriaRole.Link, new() { Name = "Portfolio", Exact = true })).ToHaveAttributeAsync("aria-current", "page");
    await Assertions.Expect(sidebar.GetByRole(AriaRole.Link, new() { Name = "Client progress", Exact = true })).ToBeVisibleAsync();
    var workspaceLinkCount = await sidebar.Locator("[data-sidebar-group='workspace']").GetByRole(AriaRole.Link).CountAsync();
    Assert.Equal(256, await sidebar.EvaluateAsync<int>("element => Math.round(element.getBoundingClientRect().width)"));
    var library = sidebar.GetByRole(AriaRole.Button, new() { Name = "Knowledge Library", Exact = true });
    await library.ClickAsync();
    Assert.True(await library.EvaluateAsync<bool>("element => element.getBoundingClientRect().width >= element.closest('nav').clientWidth - 1"));
    var technicalLibrary = sidebar.GetByRole(AriaRole.Link, new() { Name = "Technical library", Exact = true });
    await Assertions.Expect(technicalLibrary).ToBeVisibleAsync();
    if (canonical) await page.ScreenshotAsync(new() { Path = Path.Combine(evidence, "sidebar-expanded.png") });
    await technicalLibrary.PressAsync("Escape");
    await Assertions.Expect(library).ToBeFocusedAsync();
    await Assertions.Expect(technicalLibrary).ToHaveCountAsync(0);
    await toggle.PressAsync("Enter");
    await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-pressed", "true");
    await Assertions.Expect(toggle).ToBeFocusedAsync();
    await Assertions.Expect(sidebar).ToHaveCSSAsync("width", "72px");
    Assert.Equal(72, await sidebar.EvaluateAsync<int>("element => Math.round(element.getBoundingClientRect().width)"));
    await Assertions.Expect(sidebar.GetByRole(AriaRole.Link)).ToHaveCountAsync(workspaceLinkCount);
    await Assertions.Expect(sidebar.GetByRole(AriaRole.Link, new() { Name = "Client progress", Exact = true })).ToBeVisibleAsync();
    if (canonical) await page.ScreenshotAsync(new() { Path = Path.Combine(evidence, "sidebar-rail.png") });
    await page.ReloadAsync();
    await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-pressed", "true");
    await page.SetViewportSizeAsync(390, 420);
    await Assertions.Expect(menu).ToBeVisibleAsync();
    Assert.True(await page.Locator("main").EvaluateAsync<bool>(
      "element => element.getBoundingClientRect().width >= element.parentElement.clientWidth - 1"),
      "The stored desktop rail must not constrain mobile content.");
    await menu.PressAsync("Enter");
    await Assertions.Expect(dialog.GetByRole(AriaRole.Link, new() { Name = "Client progress", Exact = true })).ToBeVisibleAsync();
    await page.Keyboard.PressAsync("Escape");
    await Assertions.Expect(dialog).ToHaveCountAsync(0);
    await page.SetViewportSizeAsync(1440, 900);
    await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-pressed", "true");
    await library.PressAsync("Enter");
    await Assertions.Expect(toggle).ToHaveAttributeAsync("aria-pressed", "false");
    await Assertions.Expect(library).ToHaveAttributeAsync("aria-expanded", "true");
    await Assertions.Expect(library).ToBeFocusedAsync();
    await Assertions.Expect(technicalLibrary).ToBeVisibleAsync();

    foreach (var width in new[] { 1440, 1280, 1024, 768, 701, 700, 390, 320 })
    {
      await page.SetViewportSizeAsync(width, 420);
      if (width > 700)
      {
        await Assertions.Expect(sidebar).ToBeVisibleAsync();
        await Assertions.Expect(menu).ToBeHiddenAsync();
        await library.ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(library).ToBeInViewportAsync();
        Assert.True(await library.EvaluateAsync<bool>("element => element.getBoundingClientRect().height >= 44"));
      }
      else
      {
        await Assertions.Expect(sidebar).ToHaveCountAsync(0);
        await menu.ClickAsync();
        var close = dialog.GetByRole(AriaRole.Button, new() { Name = "Close navigation", Exact = true });
        await Assertions.Expect(close).ToBeInViewportAsync();
        var mobileLibrary = dialog.GetByRole(AriaRole.Button, new() { Name = "Knowledge Library", Exact = true });
        await mobileLibrary.ClickAsync();
        await Assertions.Expect(close).ToBeInViewportAsync();
        if (canonical && width == 390) await page.ScreenshotAsync(new() { Path = Path.Combine(evidence, "sidebar-mobile.png") });
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(dialog).ToHaveCountAsync(0);
      }
      Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"),
        $"Workspace shell overflow at {width} CSS px.");
    }
  }
}
