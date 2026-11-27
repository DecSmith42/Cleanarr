using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace Cleanarr.Authentication;

/// <summary>
///     Refuses a deletion unless the requesting circuit's admin session is still current. A bulk delete is one event
///     handler, so the circuit guard never sees its later items; this runs for each one. Missing state, or state that
///     cannot be read, is treated as an ended session.
/// </summary>
internal sealed class CircuitDeletionSessionGate(
    AuthenticationStateProvider authenticationStateProvider,
    AdminSessions sessions) : IDeletionSessionGate
{
    private const string SessionEndedReason = "The admin session ended before this deletion ran.";

    public async Task EnsureActiveAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!sessions.IsCurrent(await ReadUserAsync(cancellationToken)))
            throw new DeletionRefusedException([SessionEndedReason]);
    }

    private async Task<ClaimsPrincipal?> ReadUserAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Reads the provider's current state for every deletion rather than caching it, so it cannot go stale.
#pragma warning disable BL0013
            var state = await authenticationStateProvider
                .GetAuthenticationStateAsync()
                .WaitAsync(cancellationToken);
#pragma warning restore BL0013

            return state.User;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
