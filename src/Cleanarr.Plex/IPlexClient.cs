namespace Cleanarr.Plex;

public interface IPlexClient
{
    /// <summary>
    ///     Confirms the Plex server's identity and reachability.
    /// </summary>
    /// <remarks>
    ///     The identity endpoint is public. Although the configured token is sent,
    ///     a successful response does not validate that token.
    /// </remarks>
    Task<PlexIdentity> GetIdentityAsync(CancellationToken cancellationToken = default);
}
