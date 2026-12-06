using Cleanarr.E2EHost;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     One browser session: a dedicated, deterministic browser context and page pointed at a running
///     scenario host, with diagnostics recording and artifact capture attached for its whole lifetime.
///     Always created through <see cref="E2ETestBase" /> so the context, trace, and artifacts are finalized
///     exactly once, whether the test passed, failed, or threw.
/// </summary>
public sealed class PageSession
{
    /// <summary>
    ///     Serializes trace downloads. Playwright's .NET driver streams a stopped trace back over the one
    ///     shared connection, and two contexts stopping concurrently corrupt each other's stream ("file data
    ///     stream has unexpected number of bytes"). Stopping under this gate keeps collection-level
    ///     parallelism while making trace capture reliable.
    /// </summary>
    private static readonly SemaphoreSlim TraceStopGate = new(1, 1);

    private readonly IBrowserContext _context;

    private readonly DiagnosticsRecorder _diagnostics = new();
    private readonly CleanarrE2EHost _host;
    private readonly DateTimeOffset _startedUtc = DateTimeOffset.UtcNow;
    private readonly string _testName;
    private readonly string _viewportName;

    private string _route;

    private PageSession(
        CleanarrE2EHost host,
        IBrowserContext context,
        IPage page,
        string testName,
        string route,
        string viewportName)
    {
        _host = host;
        _context = context;
        _testName = testName;
        _route = route;
        _viewportName = viewportName;
        Page = page;
    }

    /// <summary>The page under test.</summary>
    public IPage Page { get; }

    /// <summary>The scenario the host was seeded with.</summary>
    public E2EScenario Scenario => _host.Scenario;

    /// <summary>The running host's loopback base address.</summary>
    public Uri BaseAddress => _host.BaseAddress;

    /// <summary>Registers a console-error substring this test legitimately expects.</summary>
    public void ExpectConsoleError(string substring) =>
        _diagnostics.ExpectConsoleError(substring);

    /// <summary>Registers a request-URL substring whose failure this test legitimately expects.</summary>
    public void ExpectRequestFailure(string urlSubstring) =>
        _diagnostics.ExpectRequestFailure(urlSubstring);

    /// <summary>Registers an HTTP status code this test legitimately expects (e.g. 404 for an unknown route).</summary>
    public void ExpectStatusCode(int statusCode) =>
        _diagnostics.ExpectStatusCode(statusCode);

    /// <summary>Creates the browser context, page, and trace for a session.</summary>
    internal static async Task<PageSession> StartAsync(
        IBrowser browser,
        CleanarrE2EHost host,
        Viewport viewport,
        string testName,
        string route,
        bool authenticated = true)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(host);

        var options = E2EOptions.Current;
        var contextOptions = ViewportProfile.CreateContextOptions(viewport, host.BaseAddress);

        if (authenticated)
            contextOptions.StorageState = await AdminSession
                .GetStorageStateAsync(browser, host)
                .ConfigureAwait(false);

        var context = await browser
            .NewContextAsync(contextOptions)
            .ConfigureAwait(false);

