namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, in-memory <see cref="IPlexClient" /> used only by the E2E host. It supports a
///     healthy identity or a simulated failure for the status page, and a server with no TV or movie
///     sections for the Plex show and movie lookups, so synthetic history never resolves through Plex. Relies on
///     <see cref="PlexIdentity" />'s internal constructor via an assembly-level <c>InternalsVisibleTo</c>
///     seam declared in <c>Cleanarr.Plex.csproj</c>.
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

    public Task<IReadOnlyList<string>> GetShowSectionKeysAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<IReadOnlyList<PlexEpisodeMatch>> FindEpisodesByGuidAsync(
        string sectionKey,
        string episodeGuid,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PlexEpisodeMatch>>([]);

    public Task<IReadOnlyList<string>> GetMovieSectionKeysAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<IReadOnlyList<PlexMovieMatch>> FindMoviesByGuidAsync(
        string sectionKey,
        string movieGuid,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PlexMovieMatch>>([]);

    public Task<PlexShowGuids> GetShowGuidsAsync(int ratingKey, CancellationToken cancellationToken = default) =>
        Task.FromException<PlexShowGuids>(new InvalidOperationException("The E2E Plex fake has no library items."));
}
