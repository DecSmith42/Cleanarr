using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>A single sanitized browser console message.</summary>
/// <param name="Type">The console message type, e.g. <c>error</c>, <c>warning</c>, or <c>log</c>.</param>
/// <param name="Text">The sanitized message text.</param>
/// <param name="Location">The sanitized source location the message was emitted from.</param>
public sealed record ConsoleEntry(string Type, string Text, string Location)
{
    /// <summary>Whether this entry is an error-severity console message.</summary>
    public bool IsError => string.Equals(Type, "error", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override string ToString() =>
        $"[{Type}] {Text} ({Location})";
}

/// <summary>An uncaught JavaScript error that reached the page.</summary>
/// <param name="Message">The sanitized error message.</param>
public sealed record PageErrorEntry(string Message)
{
    /// <inheritdoc />
    public override string ToString() =>
        Message;
}

/// <summary>
///     A failed or error-status HTTP exchange. Only the method, sanitized URL, and failure text are kept -
///     never headers, cookies, or bodies.
/// </summary>
/// <param name="Kind">Either <c>request-failed</c> or <c>error-status</c>.</param>
/// <param name="Method">The HTTP method.</param>
/// <param name="Url">The sanitized request URL.</param>
/// <param name="Detail">The failure text or status code.</param>
/// <param name="StatusCode">The response status code, when the entry describes an error-status response.</param>
public sealed record RequestFailureEntry(string Kind, string Method, string Url, string Detail, int? StatusCode = null)
{
    /// <inheritdoc />
    public override string ToString() =>
        $"[{Kind}] {Method} {Url} -> {Detail}";
}

/// <summary>
///     Subscribes to a page's console, uncaught-error, request-failure, and response events and records a
///     sanitized copy of everything that matters for review. Anything not explicitly expected by a test is
///     treated as a defect: unexpected console errors, uncaught page errors, failed requests, and
///     error-status responses for the application's own assets all fail the owning test.
/// </summary>
internal sealed class DiagnosticsRecorder
{
    private readonly ConcurrentBag<string> _allowedConsolePatterns = [];
    private readonly ConcurrentBag<string> _allowedRequestPatterns = [];
    private readonly ConcurrentBag<int> _allowedStatusCodes = [];

    private readonly TaskCompletionSource<bool> _circuitSocketOpened =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly ConcurrentQueue<ConsoleEntry> _console = new();
    private readonly ConcurrentQueue<PageErrorEntry> _pageErrors = new();
    private readonly ConcurrentQueue<RequestFailureEntry> _requestFailures = new();

    private EventHandler<IConsoleMessage>? _consoleHandler;
    private IPage? _page;
    private EventHandler<string>? _pageErrorHandler;
    private EventHandler<IRequest>? _requestFailedHandler;
    private EventHandler<IResponse>? _responseHandler;
    private int _sawNoBufferSpace;
    private string? _socketPressure;
    private EventHandler<IWebSocket>? _webSocketHandler;

    /// <summary>Every console message observed, in arrival order.</summary>
    public IReadOnlyList<ConsoleEntry> Console => [.. _console];

    /// <summary>Every uncaught page error observed, in arrival order.</summary>
    public IReadOnlyList<PageErrorEntry> PageErrors => [.. _pageErrors];

    /// <summary>Every failed or error-status request observed, in arrival order.</summary>
    public IReadOnlyList<RequestFailureEntry> RequestFailures => [.. _requestFailures];

    /// <summary>The socket pressure snapshot taken on <c>ERR_NO_BUFFER_SPACE</c>, or null when none was taken.</summary>
    public string? SocketPressure =>
        Volatile.Read(ref _socketPressure) is { Length: > 0 } snapshot
            ? snapshot
            : null;

    /// <summary>
    ///     Whether Chromium reported <c>net::ERR_NO_BUFFER_SPACE</c> for a request, an asset or a WebSocket. Set before
    ///     the socket pressure snapshot is taken, so it is already true while that capture runs.
    /// </summary>
    public bool SawNoBufferSpace => Volatile.Read(ref _sawNoBufferSpace) != 0;

    /// <summary>Completes once the Blazor Server circuit's WebSocket has been created by the page.</summary>
    public Task CircuitSocketOpened => _circuitSocketOpened.Task;

    /// <summary>Console errors whose text does not match an expectation registered by the test.</summary>
    public IReadOnlyList<ConsoleEntry> UnexpectedConsoleErrors =>
    [
        .. _console.Where(entry => entry.IsError && !IsExpected(entry)),
    ];

    /// <summary>Request failures that were not registered as expected by the test.</summary>
    public IReadOnlyList<RequestFailureEntry> UnexpectedRequestFailures =>
    [
        .. _requestFailures.Where(entry => !IsExpected(entry)),
    ];

    /// <summary>Whether anything unexpected was observed.</summary>
    public bool HasUnexpectedDiagnostics =>
        UnexpectedConsoleErrors.Count > 0 || _pageErrors.Count > 0 || UnexpectedRequestFailures.Count > 0;

