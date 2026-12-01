namespace Cleanarr.Domain.Television;

public static class SeriesRuleIds
{
    public const string AudienceRating = "tv-audience-rating";
    public const string EpisodePlays = "tv-episode-plays";
    public const string DistinctViewers = "tv-distinct-viewers";
    public const string WatchRecency = "tv-watch-recency";
    public const string TimeSinceAdded = "tv-time-since-added";
    public const string StorageImpact = "tv-storage-impact";

    public static IReadOnlyList<string> All { get; } =
    [
        AudienceRating, EpisodePlays, DistinctViewers, WatchRecency, TimeSinceAdded, StorageImpact,
    ];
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
        .Select(id => new SeriesRuleSetting(id))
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
