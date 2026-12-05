namespace Cleanarr.Domain.Television;

/// <summary>
///     Season scoring rule IDs. They are a separate list from <see cref="SeriesRuleIds" />, so adding them changes no
///     stored series rule count (design 06 D7).
/// </summary>
public static class SeasonRuleIds
{
    public const string EpisodePlays = "tv-season-episode-plays";
    public const string DistinctViewers = "tv-season-distinct-viewers";
    public const string WatchRecency = "tv-season-watch-recency";
    public const string TimeSinceAdded = "tv-season-time-since-added";
    public const string StorageImpact = "tv-season-storage-impact";
    public const string AudienceRating = "tv-season-audience-rating";

    public static IReadOnlyList<string> All { get; } =
    [
        EpisodePlays, DistinctViewers, WatchRecency, TimeSinceAdded, StorageImpact, AudienceRating,
    ];
}

/// <summary>
///     The season-candidate part of a TV policy version. Season candidates are off by default; while they are off, a
///     TV run evaluates and stores no season rows.
/// </summary>
public sealed record SeasonPolicy
{
    /// <summary>Whether TV runs rank individual seasons as well as whole series. Off by default.</summary>
    public bool EnableSeasonCandidates { get; init; }

    /// <summary>Whether specials (season 0) are protected from season cleanup. On by default (design 06 D3).</summary>
    public bool ProtectSpecialsFromSeasonCleanup { get; init; } = true;

    /// <summary>
    ///     Whether seasons of continuing or recently aired series can be candidates (design 06 D14). Off by default. When
    ///     on, seasons do not inherit <c>continuing-series</c>, <c>latest-airing-grace</c> or
    ///     <c>latest-addition-grace</c>; the season graces replace the two graces, and <c>season-latest</c> and
    ///     <c>season-has-unaired</c> replace the continuing veto. Whole-series ranking and deletion never read it.
    /// </summary>
    public bool SeasonCandidatesInActiveSeries { get; init; }

    public int SeasonEpisodePlaysNormalizationCap { get; init; } = 10;

    public int SeasonDistinctViewersNormalizationCap { get; init; } = 5;

    public long SeasonStorageImpactNormalizationCapBytes { get; init; } = 20_000_000_000;

    public IReadOnlyList<SeriesRuleSetting> RuleSettings { get; init; } = SeasonRuleIds
        .All
        .Select(id => new SeriesRuleSetting(id))
        .ToArray();

    /// <summary>
    ///     Requires positive caps and each of <see cref="SeasonRuleIds.All" /> exactly once, with finite nonnegative
    ///     weights. An unknown stored rule ID therefore fails, so a downgraded or corrupted policy fails closed.
    /// </summary>
    public void Validate()
    {
        if (SeasonEpisodePlaysNormalizationCap < 1 ||
            SeasonDistinctViewersNormalizationCap < 1 ||
            SeasonStorageImpactNormalizationCapBytes < 1)
            throw new ArgumentException("TV season policy contains an invalid cap.");

        if (RuleSettings is null ||
            RuleSettings.Count != SeasonRuleIds.All.Count ||
            RuleSettings
                .Select(s => s.RuleId)
                .Distinct(StringComparer.Ordinal)
                .Count() !=
            RuleSettings.Count ||
            RuleSettings.Any(s => !SeasonRuleIds.All.Contains(s.RuleId) || !double.IsFinite(s.Weight) || s.Weight < 0))
            throw new ArgumentException(
                "TV season policy must contain each supported season rule once, with finite nonnegative weights.");
    }
}
