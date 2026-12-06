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
    ///     Lists Tautulli's users (<c>get_users</c>, which needs an admin API key) with each one's plex.tv account ID and
    ///     whether Tautulli keeps their history. Nothing else about a user is read. Tautulli's built-in "Local" user
    ///     (<c>user_id</c> 0, for unauthenticated sessions) is no plex.tv account and is left out.
    /// </summary>
    /// <exception cref="HttpRequestException">The request failed or timed out.</exception>
    /// <exception cref="InvalidOperationException">Tautulli reported that the request failed.</exception>
    /// <exception cref="InvalidDataException">
    ///     Tautulli returned no data, an empty list (which it also returns when its own database read fails) or only the
    ///     Local user, a user whose <c>user_id</c> is not a non-negative integer or whose <c>keep_history</c> is not 0
    ///     or 1, or the same <c>user_id</c> twice.
    /// </exception>
    Task<IReadOnlyList<TautulliUser>> GetUsersAsync(CancellationToken cancellationToken = default);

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
