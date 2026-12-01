namespace Cleanarr.Application.Ranking;

/// <summary>
///     A single movie prepared for a ranking run: its resolved cross-service identity correlation, the
///     application-owned scoring input mapped from every reachable integration, and the per-source
///     timestamps the data was retrieved at. <see cref="Input" /> is always present for a correlated
///     candidate; it is only null for an unresolved identity, which is handled conservatively as a
///     protection veto rather than being scored.
/// </summary>
public sealed record RankingCandidate
{
    public required MovieIdentityCorrelation Correlation { get; init; }

    public required string MovieTitle { get; init; }

    public required int ReleaseYear { get; init; }

    public MovieScoringInput? Input { get; init; }

    public required IReadOnlyDictionary<string, DateTimeOffset?> SourceDataTimestamps { get; init; }

    /// <summary>
    ///     The requester of the movie's latest counted Seerr request, kept beside the input so no evaluator ever sees
    ///     it. User activity data: never log it or put it in a message.
    /// </summary>
    public SeerrRequester? LatestRequester { get; init; }

    /// <summary>
    ///     Where Radarr reports the movie's files, kept beside the input so scoring never sees a path. Used only to
    ///     allocate the movie to a storage volume in volume mode; null allocates as <c>storage-path-missing</c>.
    /// </summary>
    public ArrStorageLocation? StorageLocation { get; init; }
}
