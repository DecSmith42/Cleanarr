using System.Globalization;
using System.Text;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Retries a session's first page load once when, and only when, Chromium reported <c>net::ERR_NO_BUFFER_SPACE</c>
///     during it. On Windows a single loopback <c>connect()</c> sometimes fails with WSAENOBUFS and the next attempt
///     succeeds (see AGENTS.md, "Browser E2E workflow"), so one failed page, asset or Blazor WebSocket load would
///     otherwise fail the whole test.
///     <para>
///         Only the load is retried, never the test body: the body may change host state, and a failure inside it
///         still fails the test. The failed attempt is finished like any session, so its artifacts are kept, and it
///         is discarded as a whole, because one failed connect also causes errors that do not carry the code (Blazor's
///         "Failed to start the transport", the unhandled-error banner). The retry runs in a fresh browser context and
///         gets no second retry. Every retry is logged with the socket pressure snapshot.
///     </para>
/// </summary>
internal static class NoBufferSpaceRetry
{
    /// <summary>The file, under the Playwright artifact directory, that lists every retry of the current run.</summary>
    public const string LogFileName = "no-buffer-space-retries.txt";

    /// <summary>The file, in a discarded attempt's artifact directory, that records why it was retried.</summary>
    public const string AttemptFileName = "no-buffer-space-retry.txt";

    private static readonly SemaphoreSlim LogGate = new(1, 1);

    // Guarded by LogGate. The first record of a test run replaces the file a previous run left behind.
    private static bool _logStarted;

    /// <summary>
    ///     Starts a session and runs <paramref name="load" />. When <paramref name="sawNoBufferSpace" /> reports the
    ///     error, discards that session and does both once more. Never throws for a failed load: the caller decides how
    ///     to report it, exactly as it would without a retry.
    /// </summary>
    /// <param name="start">Starts a fresh session. An exception here is not caught.</param>
    /// <param name="load">Loads the first page. Its exception, if any, is returned rather than thrown.</param>
    /// <param name="sawNoBufferSpace">Whether the session, or the load's exception, reported the error.</param>
    /// <param name="discard">Finishes and logs the failed attempt before the retry starts.</param>
    public static async Task<LoadResult<TSession>> LoadAsync<TSession>(
        Func<Task<TSession>> start,
        Func<TSession, Task> load,
        Func<TSession, Exception?, bool> sawNoBufferSpace,
        Func<TSession, Exception?, Task> discard)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(sawNoBufferSpace);
        ArgumentNullException.ThrowIfNull(discard);

        var session = await start()
            .ConfigureAwait(false);

        var failure = await TryLoadAsync(load, session)
            .ConfigureAwait(false);

        if (!sawNoBufferSpace(session, failure))
            return new(session, failure, false);

        await discard(session, failure)
            .ConfigureAwait(false);

        session = await start()
            .ConfigureAwait(false);

        failure = await TryLoadAsync(load, session)
            .ConfigureAwait(false);

        return new(session, failure, true);
    }

    /// <summary>
    ///     Whether a failed page load qualifies for the retry: the session's diagnostics recorder saw
    ///     <c>ERR_NO_BUFFER_SPACE</c> on a request, asset or WebSocket, or the load's own exception carries it. Any
    ///     other error, such as <c>ERR_CONNECTION_REFUSED</c> or a timeout, does not.
    /// </summary>
    public static bool ShouldRetry(bool sessionSawNoBufferSpace, Exception? loadException) =>
        sessionSawNoBufferSpace || DiagnosticsRecorder.IsNoBufferSpace(loadException?.Message);

    /// <summary>
    ///     Renders the log entry for a discarded attempt: the test, the route, the load's exception, the attempt's
    ///     unexpected diagnostics with the socket pressure snapshot, and where its artifacts are.
    /// </summary>
    public static string Describe(string testName, string route, SessionOutcome outcome, Exception? failure)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        var builder = new StringBuilder()
            .Append(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture))
            .Append(" Retried the page load of ")
            .Append(testName)
            .Append(" (")
            .Append(route)
            .AppendLine(") once after net::ERR_NO_BUFFER_SPACE.");

        if (failure is not null)
            builder
                .Append("Load exception: ")
                .Append(failure.GetType().Name)
                .Append(": ")
                .AppendLine(SecretRedactor.Redact(FirstLine(failure.Message)));

        foreach (var line in outcome.Description.Split(Environment.NewLine,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            builder.AppendLine(line);

        return builder
            .Append("Artifacts: ")
            .AppendLine(outcome.ArtifactDirectory)
            .ToString();
    }

    /// <summary>
    ///     Logs a discarded attempt: to its own artifact directory, to <see cref="LogFileName" />, which the
    ///     <c>UiTest</c> and <c>UiTestHeadless</c> targets print once the run ends, and to standard output. Never
    ///     throws: a log that cannot be written must not fail the test.
    /// </summary>
    /// <param name="entry">The entry from <see cref="Describe" />.</param>
    /// <param name="attemptDirectory">The discarded attempt's artifact directory, or empty when it has none.</param>
    public static async Task RecordAsync(string entry, string attemptDirectory)
    {
        try
        {
            if (attemptDirectory.Length > 0)
                await File
                    .WriteAllTextAsync(Path.Combine(attemptDirectory, AttemptFileName), entry)
                    .ConfigureAwait(false);

            var logPath = Path.Combine(E2EOptions.Current.PlaywrightArtifactsDirectory, LogFileName);

            await LogGate
                .WaitAsync()
                .ConfigureAwait(false);

            try
            {
                if (_logStarted)
                {
                    await File
                        .AppendAllTextAsync(logPath, entry + Environment.NewLine)
                        .ConfigureAwait(false);
                }
                else
                {
                    await File
                        .WriteAllTextAsync(logPath, entry + Environment.NewLine)
                        .ConfigureAwait(false);

                    _logStarted = true;
                }
            }
            finally
            {
                LogGate.Release();
            }
        }
        catch (IOException)
        {
            // Best effort, see the summary.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, see the summary.
        }

        Console.Out.Write(entry);
    }

    private static async Task<Exception?> TryLoadAsync<TSession>(Func<TSession, Task> load, TSession session)
    {
        try
        {
            await load(session)
                .ConfigureAwait(false);

            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static string FirstLine(string message)
    {
        var end = message.IndexOfAny(['\r', '\n']);

        return end < 0
            ? message
            : message[..end];
    }
}

/// <summary>The outcome of <see cref="NoBufferSpaceRetry.LoadAsync{TSession}" />.</summary>
/// <param name="Session">The session the test goes on with: the retry's when there was one.</param>
/// <param name="Failure">That session's load exception, or null when its page loaded.</param>
/// <param name="Retried">Whether the first attempt was discarded and the load retried.</param>
internal sealed record LoadResult<TSession>(TSession Session, Exception? Failure, bool Retried);
