using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Cleanarr.E2EHost;
using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Shared browser-session lifecycle for every E2E test. Guarantees that the browser context, the
///     Playwright trace, and the artifact set for a session are finalized exactly once - on success, on
///     assertion failure, and on an unexpected exception - and that unexpected browser diagnostics fail
///     the test without masking an original failure.
/// </summary>
public abstract class E2ETestBase
{
    /// <summary>
    ///     Opens a deterministic browser context against <paramref name="host" />, navigates to
    ///     <paramref name="route" />, waits for Blazor interactivity, runs <paramref name="body" />, and then
    ///     captures artifacts and closes the context.
    /// </summary>
    protected static async Task RunAsync(
        IBrowser browser,
        CleanarrE2EHost host,
        Viewport viewport,
        string route,
        Func<PageSession, Task> body,
        [CallerMemberName] string testName = "")
    {
        ArgumentNullException.ThrowIfNull(body);

        var session = await PageSession.StartAsync(browser, host, viewport, testName, route);

        Exception? failure = null;

        try
        {
            await session.GotoAsync(route);
            await body(session);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        var outcome = await session.FinishAsync(failure is not null);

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
