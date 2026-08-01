namespace Cleanarr.Application.Correlation;

/// <summary>
///     Supplies the set of movies whose stable identity is already anchored (normally sourced from
///     Radarr), used by <see cref="IMovieIdentityCorrelator" /> implementations to resolve IMDb-only GUIDs
///     and, as a last resort, unique normalized title/year matches. Implemented by infrastructure.
/// </summary>
public interface IKnownMovieCatalog
{
    Task<IReadOnlyList<KnownMovieReference>> GetAllAsync(CancellationToken cancellationToken = default);
}
