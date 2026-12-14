using Microsoft.Playwright;

namespace AuditSphereOps.E2E.Tests;

internal static class PlaywrightBrowser
{
  private static readonly SemaphoreSlim LaunchGate = new(1, 1);
  private static IPlaywright? sharedPlaywright;
  private static IBrowser? sharedBrowser;
  private static bool processExitHandlerRegistered;

  public static async Task<PlaywrightBrowserSession> LaunchAsync()
  {
    var browserName = Environment.GetEnvironmentVariable("E2E_BROWSER")?.Trim().ToLowerInvariant();
    if (!string.IsNullOrEmpty(browserName) && browserName != "chrome")
      throw new InvalidOperationException($"Only Google Chrome is supported for E2E_BROWSER; received '{browserName}'.");

    await LaunchGate.WaitAsync();
    try
    {
      if (sharedBrowser is null || !sharedBrowser.IsConnected)
      {
        sharedPlaywright?.Dispose();
        var playwright = await Playwright.CreateAsync();
        sharedPlaywright = playwright;
        try
        {
          sharedBrowser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
          {
            Channel = "chrome",
            Headless = true
          });
        }
        catch
        {
          sharedPlaywright.Dispose();
          sharedPlaywright = null;
          throw;
        }

        if (!processExitHandlerRegistered)
        {
          AppDomain.CurrentDomain.ProcessExit += (_, _) => CloseSharedBrowserAtProcessExit();
          processExitHandlerRegistered = true;
        }
      }

      return new PlaywrightBrowserSession(sharedBrowser ??
        throw new InvalidOperationException("The shared Chrome browser did not start."));
    }
    finally
    {
      LaunchGate.Release();
    }
  }

  private static void CloseSharedBrowserAtProcessExit()
  {
    try
    {
      sharedBrowser?.CloseAsync().GetAwaiter().GetResult();
    }
    catch
    {
      // The process is exiting; browser cleanup must not mask the test-runner result.
    }
    finally
    {
      sharedPlaywright?.Dispose();
    }
  }
}

internal sealed class PlaywrightBrowserSession(IBrowser browser) : IAsyncDisposable
{
  private readonly object sync = new();
  private readonly List<IBrowserContext> contexts = [];
  private bool disposed;

  internal IBrowser SharedBrowser => browser;

  public async Task<IBrowserContext> NewContextAsync(BrowserNewContextOptions? options = null)
  {
    var context = await browser.NewContextAsync(options);
    lock (sync)
    {
      if (!disposed)
      {
        contexts.Add(context);
        return context;
      }
    }

    await context.CloseAsync();
    throw new ObjectDisposedException(nameof(PlaywrightBrowserSession));
  }

  public async Task<IPage> NewPageAsync()
  {
    var context = await NewContextAsync();
    return await context.NewPageAsync();
  }

  public async ValueTask DisposeAsync()
  {
    IBrowserContext[] ownedContexts;
    lock (sync)
    {
      if (disposed)
        return;
      disposed = true;
      ownedContexts = [.. contexts];
      contexts.Clear();
    }

    foreach (var context in ownedContexts)
      await context.CloseAsync();
  }
}
