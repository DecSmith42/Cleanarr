namespace Cleanarr.Application.Tmdb;

/// <summary>
///     Supplies application-owned <see cref="MovieCredits" /> (cast, crew scoped by role, and production
///     company IDs) for a movie, mapped from TMDb's integration DTOs. Implementations fetch from TMDb and
///     cache results so repeated requests for unchanged movie metadata do not re-hit the rate-limited API.
///     A failure to fetch is surfaced as an exception so callers can record the integration failure
///     independently and treat the movie's credits as unavailable rather than as "no matches".
/// </summary>
public interface ITmdbMovieMetadataProvider
{
    Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default);
}
