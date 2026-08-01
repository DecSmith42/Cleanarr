namespace Cleanarr.Tmdb;

/// <summary>
///     A typed client for the subset of the TMDb (The Movie Database) API that Cleanarr uses to
///     resolve stable movie, person, and production-company identity and metadata.
/// </summary>
public interface ITmdbClient
{
    Task<TmdbTvDetails> GetTvDetailsAsync(int tvId, CancellationToken cancellationToken = default);

    Task<TmdbTvExternalIds> GetTvExternalIdsAsync(int tvId, CancellationToken cancellationToken = default);

    Task<TmdbTvAggregateCredits> GetTvAggregateCreditsAsync(int tvId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TmdbTvSearchItem>> FindTvByTvdbIdAsync(
        int tvdbId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Searches for movies by title.
    /// </summary>
    /// <param name="query">The free-text title to search for. Must not be blank.</param>
    /// <param name="page">The 1-based results page to request.</param>
    /// <param name="cancellationToken">A token used to cancel the request.</param>
    Task<TmdbMovieSearchResult> SearchMoviesAsync(
        string query,
        int page = 1,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Gets details for a single movie, including its stable TMDb ID, IMDb ID, ratings,
    ///     popularity, and production companies.
    /// </summary>
    /// <param name="movieId">The stable TMDb movie ID.</param>
    /// <param name="cancellationToken">A token used to cancel the request.</param>
    Task<TmdbMovieDetails> GetMovieDetailsAsync(int movieId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Gets the cast and crew for a movie, including each person's stable TMDb person ID.
    /// </summary>
    /// <param name="movieId">The stable TMDb movie ID.</param>
    /// <param name="cancellationToken">A token used to cancel the request.</param>
    Task<TmdbMovieCredits> GetMovieCreditsAsync(int movieId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Gets details for a production company, including its stable TMDb company ID.
    /// </summary>
    /// <param name="companyId">The stable TMDb production-company ID.</param>
    /// <param name="cancellationToken">A token used to cancel the request.</param>
    Task<TmdbProductionCompany> GetProductionCompanyAsync(int companyId, CancellationToken cancellationToken = default);
}
