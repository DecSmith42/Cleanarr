using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Cleanarr.E2EHost;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Shared browser-session lifecycle for every E2E test. Guarantees that the browser context, the
///     Playwright trace, and the artifact set for a session are finalized exactly once - on success, on
///     assertion failure, and on an unexpected exception - and that unexpected browser diagnostics fail
///     the test without masking an original failure. A session's first page load is retried once, in a fresh context,
///     when Chromium reports <c>net::ERR_NO_BUFFER_SPACE</c> during it, and for no other error; see
///     <see cref="NoBufferSpaceRetry" />.
/// </summary>
public abstract class E2ETestBase
{
    /// <summary>
    ///     Opens a deterministic browser context against <paramref name="host" />, navigates to
    ///     <paramref name="route" />, waits for Blazor interactivity, runs <paramref name="body" />, and then
    ///     captures artifacts and closes the context.
    /// </summary>
    protected static Task RunAsync(
        IBrowser browser,
        CleanarrE2EHost host,
        Viewport viewport,
        string route,
        Func<PageSession, Task> body,
        [CallerMemberName] string testName = "",
        Func<IPage, Task>? beforeNavigation = null) =>
        RunSessionAsync(browser,
            host,
            viewport,
            route,
            true,
            async session =>
            {
                if (beforeNavigation is not null)
                    await beforeNavigation(session.Page);

                await session.GotoAsync(route);
            },
            body,
            testName);

    /// <summary>
    ///     Opens a browser context with no session against <paramref name="host" />, navigates to
    ///     <paramref name="route" /> without waiting for a circuit, runs <paramref name="body" />, and then captures
    ///     artifacts and closes the context.
    /// </summary>
    protected static Task RunAnonymousAsync(
        IBrowser browser,
        CleanarrE2EHost host,
        Viewport viewport,
        string route,
        Func<PageSession, Task> body,
        [CallerMemberName] string testName = "") =>
        RunSessionAsync(browser,
            host,
            viewport,
            route,
            false,
            session => session.GotoStaticAsync(route),
            body,
            testName);

    private static async Task RunSessionAsync(
        IBrowser browser,
        CleanarrE2EHost host,
        Viewport viewport,
        string route,
        bool authenticated,
        Func<PageSession, Task> navigate,
        Func<PageSession, Task> body,
        string testName)
    {
        ArgumentNullException.ThrowIfNull(body);

        string? discardedAttempt = null;

        // Only the first page load is retried, and only for ERR_NO_BUFFER_SPACE. See NoBufferSpaceRetry.
        var load = await NoBufferSpaceRetry.LoadAsync(
            () => PageSession.StartAsync(browser, host, viewport, testName, route, authenticated),
            async session =>
            {
                await navigate(session);
                await session.WaitForSubresourcesAsync();
            },
            (session, exception) => NoBufferSpaceRetry.ShouldRetry(session.SawNoBufferSpace, exception),
            async (session, exception) =>
            {
                SessionOutcome attempt;

                try
                {
                    attempt = await session.FinishAsync(true, true);
                }
                catch (Exception finishFailure)
                {
                    // The retry still runs: losing the discarded attempt's artifacts must not fail the test.
                    attempt = new(true,
                        $"Finishing the discarded attempt failed: {finishFailure.GetType().Name}: " +
                        $"{SecretRedactor.Redact(finishFailure.Message)}{Environment.NewLine}",
                        string.Empty);
                }

                discardedAttempt = attempt.ArtifactDirectory;

                await NoBufferSpaceRetry.RecordAsync(NoBufferSpaceRetry.Describe(testName, route, attempt, exception),
                    attempt.ArtifactDirectory);
            });

        var session = load.Session;
        var failure = load.Failure;

        if (failure is null)
        {
            try
            {
                await body(session);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }

        var outcome = await session.FinishAsync(failure is not null);

        // A retried test that still fails names the discarded attempt, whose artifacts may explain it.
        if (load.Retried && (failure is not null || outcome.HasUnexpectedDiagnostics))
            outcome = outcome with
            {
                HasUnexpectedDiagnostics = true,
                Description = $"{outcome.Description}The first page load hit net::ERR_NO_BUFFER_SPACE and was " +
                              $"retried once. Discarded attempt's artifacts: {discardedAttempt}{Environment.NewLine}",
            };

        // Unexpected diagnostics often explain the failure (an asset that never loaded), so report both. The original
        // exception comes first and keeps its type and stack.
        if (failure is not null && outcome.HasUnexpectedDiagnostics)
            throw new AggregateException(failure, new E2EDiagnosticsException(outcome));

        if (failure is not null)
        {
            ExceptionDispatchInfo
                .Capture(failure)
                .Throw();

            return;
        }

        if (outcome.HasUnexpectedDiagnostics)
            throw new E2EDiagnosticsException(outcome);
    }
}

/// <summary>Base class for read-only tests bound to one shared, pre-seeded scenario host.</summary>
/// <typeparam name="TFixture">The scenario fixture supplying the host and browser.</typeparam>
public abstract class ScenarioTestBase<TFixture> : E2ETestBase
    where TFixture : ScenarioFixture
{
    /// <summary>Creates the test class for <paramref name="fixture" />.</summary>
    protected ScenarioTestBase(TFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        Fixture = fixture;
    }

    /// <summary>The shared scenario fixture.</summary>
    protected TFixture Fixture { get; }

    /// <summary>Runs a browser session against the shared scenario host.</summary>
    protected Task RunAsync(
        Viewport viewport,
        string route,
        Func<PageSession, Task> body,
        [CallerMemberName] string testName = "") =>
        RunAsync(Fixture.Browser, Fixture.Host, viewport, route, body, testName);
}
