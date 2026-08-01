namespace Cleanarr.Application.Radarr;

/// <summary>Provides stable TMDb identities currently present on enabled Radarr import lists.</summary>
public interface IRadarrImportListProvider
{
    Task<IReadOnlySet<int>> GetListedTmdbIdsAsync(CancellationToken cancellationToken = default);
}

/// <summary>Maps Radarr's import-list response to application-owned stable movie identities.</summary>
public sealed class RadarrImportListProvider(IRadarrClient client) : IRadarrImportListProvider
{
    public async Task<IReadOnlySet<int>> GetListedTmdbIdsAsync(CancellationToken cancellationToken = default)
    {
        var movies = await client
            .GetImportListMoviesAsync(cancellationToken)
            .ConfigureAwait(false);

        var tmdbIds = new HashSet<int>();

        foreach (var movie in movies)
        {
            if (movie.TmdbId <= 0)
                throw new InvalidDataException(
                    $"Radarr returned invalid TMDb ID {movie.TmdbId} for an import-list movie.");

            tmdbIds.Add(movie.TmdbId);
        }

        return tmdbIds;
    }
}
