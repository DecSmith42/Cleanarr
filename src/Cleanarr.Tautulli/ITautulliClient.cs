namespace Cleanarr.Tautulli;

public interface ITautulliClient
{
    Task<IReadOnlyList<TautulliEpisodeHistoryRecord>> GetEpisodeHistoryAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Lists the children of a Plex show (its seasons) or season (its episodes). Every child must name the requested
    ///     key as its parent and carry a positive rating key and a numeric, non-negative index; episodes must also carry
    ///     one shared numeric season index. A list whose length differs from the reported count is treated as truncated.
    ///     For a show, one entry with no rating key and no type (Plex's "All episodes" entry) is skipped.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The rating key was not positive.</exception>
    /// <exception cref="HttpRequestException">The request failed or timed out.</exception>
    /// <exception cref="InvalidOperationException">Tautulli reported that the request failed.</exception>
    /// <exception cref="InvalidDataException">
    ///     Tautulli returned no data, a truncated list, or a child that failed validation. An empty show or season is
    ///     reported this way too.
    /// </exception>
    Task<IReadOnlyList<TautulliChildMetadata>> GetChildrenMetadataAsync(
        int ratingKey,
        TautulliChildrenParent parent,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Lists every current Plex session, in any state and of any media type, from one <c>get_activity</c> read.
    /// </summary>
    /// <exception cref="HttpRequestException">The request failed or timed out.</exception>
    /// <exception cref="InvalidOperationException">Tautulli reported that the request failed.</exception>
    /// <exception cref="InvalidDataException">
    ///     Tautulli returned no data, a session list whose length differs from the reported stream count, or a session
    ///     with no media type.
    /// </exception>
    Task<IReadOnlyList<TautulliActivitySession>> GetActivityAsync(CancellationToken cancellationToken = default);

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
