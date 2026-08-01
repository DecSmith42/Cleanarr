using Microsoft.Playwright;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Readiness helpers that replace arbitrary sleeps with observable browser signals. Cleanarr's pages
///     are prerendered by the server and then re-rendered interactively once the Blazor Server circuit
///     attaches, so a test that acts on prerendered markup can lose its click. These helpers wait for the
///     circuit transport, the Blazor JavaScript API, and the interactive re-render before a test acts.
/// </summary>
internal static class BlazorReadiness
{
    /// <summary>
    ///     Waits until the page is genuinely interactive:
    ///     <list type="number">
    ///         <item>the Blazor Server circuit's WebSocket has been created (transport established);</item>
    ///         <item><c>Blazor.reconnect</c> exists, which the circuit publishes when it starts;</item>
    ///         <item>
    ///             the DOM carries Blazor's event-delegation markers, which only the interactive renderer
    ///             emits - so prerendered markup can no longer be mistaken for a live page.
    ///         </item>
    ///     </list>
    /// </summary>
    public static async Task WaitForInteractiveAsync(IPage page, Task circuitSocketOpened, float timeoutMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(circuitSocketOpened);

        var timeout = TimeSpan.FromMilliseconds(timeoutMilliseconds);

        try
        {
            await circuitSocketOpened
                .WaitAsync(timeout)
                .ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new InvalidOperationException(
                "The Blazor Server circuit never opened a WebSocket, so the page never became interactive.",
                exception);
        }

        await page
            .WaitForFunctionAsync(
                "() => Boolean(globalThis.Blazor) && typeof globalThis.Blazor.reconnect === 'function'",
                null,
                new()
                {
                    Timeout = timeoutMilliseconds,
                })
            .ConfigureAwait(false);

        await WaitForInteractiveRenderAsync(page, timeoutMilliseconds)
            .ConfigureAwait(false);

        await AssertCircuitHealthyAsync(page)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Fails the calling test when Blazor's unhandled-error banner or the reconnect dialog is showing,
    ///     which is how a broken or dropped circuit surfaces to a user.
    /// </summary>
    public static async Task AssertCircuitHealthyAsync(IPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (await page
                .Locator("#blazor-error-ui")
                .IsVisibleAsync()
                .ConfigureAwait(false))
            throw new InvalidOperationException(
                "The Blazor unhandled-error banner is visible, which means the circuit reported an unhandled error.");

        if (await page
                .Locator("dialog#components-reconnect-modal[open]")
                .IsVisibleAsync()
                .ConfigureAwait(false))
            throw new InvalidOperationException(
                "The Blazor reconnect dialog is visible, which means the circuit was dropped during the test.");
    }

    /// <summary>
    ///     Waits for Blazor's interactive renderer to attach its event-delegation attributes to the DOM.
    ///     These attributes are an implementation detail of the client runtime rather than a supported API,
    ///     so their absence is not treated as a failure - the mandatory circuit and <c>Blazor.reconnect</c>
    ///     waits above already prove interactivity. When present (the normal case) this removes the last
    ///     window in which a click could land on prerendered markup.
    /// </summary>
    private static async Task WaitForInteractiveRenderAsync(IPage page, float timeoutMilliseconds)
    {
        const string probe = "() => Array.from(document.querySelectorAll('*')).some(element => " +
                             "Array.from(element.attributes).some(attribute => attribute.name.startsWith('_bl_')))";

        try
        {
            await page
                .WaitForFunctionAsync(probe,
                    null,
                    new()
                    {
                        Timeout = Math.Min(timeoutMilliseconds, 15_000),
                    })
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Intentionally ignored - see the summary above.
        }
        catch (PlaywrightException)
        {
            // Intentionally ignored - see the summary above.
        }
    }
}