    /// <summary>Starts recording diagnostics for <paramref name="page" />.</summary>
    public void Attach(IPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        _page = page;

        _consoleHandler = (_, message) =>
        {
            _console.Enqueue(new(message.Type,
                SecretRedactor.Redact(message.Text),
                SecretRedactor.RedactUrl(message.Location)));

            // A failed WebSocket connection is reported only here, not as a failed request.
            CaptureSocketPressureOnNoBufferSpace(message.Text);
        };

        _pageErrorHandler = (_, error) => _pageErrors.Enqueue(new(SecretRedactor.Redact(error)));

        _requestFailedHandler = (_, request) =>
        {
            var failure = request.Failure ?? "unknown failure";

            _requestFailures.Enqueue(new("request-failed",
                request.Method,
                SecretRedactor.RedactUrl(request.Url),
                SecretRedactor.Redact(failure)));

            CaptureSocketPressureOnNoBufferSpace(failure);
        };

        _responseHandler = (_, response) =>
        {
            if (response.Status < 400)
                return;

            _requestFailures.Enqueue(new("error-status",
                response.Request.Method,
                SecretRedactor.RedactUrl(response.Url),
                response.Status.ToString(CultureInfo.InvariantCulture),
                response.Status));
        };

        _webSocketHandler = (_, socket) =>
        {
            if (socket.Url.Contains("_blazor", StringComparison.OrdinalIgnoreCase))
                _circuitSocketOpened.TrySetResult(true);
        };

        page.Console += _consoleHandler;
        page.PageError += _pageErrorHandler;
        page.RequestFailed += _requestFailedHandler;
        page.Response += _responseHandler;
        page.WebSocket += _webSocketHandler;
    }

    /// <summary>
    ///     Stops recording. Called before the browser context is closed so unload-time beacons (which the
    ///     browser cancels by design) are never mistaken for application failures.
    /// </summary>
    public void Detach()
    {
        if (_page is null)
            return;

        if (_consoleHandler is not null)
            _page.Console -= _consoleHandler;

        if (_pageErrorHandler is not null)
            _page.PageError -= _pageErrorHandler;

        if (_requestFailedHandler is not null)
            _page.RequestFailed -= _requestFailedHandler;

        if (_responseHandler is not null)
            _page.Response -= _responseHandler;

        if (_webSocketHandler is not null)
            _page.WebSocket -= _webSocketHandler;

        _page = null;
        _circuitSocketOpened.TrySetResult(false);
    }

    /// <summary>Registers a console-error substring the current test legitimately expects.</summary>
    public void ExpectConsoleError(string substring) =>
        _allowedConsolePatterns.Add(substring);

    /// <summary>Registers a request-URL substring whose failure the current test legitimately expects.</summary>
    public void ExpectRequestFailure(string urlSubstring) =>
        _allowedRequestPatterns.Add(urlSubstring);

    /// <summary>Registers an HTTP status code the current test legitimately expects (e.g. 404 for the not-found route).</summary>
    public void ExpectStatusCode(int statusCode) =>
        _allowedStatusCodes.Add(statusCode);

    /// <summary>Renders a human-readable failure summary of everything unexpected that was observed.</summary>
    public string DescribeUnexpected()
    {
        var builder = new StringBuilder();

        foreach (var entry in UnexpectedConsoleErrors)
            builder
                .Append("Unexpected console error: ")
                .AppendLine(entry.ToString());

        foreach (var entry in _pageErrors)
            builder
                .Append("Uncaught page error: ")
                .AppendLine(entry.ToString());

        foreach (var entry in UnexpectedRequestFailures)
            builder
                .Append("Unexpected request failure: ")
                .AppendLine(entry.ToString());

        if (SocketPressure is { } snapshot)
            builder.AppendLine(snapshot);

        return builder.ToString();
    }

    private bool IsExpected(RequestFailureEntry entry) =>
        (entry.StatusCode is { } status && _allowedStatusCodes.Contains(status)) ||
        IsAllowed(entry.Url, _allowedRequestPatterns) ||
        IsAbortedFaviconRequest(entry);

    /// <summary>
    ///     True for the browser's own favicon fetch cancelled with <c>net::ERR_ABORTED</c>. Chromium cancels it
    ///     whenever the document changes before it finishes, as when a test navigates or signs out straight after a
    ///     load, so it says nothing about the app. Any other failure of the favicon, such as a 404, still counts.
    /// </summary>
    internal static bool IsAbortedFaviconRequest(RequestFailureEntry entry) =>
        entry is { Kind: "request-failed", Detail: "net::ERR_ABORTED" } &&
        Uri.TryCreate(entry.Url, UriKind.Absolute, out var url) &&
        url.AbsolutePath.Equals("/favicon.png", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     A console error is expected when a test registered a matching substring, or when it is the
    ///     browser's automatic report of a response status the test already declared expected (Chromium
    ///     logs "Failed to load resource: the server responded with a status of 404 (Not Found)" in
    ///     addition to raising the response event).
    /// </summary>
    private bool IsExpected(ConsoleEntry entry) =>
        IsAllowed(entry.Text, _allowedConsolePatterns) ||
        _allowedStatusCodes.Any(status =>
            entry.Text.Contains($"status of {status.ToString(CultureInfo.InvariantCulture)}",
                StringComparison.OrdinalIgnoreCase));

    // Taken when the failure is reported, not when the test ends, because by then any pressure may have cleared.
    // Once per session.
    private void CaptureSocketPressureOnNoBufferSpace(string? text)
    {
        if (!IsNoBufferSpace(text))
            return;

        Volatile.Write(ref _sawNoBufferSpace, 1);

        if (Interlocked.CompareExchange(ref _socketPressure, string.Empty, null) is null)
            _socketPressure = SocketPressureSnapshot.Capture();
    }

    /// <summary>Whether <paramref name="text" /> carries Chromium's <c>ERR_NO_BUFFER_SPACE</c> error code.</summary>
    internal static bool IsNoBufferSpace(string? text) =>
        text?.Contains(SocketPressureSnapshot.NoBufferSpace, StringComparison.Ordinal) == true;

    private static bool IsAllowed(string value, ConcurrentBag<string> patterns) =>
        patterns.Any(pattern => value.Contains(pattern, StringComparison.OrdinalIgnoreCase));
}
