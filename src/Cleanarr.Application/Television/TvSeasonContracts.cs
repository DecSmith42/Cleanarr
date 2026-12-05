using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

/// <summary>
///     The season-candidate part of a TV policy version (design 06 sections 6.4 and 8.2). Off by default. A newly created
///     policy enables every season rule; a version stored before season ranking existed loads with every season rule
///     appended disabled.
/// </summary>
public sealed record TvSeasonPolicySettings
{
    public bool EnableSeasonCandidates { get; init; }

    public bool ProtectSpecialsFromSeasonCleanup { get; init; } = true;

    /// <summary>
    ///     Whether seasons of continuing or recently aired series can be candidates (design 06 D14). Off by default, and
    ///     a version stored before the setting existed reads off.
    /// </summary>
    public bool SeasonCandidatesInActiveSeries { get; init; }

    public int SeasonEpisodePlaysNormalizationCap { get; init; } = 10;

    public int SeasonDistinctViewersNormalizationCap { get; init; } = 5;

    public long SeasonStorageImpactNormalizationCapBytes { get; init; } = 20_000_000_000;

    public IReadOnlyList<TvRuleSetting> RuleSettings { get; init; } = DefaultRuleSettings(true);

    /// <summary>The default display name of each season rule, in <see cref="SeasonRuleIds.All" /> order.</summary>
    public static IReadOnlyDictionary<string, string> DefaultDisplayNames { get; } = new Dictionary<string, string>
    {
        [SeasonRuleIds.EpisodePlays] = "Season episode plays",
        [SeasonRuleIds.DistinctViewers] = "Season distinct viewers",
        [SeasonRuleIds.WatchRecency] = "Season watch recency",
        [SeasonRuleIds.TimeSinceAdded] = "Time since latest season addition",
        [SeasonRuleIds.StorageImpact] = "Season storage impact",
        [SeasonRuleIds.AudienceRating] = "Series audience rating",
    };

    /// <summary>Every season rule with weight 1, enabled or disabled.</summary>
    public static IReadOnlyList<TvRuleSetting> DefaultRuleSettings(bool enabled) =>
        SeasonRuleIds
            .All
            .Select(id => new TvRuleSetting(id, DefaultDisplayNames[id], 1, enabled))
            .ToArray();
}

/// <summary>One episode file a season owns, as ranked. No path is ever held.</summary>
public sealed record TvSeasonFile(int EpisodeFileId, long SizeBytes);

/// <summary>One episode of a season, as ranked, with its file when it has one. No title is ever held.</summary>
public sealed record TvSeasonEpisode(int EpisodeId, int? EpisodeFileId);

/// <summary>
///     One season row of a TV run. Season scores are comparable only with other season scores, and season rows are
///     never sorted together with series rows. Source timestamps are those of the series row.
/// </summary>
public sealed record TvSeasonRankingItem
{
    public required int SonarrId { get; init; }

    /// <summary>The series TVDb ID; null when the series has none, which blocks the season.</summary>
    public int? SeriesTvdbId { get; init; }

    public required int SeasonNumber { get; init; }

    public int StoredFileCount { get; init; }

    public int StoredEpisodeCount { get; init; }

    /// <summary>The bytes of the files this season owns, each counted once.</summary>
    public long StoredBytes { get; init; }

    public DateTimeOffset? LatestAiredUtc { get; init; }

    public DateTimeOffset? LatestAddedUtc { get; init; }

    /// <summary>Season plays in the lookback window; null when season activity is unavailable, never zero for that.</summary>
    public int? EpisodePlays { get; init; }

    public int? DistinctViewers { get; init; }

    public DateTimeOffset? LastWatchedUtc { get; init; }

    public DateTimeOffset? WatchWindowStartUtc { get; init; }

    public int PolicyVersion { get; init; }

    public DateTimeOffset EvaluatedUtc { get; init; }

    public bool IsEligible { get; init; }

    public bool IsProtected { get; init; }

    public double? TotalScore { get; init; }

    public IReadOnlyList<TvFinding> EligibilityFindings { get; init; } = [];

    public IReadOnlyList<TvFinding> ProtectionFindings { get; init; } = [];

    public IReadOnlyList<TvFinding> ScoringFindings { get; init; } = [];

    public IReadOnlyList<TvScoreContribution> Contributions { get; init; } = [];

    /// <summary>The files this season owns. Shared (cross-season) files are never listed.</summary>
    public IReadOnlyList<TvSeasonFile> Files { get; init; } = [];

    /// <summary>Every episode of the season, with or without a file.</summary>
    public IReadOnlyList<TvSeasonEpisode> Episodes { get; init; } = [];

    public bool CanRecommend => IsEligible && !IsProtected && TotalScore.HasValue && StoredBytes > 0;
}

/// <summary>
///     Read-only aggregate counts for deciding whether episode-level candidates are worth designing (design 06 section
///     14). No titles and no user data.
/// </summary>
/// <param name="SeasonsNumberingOnly">
///     Seasons whose only eligibility blocker is unverified Plex/Sonarr season numbering (with the resulting
///     <c>season-watch-unavailable</c>).
/// </param>
/// <param name="SeasonsSharedFileOnly">Seasons whose only eligibility blocker is a file shared with another season.</param>
/// <param name="BytesSingleSeasonOrDaily">
///     Whole-series bytes of series that are <c>daily</c> or have at most one regular season.
/// </param>
/// <param name="SeasonsPlaysInOneEpisode">
///     Recommendable seasons with plays, every one of them in a single episode.
/// </param>
public sealed record TvSeasonDiagnostics(
    int SeasonsNumberingOnly,
    int SeasonsSharedFileOnly,
    long BytesSingleSeasonOrDaily,
    int SeasonsPlaysInOneEpisode
);

/// <summary>
///     One series' season watch activity from a run. <see cref="Aggregates" /> is null when season activity is
///     unavailable for every season of the series; a season missing from a non-null map has zero plays in the complete
///     window. <see cref="Findings" /> are season-only and never reach the series row.
/// </summary>
public sealed record TvSeasonWatch(
    IReadOnlyDictionary<int, SeasonWatchAggregate>? Aggregates,
    IReadOnlyList<SeriesFinding> Findings
)
{
    /// <summary>The number of distinct episodes played in each season that has plays. Counts only.</summary>
    public IReadOnlyDictionary<int, int> PlayedEpisodeCounts { get; init; } = new Dictionary<int, int>();

    /// <summary>Unavailable for every season, with no season-only finding (the series findings explain it).</summary>
    public static TvSeasonWatch Unavailable { get; } = new(null, []);
}