        try
        {
            context.SetDefaultTimeout(options.ActionTimeoutMilliseconds);
            context.SetDefaultNavigationTimeout(options.NavigationTimeoutMilliseconds);

            if (options.TraceMode is not TraceMode.Off)
                await context
                    .Tracing
                    .StartAsync(new()
                    {
                        Name = testName,
                        Screenshots = true,
                        Snapshots = true,
                        // Test sources are never embedded: traces are shared as review artifacts.
                        Sources = false,
                    })
                    .ConfigureAwait(false);

            var page = await context
                .NewPageAsync()
                .ConfigureAwait(false);

            var session = new PageSession(host, context, page, testName, route, ViewportProfile.GetName(viewport));
            session._diagnostics.Attach(page);

            return session;
        }
        catch
        {
            await context
                .CloseAsync()
                .ConfigureAwait(false);

            throw;
        }
    }

    /// <summary>
    ///     Navigates to <paramref name="route" /> and waits for the document plus a live Blazor Server
    ///     circuit. No fixed delay is used anywhere in this path.
    /// </summary>
    public async Task GotoAsync(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);

        _route = route;

        var response = await Page
            .GotoAsync(route,
                new()
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                })
            .ConfigureAwait(false);

        if (response is null)
            throw new InvalidOperationException($"Navigating to '{route}' produced no HTTP response.");

        await WaitForInteractiveAsync()
            .ConfigureAwait(false);
    }

    /// <summary>Navigates to a statically rendered <paramref name="route" />, with no wait for a circuit.</summary>
    public async Task GotoStaticAsync(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);

        _route = route;

        var response = await Page
            .GotoAsync(route,
                new()
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                })
            .ConfigureAwait(false);

        if (response is null)
            throw new InvalidOperationException($"Navigating to '{route}' produced no HTTP response.");
    }

    /// <summary>Waits for the current document to become an interactive, healthy Blazor Server page.</summary>
    public Task WaitForInteractiveAsync() =>
        BlazorReadiness.WaitForInteractiveAsync(Page,
            _diagnostics.CircuitSocketOpened,
            E2EOptions.Current.NavigationTimeoutMilliseconds);

    /// <summary>
    ///     Waits, for at most five seconds, for the page's load event, which follows its stylesheets, scripts and fonts.
    ///     A static page is otherwise considered loaded at <c>DOMContentLoaded</c>, before a late font has failed or
    ///     loaded, and only a failure seen during the load is retried. A load event that does not come in time is not
    ///     a failure here: the test goes on as it would have.
    /// </summary>
    internal async Task WaitForSubresourcesAsync()
    {
        try
        {
            await Page
                .WaitForLoadStateAsync(LoadState.Load,
                    new()
                    {
                        Timeout = 5_000,
                    })
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // See the summary.
        }
        catch (PlaywrightException)
        {
            // The page navigated or closed meanwhile. The test goes on, and its own next step reports anything that is
            // really wrong.
        }
    }

    /// <summary>
    ///     Whether Chromium reported <c>net::ERR_NO_BUFFER_SPACE</c> at any point in this session. See
    ///     <see cref="NoBufferSpaceRetry" />.
    /// </summary>
    internal bool SawNoBufferSpace => _diagnostics.SawNoBufferSpace;

    /// <summary>
    ///     Stops tracing, writes every artifact, closes the context, and reports whether anything
    ///     unexpected was observed. Never throws for diagnostics: the caller decides how to surface them so
    ///     an original test failure is not masked.
    /// </summary>
    /// <param name="failed">Whether the session failed, which keeps its trace.</param>
    /// <param name="retried">
    ///     Whether the session is being discarded for a <see cref="NoBufferSpaceRetry" />. Its artifacts then go to a
    ///     directory of their own, so the attempt that replaces it does not overwrite them.
    /// </param>
    internal async Task<SessionOutcome> FinishAsync(bool failed, bool retried = false)
    {
        var directory = ArtifactWriter.CreateSessionDirectory(Scenario.ToString(),
            retried
                ? $"{_testName}_no-buffer-space-attempt"
                : _testName,
            _route,
            _viewportName);

        var options = E2EOptions.Current;
        var files = new ArtifactFiles();

        try
        {
            files = await CaptureAsync(directory, failed, options)
                .ConfigureAwait(false);
        }
        finally
        {
            _diagnostics.Detach();

            await _context
                .CloseAsync()
                .ConfigureAwait(false);
        }

        var unexpected = _diagnostics.HasUnexpectedDiagnostics;

        await ArtifactWriter
            .WriteManifestAsync(directory,
                new()
                {
                    Test = _testName,
                    Scenario = Scenario.ToString(),
                    Route = _route,
                    Viewport = _viewportName,
                    StartedUtc = _startedUtc.ToString("O"),
                    CompletedUtc = DateTimeOffset.UtcNow.ToString("O"),
                    Result = retried
                        ? "retried"
                        : failed || unexpected
                            ? "failed"
                            : "passed",
                    UnexpectedConsoleErrors = _diagnostics.UnexpectedConsoleErrors.Count,
                    PageErrors = _diagnostics.PageErrors.Count,
                    UnexpectedRequestFailures = _diagnostics.UnexpectedRequestFailures.Count,
                    BaseAddress = _host.BaseAddress.ToString(),
                    Directory = Path.GetRelativePath(options.PlaywrightArtifactsDirectory, directory),
                    Files = files,
                })
            .ConfigureAwait(false);

        return new(unexpected, _diagnostics.DescribeUnexpected(), directory);
    }

    private async Task<ArtifactFiles> CaptureAsync(string directory, bool failed, E2EOptions options)
    {
        string? tracePath = null;

        if (options.TraceMode is not TraceMode.Off)
        {
            var keepTrace = options.TraceMode is TraceMode.All || failed;
            var stopOptions = new TracingStopOptions();

            if (keepTrace)
            {
                tracePath = Path.Combine(directory, "trace.zip");
                stopOptions.Path = tracePath;
            }

            await TraceStopGate
                .WaitAsync()
                .ConfigureAwait(false);

            try
            {
                await _context
                    .Tracing
                    .StopAsync(stopOptions)
                    .ConfigureAwait(false);
            }
            finally
            {
                TraceStopGate.Release();
            }
        }

        string? screenshotPath = null;
        string? htmlPath = null;

        try
        {
            screenshotPath = Path.Combine(directory, "screenshot.png");

            await Page
                .ScreenshotAsync(new()
                {
                    Path = screenshotPath,
                    FullPage = true,
                    Animations = ScreenshotAnimations.Disabled,
                    Caret = ScreenshotCaret.Hide,
                })
                .ConfigureAwait(false);

            htmlPath = Path.Combine(directory, "page.html");

            var html = await Page
                .ContentAsync()
                .ConfigureAwait(false);

            await File
                .WriteAllTextAsync(htmlPath, SecretRedactor.Redact(html))
                .ConfigureAwait(false);
        }
        catch (PlaywrightException)
        {
            // The page may already be gone (for example after a crash): logs and the trace below are
            // still worth keeping, so a missing screenshot must not abort artifact capture.
        }

        var consolePath = Path.Combine(directory, "console.txt");
        var pageErrorsPath = Path.Combine(directory, "page-errors.txt");
        var requestFailuresPath = Path.Combine(directory, "request-failures.txt");

        await ArtifactWriter
            .WriteLinesAsync(consolePath, _diagnostics.Console.Select(entry => entry.ToString()))
            .ConfigureAwait(false);

        await ArtifactWriter
            .WriteLinesAsync(pageErrorsPath, _diagnostics.PageErrors.Select(entry => entry.ToString()))
            .ConfigureAwait(false);

        await ArtifactWriter
            .WriteLinesAsync(requestFailuresPath, _diagnostics.RequestFailures.Select(entry => entry.ToString()))
            .ConfigureAwait(false);

        string? socketPressurePath = null;

        if (_diagnostics.SocketPressure is { } snapshot)
        {
            socketPressurePath = Path.Combine(directory, "socket-pressure.txt");

            await ArtifactWriter
                .WriteLinesAsync(socketPressurePath, [snapshot])
                .ConfigureAwait(false);
        }

        return new()
        {
            SocketPressure = ToRelative(directory, socketPressurePath),
            Screenshot = ToRelative(directory, screenshotPath),
            Html = ToRelative(directory, htmlPath),
            Trace = ToRelative(directory, tracePath),
            Console = ToRelative(directory, consolePath),
            PageErrors = ToRelative(directory, pageErrorsPath),
            RequestFailures = ToRelative(directory, requestFailuresPath),
        };
    }

    private static string? ToRelative(string directory, string? path) =>
        path is null || !File.Exists(path)
            ? null
            : Path.GetRelativePath(directory, path);
}

/// <summary>The result of finalizing a <see cref="PageSession" />.</summary>
/// <param name="HasUnexpectedDiagnostics">Whether anything the test did not expect was observed.</param>
/// <param name="Description">A human-readable summary of the unexpected diagnostics.</param>
/// <param name="ArtifactDirectory">Where the session's artifacts were written.</param>
public sealed record SessionOutcome(bool HasUnexpectedDiagnostics, string Description, string ArtifactDirectory);
