using Microsoft.Playwright;

namespace AuditSphereOps.E2E.Tests;

/// <summary>
/// US-012 source search and shortcut acceptance beyond request deduplication: the global slash shortcut
/// focuses authorized search from page content, Escape dismisses results without leaving stale state,
/// and the shortcut refuses to hijack slash typed inside a form field. A real screen-reader and wider
/// locale acceptance remain separate gates.
/// </summary>
public sealed class AngularSearchShortcutAcceptanceTests
{
  private readonly Xunit.Abstractions.ITestOutputHelper output;
  public AngularSearchShortcutAcceptanceTests(Xunit.Abstractions.ITestOutputHelper output) => this.output = output;

  [Fact]
  [Trait("CaseId", "ANGULAR-SEARCH-SHORTCUT-E2E")]
  public async Task SlashShortcutFocusesSearch_EscapeDismisses_AndFieldsKeepTheirSlash()
  {
    await using var host = await OwnedHost.StartAsync(startWorker: false, caseId: "ANGULAR-SEARCH-SHORTCUT-E2E");
    var origin = await host.StartApiForIdentityAsync(host.Fixture.Staff,
      new Dictionary<string, string> { ["AngularUi__Enabled"] = "true" });
    using var playwright = await Playwright.CreateAsync();
    await using var browser = await PlaywrightBrowser.LaunchAsync(playwright);
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    var errors = new List<string>();
    page.PageError += (_, e) => errors.Add(e);

    await page.GotoAsync(origin + "/auth/sign-in?returnUrl=" + Uri.EscapeDataString("/ui/app"));
    await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Portfolio", Exact = true })).ToBeVisibleAsync();

    var searchCombobox = page.GetByRole(AriaRole.Combobox, new() { Name = "Search your workspace", Exact = true });
    var searchField = page.Locator("input").And(page.GetByLabel("Search your workspace", new() { Exact = true }));
    var body = page.Locator("main");

    // Slash from page content focuses authorized search without touching the pointer.
    await body.ClickAsync(new LocatorClickOptions { Position = new() { X = 5, Y = 5 } });
    await page.Keyboard.PressAsync("/");
    await Assertions.Expect(searchCombobox).ToBeFocusedAsync();

    // Results arrive through the authorized contract and Escape dismisses them in place.
    var searchRegion = page.GetByRole(AriaRole.Region, new() { Name = "Global search", Exact = true });
    await searchField.FillAsync("PBC");
    var status = searchRegion.GetByRole(AriaRole.Status);
    await Assertions.Expect(status).ToContainTextAsync("results", new() { Timeout = 15000 });
    await AssertReadableSearchAsync(searchField);
    await searchField.PressAsync("Escape");
    await Assertions.Expect(status).ToHaveCountAsync(0);
    await Assertions.Expect(searchField).ToBeFocusedAsync();

    await searchRegion.GetByRole(AriaRole.Button, new() { Name = "Search", Exact = true }).ClickAsync();
    await Assertions.Expect(status).ToContainTextAsync("results");
    await searchRegion.GetByRole(AriaRole.Button, new() { Name = "Close search results", Exact = true }).PressAsync("Enter");
    await Assertions.Expect(status).ToHaveCountAsync(0);
    await Assertions.Expect(searchField).ToBeFocusedAsync();

    await searchField.FillAsync("synthetic-no-match-728114");
    await Assertions.Expect(status).ToContainTextAsync("0 results");
    await Assertions.Expect(searchRegion.GetByText("Try a different name or reference.", new() { Exact = true })).ToBeVisibleAsync();
    await searchField.PressAsync("Escape");

    // A slash typed inside a real field belongs to that field: search is not hijacked.
    var filter = page.GetByRole(AriaRole.Textbox, new() { Name = "Search client name or ID", Exact = true });
    await filter.ClickAsync();
    await filter.PressSequentiallyAsync("/");
    await Assertions.Expect(filter).ToHaveValueAsync("/");
    await Assertions.Expect(searchField).Not.ToBeFocusedAsync();

    await page.SetViewportSizeAsync(320, 780);
    await searchField.FillAsync("PBC");
    await Assertions.Expect(status).ToContainTextAsync("results");
    await AssertReadableSearchAsync(searchField);
    Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= innerWidth + 1"));

    Assert.Empty(errors);
    output.WriteLine("US-012 search shortcut journey completed with zero page errors.");
  }

  private async Task AssertReadableSearchAsync(ILocator searchField)
  {
    var contrast = await searchField.EvaluateAsync<double[]>(
      """
      input => {
        const header = input.closest('.app-header');
        const label = input.labels[0];
        const luminance = color => {
          const channels = color.match(/[0-9.]+/g).slice(0, 3).map(value => {
            const channel = Number(value) / 255;
            return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
          });
          return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
        };
        const background = luminance(getComputedStyle(header).backgroundColor);
        const ratios = [input, label].map(element => {
          const ink = luminance(getComputedStyle(element).color);
          return (Math.max(ink, background) + 0.05) / (Math.min(ink, background) + 0.05);
        });
        const field = input.closest('mat-form-field').getBoundingClientRect();
        const results = input.closest('section').querySelector('[aria-label="Search results"]').getBoundingClientRect();
        return [...ratios, results.top - field.bottom];
      }
      """);
    output.WriteLine($"Search contrast on the shell background. Query {contrast[0]:F2}:1, label {contrast[1]:F2}:1. Results gap {contrast[2]:F1} CSS px.");
    Assert.True(contrast[0] >= 4.5 && contrast[1] >= 4.5,
      $"Search query and label need 4.5:1 contrast. Query {contrast[0]:F2}:1, label {contrast[1]:F2}:1.");
    Assert.True(contrast[2] >= 0, $"Search results overlap the field by {-contrast[2]:F1} CSS px.");
  }
}
