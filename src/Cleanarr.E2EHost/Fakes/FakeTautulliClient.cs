namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, in-memory <see cref="ITautulliClient" /> used only by the E2E host. Never makes a
///     network call; returns caller-supplied synthetic history/metadata or throws a caller-supplied
///     exception so scenarios can exercise both healthy and independently-failing integration behavior.
/// </summary>
public sealed class FakeTautulliClient(
    TautulliInfo info,
    IReadOnlyList<TautulliHistoryRecord> history,
    IReadOnlyDictionary<int, TautulliMovieMetadata> metadataByRatingKey,
    Exception? infoException = null,
    Exception? historyException = null,
    Exception? metadataException = null,
    TimeSpan delay = default
) : ITautulliClient
{
    public IReadOnlyList<TautulliEpisodeHistoryRecord> EpisodeHistory { get; set; } = [];

    public IReadOnlyDictionary<int, TautulliShowMetadata> ShowMetadata { get; set; } =
        new Dictionary<int, TautulliShowMetadata>();

    public Exception? EpisodeHistoryException { get; set; }

    /// <summary>
    ///     Synthetic Tautulli users. There are none until a test sets them, and an empty list throws
    ///     <see cref="InvalidDataException" />, as the real client does. Gathering reads it only while a library's
    ///     requester rule is on (design 09).
    /// </summary>
    public IReadOnlyList<TautulliUser> Users
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            if (value.Any(static user => user.PlexAccountId <= 0) ||
                value.Select(static user => user.PlexAccountId).Distinct().Count() != value.Count)
                throw new ArgumentException("Synthetic Tautulli user IDs must be positive and unique.", nameof(value));

            field = value;
        }
    } = [];

    public Exception? UsersException { get; set; }

    public async Task<IReadOnlyList<TautulliUser>> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (UsersException is not null)
            throw UsersException;

        return Users.Count > 0
            ? Users
            : throw new InvalidDataException("No synthetic Tautulli users configured.");
    }

    public async Task<IReadOnlyList<TautulliEpisodeHistoryRecord>> GetEpisodeHistoryAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (EpisodeHistoryException is not null)
            throw EpisodeHistoryException;

        return EpisodeHistory
            .Where(row => row.Date >= since.ToUnixTimeSeconds())
            .ToArray();
    }

    /// <summary>
    ///     Synthetic Plex children keyed by the parent's rating key and kind. An unconfigured parent throws
    ///     <see cref="InvalidDataException" />, as an unverifiable read of the real client would.
    /// </summary>
    public IReadOnlyDictionary<(int RatingKey, TautulliChildrenParent Parent), IReadOnlyList<TautulliChildMetadata>>
        ChildrenMetadata { get; set; } =
        new Dictionary<(int RatingKey, TautulliChildrenParent Parent), IReadOnlyList<TautulliChildMetadata>>();

    public async Task<IReadOnlyList<TautulliChildMetadata>> GetChildrenMetadataAsync(
        int ratingKey,
        TautulliChildrenParent parent,
        CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        return ChildrenMetadata.TryGetValue((ratingKey, parent), out var children)
            ? children
            : throw new InvalidDataException($"No synthetic children metadata configured for {parent} key {ratingKey}.");
    }

    /// <summary>The current sessions; none by default.</summary>
    public IReadOnlyList<TautulliActivitySession> Activity { get; set; } = [];

    public async Task<IReadOnlyList<TautulliActivitySession>> GetActivityAsync(
        CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        return Activity;
    }

    public async Task<TautulliShowMetadata> GetShowMetadataAsync(
        int ratingKey,
        CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        return ShowMetadata.TryGetValue(ratingKey, out var metadata)
            ? metadata
            : throw new InvalidOperationException($"No synthetic show metadata configured for key {ratingKey}.");
    }

    public async Task<TautulliInfo> GetTautulliInfoAsync(CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (infoException is not null)
            throw infoException;

        return info;
    }

    public async Task<IReadOnlyList<TautulliHistoryRecord>> GetMovieHistoryAsync(
        DateOnly after,
        DateOnly before,
        CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (historyException is not null)
            throw historyException;

        return history;
    }

    public async Task<TautulliMovieMetadata> GetMovieMetadataAsync(
        int ratingKey,
        CancellationToken cancellationToken = default)
    {
        if (ratingKey <= 0)
            throw new ArgumentOutOfRangeException(nameof(ratingKey), ratingKey, "Rating key must be positive.");

        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (metadataException is not null)
            throw metadataException;

        if (!metadataByRatingKey.TryGetValue(ratingKey, out var metadata))
            throw new InvalidOperationException(
                $"No synthetic Tautulli metadata configured for rating key {ratingKey}.");

        return metadata;
    }

    private Task DelayAsync(CancellationToken cancellationToken) =>
        delay > TimeSpan.Zero
            ? Task.Delay(delay, cancellationToken)
            : Task.CompletedTask;
}
