namespace Cleanarr.Domain.Television;

public static class SeriesRuleIds
{
    public const string AudienceRating = "tv-audience-rating";
    public const string EpisodePlays = "tv-episode-plays";
    public const string DistinctViewers = "tv-distinct-viewers";
    public const string WatchRecency = "tv-watch-recency";
    public const string TimeSinceAdded = "tv-time-since-added";
    public const string StorageImpact = "tv-storage-impact";

    /// <summary>
    ///     The requester watch signal (design 09). Appended last; off by default in a new policy and when appended to a
    ///     stored one at load (README X7). No code depends on its position (X8).
    /// </summary>
    public const string RequesterUnwatched = "tv-requester-unwatched";

    public static IReadOnlyList<string> All { get; } =
    [
        AudienceRating, EpisodePlays, DistinctViewers, WatchRecency, TimeSinceAdded, StorageImpact, RequesterUnwatched,
    ];

    /// <summary>The rules a new policy creates disabled. Every other rule starts enabled.</summary>
    public static IReadOnlySet<string> DisabledByDefault { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        RequesterUnwatched,
    };
}

public sealed record SeriesRuleSetting(string RuleId, double Weight = 1, bool IsEnabled = true);

public record SeriesPolicy
{
    public int PolicyVersion { get; init; } = 1;

    public bool ProtectContinuingSeries { get; init; } = true;

    /// <summary>
    ///     Whether a counted Seerr request for the series inside <see cref="RecentlyRequestedGracePeriod" /> is a hard
    ///     cleanup veto. Defaults to disabled, because Seerr is optional.
    /// </summary>
    public bool ProtectRecentlyRequestedSeries { get; init; }

    /// <summary>How long after the latest counted Seerr request a series stays protected. 90 days by default.</summary>
    public TimeSpan RecentlyRequestedGracePeriod { get; init; } = TimeSpan.FromDays(90);

    /// <summary>
    ///     How old a requester's latest counted Seerr request must be before an unplayed request adds pressure through the
    ///     requester rule. From 0 to 3650 days; 30 days by default.
    /// </summary>
    public TimeSpan RequesterWatchMinimumRequestAge { get; init; } = RequesterWatchLimits.DefaultMinimumRequestAge;

    /// <summary>
    ///     Whether a confirmed whole-series deletion is followed by clearing the series' Seerr media record (design 09
    ///     D11). Off by default. A season deletion never clears.
    /// </summary>
    public bool ClearSeerrRecordAfterDeletion { get; init; }

    public TimeSpan LatestAiringGracePeriod { get; init; } = TimeSpan.FromDays(30);

    public TimeSpan RecentlyAddedGracePeriod { get; init; } = TimeSpan.FromDays(30);

    public TimeSpan WatchLookbackWindow { get; init; } = TimeSpan.FromDays(365);

    public TimeSpan DataFreshnessThreshold { get; init; } = TimeSpan.FromDays(7);

    public TimeSpan StorageMeasurementFreshnessThreshold { get; init; } = TimeSpan.FromHours(1);

    public long FreeSpaceBufferBytes { get; init; }

    public int MinimumVoteCountForRatingConfidence { get; init; } = 100;

    public int EpisodePlaysNormalizationCap { get; init; } = 20;

    public int DistinctViewersNormalizationCap { get; init; } = 5;

    public double NoPlaysNormalizedValue { get; init; } = 1;

    public TimeSpan MaxTimeSinceLastWatchedForNormalization { get; init; } = TimeSpan.FromDays(365);

    public TimeSpan MaxTimeSinceAddedForNormalization { get; init; } = TimeSpan.FromDays(730);

    public long StorageImpactNormalizationCapBytes { get; init; } = 50_000_000_000;

    public IReadOnlyList<SeriesRuleSetting> RuleSettings { get; init; } = SeriesRuleIds
        .All
        .Select(id => new SeriesRuleSetting(id, IsEnabled: !SeriesRuleIds.DisabledByDefault.Contains(id)))
        .ToArray();

    /// <summary>Season-candidate settings, validated with the series policy but against their own rule list.</summary>
    public SeasonPolicy Season { get; init; } = new();

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Season);
        Season.Validate();

        if (PolicyVersion < 1 ||
            LatestAiringGracePeriod < TimeSpan.Zero ||
            RecentlyAddedGracePeriod < TimeSpan.Zero ||
            RecentlyRequestedGracePeriod <= TimeSpan.Zero ||
            !RequesterWatchLimits.IsValid(RequesterWatchMinimumRequestAge) ||
            WatchLookbackWindow <= TimeSpan.Zero ||
            DataFreshnessThreshold <= TimeSpan.Zero ||
            StorageMeasurementFreshnessThreshold <= TimeSpan.Zero ||
            FreeSpaceBufferBytes < 0 ||
            MinimumVoteCountForRatingConfidence < 1 ||
            EpisodePlaysNormalizationCap < 1 ||
            DistinctViewersNormalizationCap < 1 ||
            !double.IsFinite(NoPlaysNormalizedValue) ||
            NoPlaysNormalizedValue is < 0 or > 1 ||
            MaxTimeSinceLastWatchedForNormalization <= TimeSpan.Zero ||
            MaxTimeSinceAddedForNormalization <= TimeSpan.Zero ||
            StorageImpactNormalizationCapBytes < 1)
            throw new ArgumentException("TV policy contains an invalid duration, cap, version, or normalized value.");

        if (RuleSettings.Count != SeriesRuleIds.All.Count ||
            RuleSettings
                .Select(s => s.RuleId)
                .Distinct(StringComparer.Ordinal)
                .Count() !=
            RuleSettings.Count ||
            RuleSettings.Any(s => !SeriesRuleIds.All.Contains(s.RuleId) || !double.IsFinite(s.Weight) || s.Weight < 0))
            throw new ArgumentException(
                "TV policy must contain each supported rule once, with finite nonnegative weights.");
    }
}
