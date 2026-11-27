using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace Cleanarr.Authentication;

/// <summary>
///     Rechecks a circuit's session on a timer, which is what moves an idle tab to the login page, and lets
///     <see cref="AdminCircuitGuard" /> end the circuit's authentication at once when activity arrives after the
///     session ended.
/// </summary>
internal sealed class AdminAuthenticationStateProvider(ILoggerFactory loggerFactory, AdminSessions sessions)
    : RevalidatingServerAuthenticationStateProvider(loggerFactory)
{
    private int _expired;

    protected override TimeSpan RevalidationInterval => TimeSpan.FromSeconds(30);

    /// <summary>Moves the circuit to the anonymous state. Only the first call has any effect.</summary>
    public void ExpireNow()
    {
        if (Interlocked.Exchange(ref _expired, 1) != 0)
            return;

        SetAuthenticationState(Task.FromResult(new AuthenticationState(new(new ClaimsIdentity()))));
    }

    protected override Task<bool> ValidateAuthenticationStateAsync(
        AuthenticationState authenticationState,
        CancellationToken cancellationToken) =>
        Task.FromResult(sessions.IsCurrent(authenticationState.User));
}
