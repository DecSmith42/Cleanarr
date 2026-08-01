namespace Cleanarr.Tautulli;

public interface ITautulliClient
{
    Task<IReadOnlyList<TautulliEpisodeHistoryRecord>> GetEpisodeHistoryAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default);

    Task<TautulliShowMetadata> GetShowMetadataAsync(int ratingKey, CancellationToken cancellationToken = default);

    Task<TautulliInfo> GetTautulliInfoAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TautulliHistoryRecord>> GetMovieHistoryAsync(
        DateOnly after,
        DateOnly before,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Resolves a Plex rating key to its movie metadata, including the stable external
    ///     identifiers (TMDb/IMDb) needed to correlate a Plex/Tautulli record with other services.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The rating key was not a positive value.</exception>
    /// <exception cref="InvalidOperationException">
    ///     Tautulli returned no metadata, metadata for a different rating key, or metadata for an
    ///     item that is not a movie.
    /// </exception>
    Task<TautulliMovieMetadata> GetMovieMetadataAsync(int ratingKey, CancellationToken cancellationToken = default);
}
