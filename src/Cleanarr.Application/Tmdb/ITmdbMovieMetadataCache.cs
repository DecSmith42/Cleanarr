namespace Cleanarr.Application.Tmdb;

/// <summary>Stores application-owned TMDb movie metadata independently of the integration client.</summary>
public interface ITmdbMovieMetadataCache
{
    Task<CachedTmdbMovieMetadata?> TryGetAsync(int tmdbMovieId, CancellationToken cancellationToken = default);

    Task SaveAsync(CachedTmdbMovieMetadata metadata, CancellationToken cancellationToken = default);
}
