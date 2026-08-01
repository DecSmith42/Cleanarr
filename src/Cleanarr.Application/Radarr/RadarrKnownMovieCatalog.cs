namespace Cleanarr.Application.Radarr;

/// <summary>
///     Supplies the correlator's anchor set of already-identified movies from the Radarr inventory. Radarr
///     owns the primary TMDb identity, so its catalogue is the authoritative source for resolving
///     IMDb-only GUIDs and title/year fallbacks when correlating Tautulli/Plex rating keys. Movies without
///     a positive TMDb ID or a usable title are skipped, since they cannot anchor a stable identity.
/// </summary>
public sealed class RadarrKnownMovieCatalog(IRadarrInventoryProvider inventory) : IKnownMovieCatalog
{
    public async Task<IReadOnlyList<KnownMovieReference>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var movies = await inventory
            .GetMoviesAsync(cancellationToken)
            .ConfigureAwait(false);

        var references = new List<KnownMovieReference>(movies.Count);

        foreach (var movie in movies)
        {
            var identity = RadarrMovieMapper.TryMapIdentity(movie);

            if (identity is null || string.IsNullOrWhiteSpace(movie.Title))
                continue;

            references.Add(new()
            {
                Identity = identity,
                Title = movie.Title,
                Year = movie.Year,
            });
        }

        return references;
    }
}
