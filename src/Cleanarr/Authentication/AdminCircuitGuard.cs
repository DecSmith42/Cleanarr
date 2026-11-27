using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Cleanarr.Authentication;

/// <summary>
///     Stops an open circuit from acting after its session ended. Every inbound activity (browser events, JS interop
///     completions, location changes, root-component operations) is checked, and one from an ended session is dropped
///     while the circuit moves to the anonymous state, which sends the browser to the login page. A dropped
///     <c>confirm()</c> answer leaves its handler waiting, so nothing is deleted. It never throws, because a throw
///     tears the circuit down with no redirect.
/// </summary>
internal sealed class AdminCircuitGuard(
    AuthenticationStateProvider authenticationStateProvider,
    AdminSessions sessions,
    ILogger<AdminCircuitGuard> logger) : CircuitHandler
{
    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next) =>
        async context =>
        {
            if (await IsSessionCurrentAsync())
            {
                await next(context);

                return;
            }

            logger.LogDebug("Dropped circuit activity because the admin session has ended.");

            (authenticationStateProvider as AdminAuthenticationStateProvider)?.ExpireNow();
        };

    private async Task<bool> IsSessionCurrentAsync()
    {
        try
        {
            // Reads the provider's current state on every activity rather than caching it, so it cannot go stale.
#pragma warning disable BL0013
            var state = await authenticationStateProvider.GetAuthenticationStateAsync();
#pragma warning restore BL0013

            return sessions.IsCurrent(state.User);
        }
        catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
    }
}
