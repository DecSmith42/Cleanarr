namespace Cleanarr.Domain.Scoring;

/// <summary>
///     The configurable, persisted policy values a scoring rule or eligibility/protection evaluator
///     needs to produce a deterministic result: grace periods, lookback/freshness windows, the
///     free-space buffer target, and the policy version the result should be stamped with.
/// </summary>
public sealed record ScoringPolicyContext
{
    /// <summary>Whether enabled Radarr import-list membership is a hard cleanup veto. Defaults to enabled.</summary>
    public bool ProtectRadarrListMovies { get; init; } = true;

    /// <summary>
    ///     Whether a counted Seerr request inside <see cref="RecentlyRequestedGracePeriod" /> is a hard cleanup veto.
    ///     Defaults to disabled, because Seerr is optional and an enabled rule without Seerr refuses every deletion.
    /// </summary>
    public bool ProtectRecentlyRequestedMovies { get; init; }

    /// <summary>
    ///     Whether a confirmed movie deletion is followed by clearing the movie's Seerr media record (design 09 D11). Off
    ///     by default, and no settings surface can turn it on yet: both settings services refuse it.
    /// </summary>
    public bool ClearSeerrRecordAfterDeletion { get; init; }

    /// <summary>How long after the latest counted Seerr request a movie stays protected. Defaults to 90 days.</summary>
    public TimeSpan RecentlyRequestedGracePeriod
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(RecentlyRequestedGracePeriod),
                    value,
                    "Recently requested grace period must be positive.");
    } = TimeSpan.FromDays(90);

    /// <summary>
    ///     How old a requester's latest counted Seerr request must be before an unplayed request adds pressure through the
    ///     requester rule (design 09). From 0 to 3650 days; 30 days by default.
    /// </summary>
    public TimeSpan RequesterWatchMinimumRequestAge
    {
        get;

        init =>
            field = value >= TimeSpan.Zero && value <= RequesterWatchLimits.MaximumRequestAge
                ? value
                : throw new ArgumentOutOfRangeException(nameof(RequesterWatchMinimumRequestAge),
                    value,
                    "Requester watch minimum request age must be from 0 to 3650 days.");
    } = RequesterWatchLimits.DefaultMinimumRequestAge;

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

    /// <summary>How long after release a movie is protected from cleanup regardless of score.</summary>
    public required TimeSpan PostReleaseGracePeriod
    {
        get;

        init =>
            field = value >= TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(PostReleaseGracePeriod),
                    value,
                    "Post-release grace period cannot be negative.");
    }

    /// <summary>The window over which plays and distinct viewers are aggregated.</summary>
    public required TimeSpan WatchLookbackWindow
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(WatchLookbackWindow),
                    value,
                    "Watch lookback window must be positive.");
    }

    /// <summary>The maximum age of required source data before it is treated as stale.</summary>
    public required TimeSpan DataFreshnessThreshold
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(DataFreshnessThreshold),
                    value,
                    "Data freshness threshold must be positive.");
    }

    /// <summary>How long a recently added movie is protected from cleanup regardless of score.</summary>
    public required TimeSpan RecentlyAddedGracePeriod
    {
        get;

        init =>
            field = value >= TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(RecentlyAddedGracePeriod),
                    value,
                    "Recently added grace period cannot be negative.");
    }

    /// <summary>The amount of free storage recommendations should restore.</summary>
    public required long FreeSpaceBufferBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(FreeSpaceBufferBytes),
                    value,
                    "Free space buffer cannot be negative.");
    }

    /// <summary>
    ///     The vote count at which a TMDb audience (or other vote-counted) rating is treated as fully
    ///     confident. Vote counts below this are linearly scaled down so tiny samples cannot dominate the
    ///     rating rule's contribution. Defaults to 100 votes.
    /// </summary>
    public int MinimumVoteCountForRatingConfidence
    {
        get;

        init =>
            field = value >= 1
                ? value
                : throw new ArgumentOutOfRangeException(nameof(MinimumVoteCountForRatingConfidence),
                    value,
                    "Minimum vote count must be at least 1.");
    } = 100;

    /// <summary>
    ///     The normalized (0..1) cleanup-pressure value assigned to a movie with no plays in the watch lookback
    ///     window. This is an explicit, configured state rather than a value derived from elapsed time, so no
    ///     plays in the window is never silently equivalent to an arbitrarily old watch. Defaults to 1 (maximum
    ///     pressure).
    /// </summary>
    public double NeverWatchedNormalizedValue
    {
        get;

        init =>
            field = value is >= 0d and <= 1d
                ? value
                : throw new ArgumentOutOfRangeException(nameof(NeverWatchedNormalizedValue),
                    value,
                    "Never-watched normalized value must be between 0 and 1.");
    } = 1d;

    /// <summary>
    ///     The age since last watched, in elapsed time, at which the time-since-last-watched rule reaches
    ///     its maximum (1.0) normalized cleanup pressure. Defaults to 365 days.
    /// </summary>
    public TimeSpan MaxTimeSinceLastWatchedForNormalization
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(MaxTimeSinceLastWatchedForNormalization),
                    value,
                    "Max time since last watched for normalization must be positive.");
    } = TimeSpan.FromDays(365);

    /// <summary>
    ///     The total-plays-in-lookback count at (and above) which the total-plays rule reaches its minimum
    ///     (0.0) normalized cleanup pressure. Defaults to 20 plays.
    /// </summary>
    public int TotalPlaysNormalizationCap
    {
        get;

        init =>
            field = value >= 1
                ? value
                : throw new ArgumentOutOfRangeException(nameof(TotalPlaysNormalizationCap),
                    value,
                    "Total plays normalization cap must be at least 1.");
    } = 20;

    /// <summary>
    ///     The distinct-viewers-in-lookback count at (and above) which the distinct-viewers rule reaches
    ///     its minimum (0.0) normalized cleanup pressure. This is intentionally configured smaller than
    ///     <see cref="TotalPlaysNormalizationCap" /> by default so each additional distinct viewer moves the
    ///     normalized value more than each additional repeat play by the same viewer. Defaults to 5 viewers.
    /// </summary>
    public int DistinctViewersNormalizationCap
    {
        get;

        init =>
            field = value >= 1
                ? value
                : throw new ArgumentOutOfRangeException(nameof(DistinctViewersNormalizationCap),
                    value,
                    "Distinct viewers normalization cap must be at least 1.");
    } = 5;

    /// <summary>
    ///     The age since added, in elapsed time, at which the time-since-added rule reaches its maximum
    ///     (1.0) normalized cleanup pressure. Defaults to 730 days (2 years).
    /// </summary>
    public TimeSpan MaxTimeSinceAddedForNormalization
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(MaxTimeSinceAddedForNormalization),
                    value,
                    "Max time since added for normalization must be positive.");
    } = TimeSpan.FromDays(730);

    /// <summary>
    ///     The file size, in bytes, at (and above) which the storage-impact rule reaches its maximum (1.0)
    ///     normalized value. Bounds/caps storage impact's influence on the base cleanup score so large but
    ///     otherwise well-liked movies are not unfairly penalized. Defaults to 50 GB.
    /// </summary>
    public long StorageImpactNormalizationCapBytes
    {
        get;

        init =>
            field = value >= 1
                ? value
                : throw new ArgumentOutOfRangeException(nameof(StorageImpactNormalizationCapBytes),
                    value,
                    "Storage impact normalization cap must be at least 1.");
    } = 50_000_000_000;

    /// <summary>
    ///     The maximum age a current-free-space measurement may have before it is treated as stale and
    ///     storage recommendations must not be produced from it. Defaults to 1 hour.
    /// </summary>
    public TimeSpan StorageMeasurementFreshnessThreshold
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(StorageMeasurementFreshnessThreshold),
                    value,
                    "Storage measurement freshness threshold must be positive.");
    } = TimeSpan.FromHours(1);
}
