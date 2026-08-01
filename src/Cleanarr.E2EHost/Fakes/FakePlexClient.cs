namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, in-memory <see cref="IPlexClient" /> used only by the E2E host. Plex is only
///     consumed by the status page today, so this fake supports a healthy identity or a simulated
///     failure. Relies on <see cref="PlexIdentity" />'s internal constructor via an assembly-level
///     <c>InternalsVisibleTo</c> seam declared in <c>Cleanarr.Plex.csproj</c>.
/// </summary>
public sealed class FakePlexClient(PlexIdentity identity, Exception? identityException = null, TimeSpan delay = default)
    : IPlexClient
{
    public async Task<PlexIdentity> GetIdentityAsync(CancellationToken cancellationToken = default)
    {
        if (delay > TimeSpan.Zero)
            await Task
                .Delay(delay, cancellationToken)
                .ConfigureAwait(false);

        if (identityException is not null)
            throw identityException;

        return identity;
    }
}
