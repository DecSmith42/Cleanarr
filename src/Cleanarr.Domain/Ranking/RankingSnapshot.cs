namespace Cleanarr.Domain.Ranking;

/// <summary>
///     The persisted result of evaluating a single movie during a ranking run: its eligibility and
///     protection state, its score breakdown when one was produced, and the source-data timestamps the
///     result relied on. <see cref="Score" /> is null whenever eligibility, protection, or missing/stale
///     data prevented scoring, so a snapshot never silently implies a favorable score.
/// </summary>
public sealed record RankingSnapshot
{
    public required Guid RunId { get; init; }

    public required MovieIdentity Movie { get; init; }

    /// <summary>Display metadata captured from the source inventory for this historical snapshot.</summary>
    public string? MovieTitle { get; init; }

    public int? ReleaseYear { get; init; }

    /// <summary>Ordered cast and crew credits captured from TMDb for this historical snapshot.</summary>
    public IReadOnlyList<MoviePersonCredit> People { get; init; } = [];

    public required EligibilityResult Eligibility { get; init; }

    public required ProtectionResult Protection { get; init; }

    public ScoreBreakdown? Score { get; init; }

    public long? ReclaimableBytes
    {
        get;

        init =>
            field = value is null || value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(ReclaimableBytes),
                    value,
                    "Reclaimable bytes cannot be negative.");
    }

    /// <summary>
    ///     The raw last-watched instant this snapshot's score was computed from, when watch data was
    ///     available. Null means either no plays in the lookback window (a valid, known state) or that watch data was
    ///     unavailable; <see cref="DistinctViewersInLookback" /> disambiguates the two, since it is always
    ///     populated (including zero) whenever watch data was actually available. Preserved separately
    ///     from <see cref="Score" /> because scoring rules only expose a normalized 0..1 value, but
    ///     deterministic recommendation-selection tie-breaking needs the raw instant.
    /// </summary>
    public DateTimeOffset? LastWatchedUtc { get; init; }

    /// <summary>
    ///     The raw distinct-viewer count in the scoring lookback window this snapshot's score was
    ///     computed from. Null means watch data was entirely unavailable for this movie; a snapshot with
    ///     a non-null value (including zero) confirms watch data was known, which recommendation
    ///     selection relies on to treat a candidate as complete.
    /// </summary>
    public int? DistinctViewersInLookback
    {
        get;

        init =>
            field = value is null || value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(DistinctViewersInLookback),
                    value,
                    "Distinct viewers cannot be negative.");
    }

    /// <summary>
    ///     The movie's aggregate Seerr request history at ranking time, for display. Null means it was unavailable or
    ///     not gathered. Its <see cref="RequestHistorySummary.AsOfUtc" /> is the <c>"Seerr"</c> source timestamp.
    /// </summary>
    public RequestHistorySummary? Requests { get; init; }

    /// <summary>
    ///     The Seerr user ID of the latest counted request's requester. It is user activity data: never put it in a
    ///     finding, refusal reason, failure message, log, or telemetry. Null when there is no request or no ID.
    /// </summary>
    public int? SeerrLatestRequesterId { get; init; }

    /// <summary>Per-source instant the underlying data used for this snapshot was retrieved.</summary>
    public required IReadOnlyDictionary<string, DateTimeOffset?> SourceDataTimestamps { get; init; }

    public required int PolicyVersion
    {
        get;

        init =>
            field = value >= 1
                ? value
                : throw new ArgumentOutOfRangeException(nameof(PolicyVersion),
                    value,
                    "Policy version must be at least 1.");
    }

    public required DateTimeOffset CalculatedAtUtc { get; init; }

    /// <summary>Whether this snapshot is eligible for cleanup consideration and unprotected and scored.</summary>
    public bool IsRankable => Eligibility.IsEligible && !Protection.IsProtected && Score is not null;
}
