namespace Cleanarr.Application.Correlation;

/// <summary>
///     Caches successful source-ID-to-stable-identity mappings so <see cref="IMovieIdentityCorrelator" />
///     implementations can consult a cache before falling back to slower or ambiguity-prone resolution.
///     Implemented by infrastructure (EF Core/SQLite).
/// </summary>
public interface IMovieIdentityMappingCache
{
    Task<CachedMovieIdentityMapping?> TryGetAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken = default);

    /// <summary>Stores or replaces the cached mapping for <see cref="CachedMovieIdentityMapping.Source" />.</summary>
    Task SaveAsync(CachedMovieIdentityMapping mapping, CancellationToken cancellationToken = default);
}
