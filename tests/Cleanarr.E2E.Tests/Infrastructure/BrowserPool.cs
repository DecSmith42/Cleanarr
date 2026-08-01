using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     A reference-counted handle on the process-wide Chromium instance. The browser is launched by the
///     first scenario fixture that needs it and is closed - together with the Playwright driver process
///     and its temporary profile directory - as soon as the last fixture releases its lease, so no
///     browser or driver survives the test run.
/// </summary>
public sealed class BrowserLease : IAsyncDisposable
{
    private int _disposed;

    internal BrowserLease(IBrowser browser)
    {
        Browser = browser;
    }

    /// <summary>The shared Chromium instance.</summary>
    public IBrowser Browser { get; }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await BrowserPool
            .ReleaseAsync()
            .ConfigureAwait(false);
    }
}

/// <summary>Launches and tears down the single Chromium instance shared by every scenario fixture.</summary>
internal static class BrowserPool
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static IPlaywright? _playwright;
    private static IBrowser? _browser;
    private static string? _temporaryDirectory;
    private static int _leaseCount;

    /// <summary>Launches Chromium if required and returns a lease that must be disposed by the caller.</summary>
    public static async Task<BrowserLease> AcquireAsync()
    {
        await Gate
            .WaitAsync()
            .ConfigureAwait(false);

        try
        {
            if (_browser is null)
            {
                _temporaryDirectory = Path.Combine(Path.GetTempPath(), $"cleanarr-e2e-browser-{Guid.NewGuid():N}");
                Directory.CreateDirectory(_temporaryDirectory);

                _playwright = await Playwright
                    .CreateAsync()
                    .ConfigureAwait(false);

                _browser = await LaunchAsync(_playwright, _temporaryDirectory)
                    .ConfigureAwait(false);
            }

            _leaseCount++;

            return new(_browser);
        }
        catch
        {
            await ShutdownAsync()
                .ConfigureAwait(false);

            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Releases one lease, shutting the browser down when the last one is returned.</summary>
    internal static async Task ReleaseAsync()
    {
        await Gate
            .WaitAsync()
            .ConfigureAwait(false);

        try
        {
            _leaseCount--;

            if (_leaseCount <= 0)
                await ShutdownAsync()
                    .ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<IBrowser> LaunchAsync(IPlaywright playwright, string temporaryDirectory)
    {
        var options = E2EOptions.Current;

        var launchOptions = new BrowserTypeLaunchOptions
        {
            Headless = options.Headless,
            SlowMo = options.SlowMoMilliseconds,
            DownloadsPath = temporaryDirectory,
            Args =
            [
                // Deterministic rendering: sRGB, no subpixel/LCD text differences between machines, and
                // no scrollbar gutter shifting the layout between screenshots.
                "--force-color-profile=srgb",
                "--disable-lcd-text",
                "--font-render-hinting=none",
                "--hide-scrollbars",
                "--disable-features=Translate,BackForwardCache",
            ],
        };

        try
        {
            return await playwright
                .Chromium
                .LaunchAsync(launchOptions)
                .ConfigureAwait(false);
        }
        catch (PlaywrightException exception)
        {
            throw new InvalidOperationException(
                "Chromium is not available to Playwright. Build Cleanarr.E2E.Tests and then run the generated " +
                "'playwright.ps1 install chromium' script from the test project's output directory before " +
                "running the browser suite.",
                exception);
        }
    }

    private static async Task ShutdownAsync()
    {
        try
        {
            if (_browser is not null)
                await _browser
                    .CloseAsync()
                    .ConfigureAwait(false);
        }
        finally
        {
            _browser = null;
            _playwright?.Dispose();
            _playwright = null;
            _leaseCount = 0;

            DeleteTemporaryDirectory();
        }
    }

    private static void DeleteTemporaryDirectory()
    {
        if (_temporaryDirectory is null)
            return;

        try
        {
            if (Directory.Exists(_temporaryDirectory))
                Directory.Delete(_temporaryDirectory, true);
        }
        catch (IOException)
        {
            // Best effort: a browser profile file still held by a closing process must not fail cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, for the same reason as above.
        }
        finally
        {
            _temporaryDirectory = null;
        }
    }
}
