using Microsoft.Playwright;
using Xunit;

namespace AuditSphereOps.E2E.Tests;

public sealed class PlaywrightBrowserReuseTests
{
  [Fact]
  public async Task BrowserProcessIsSharedWhileTestContextsStayIsolated()
  {
    await using var firstSession = await PlaywrightBrowser.LaunchAsync();
    await using var secondSession = await PlaywrightBrowser.LaunchAsync();

    Assert.Same(firstSession.SharedBrowser, secondSession.SharedBrowser);

    await using var firstContext = await firstSession.NewContextAsync();
    await using var secondContext = await secondSession.NewContextAsync();
    await firstContext.AddCookiesAsync([
      new Cookie { Name = "fixture-isolation", Value = "first", Url = "http://auditsphere.example" }
    ]);

    Assert.Contains(await firstContext.CookiesAsync(), cookie => cookie.Name == "fixture-isolation");
    Assert.DoesNotContain(await secondContext.CookiesAsync(), cookie => cookie.Name == "fixture-isolation");
  }
}
