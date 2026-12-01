namespace Cleanarr.Domain.Television;

/// <summary>
///     A season candidate's identity: the series TVDb ID and Sonarr's season number, carried with the local Sonarr
///     series ID (design 06 D1). It is its own namespace: never a <see cref="SeriesIdentity" />, never a series cache or
///     mapping key, and never in a dictionary with series keys. A row whose series has no TVDb ID still has a key, with
///     a null <see cref="SeriesTvdbId" />, so it can be shown with <c>season-identity-unavailable</c>.
/// </summary>
public sealed record SeasonKey(int SonarrSeriesId, int? SeriesTvdbId, int SeasonNumber)
{
    /// <summary>Whether the key names a season that can ever be a candidate.</summary>
    public bool IsValid => SonarrSeriesId > 0 && SeriesTvdbId is > 0 && SeasonNumber >= 0;
}

/// <summary>
///     One season's watch activity in the series' lookback window. Only aggregate counts and dates; never a user or a
///     row. Zero plays means no plays in the complete window, never "not known".
/// </summary>
public sealed record SeasonWatchAggregate(
    int EpisodePlays,
    int DistinctViewers,
    DateTimeOffset? LastWatchedUtc,
    DateTimeOffset WindowStartUtc,
    DateTimeOffset AsOfUtc
);

/// <summary>
///     One season's inventory, derived from the series input alone (design 06 section 5.2). A file is owned by a season
///     only when every episode that references it is in that season and Sonarr's own season number for the file is
///     that season or unknown. Every other file an episode of the season references is shared.
/// </summary>
public sealed record SeasonInventory(
    int SeasonNumber,
    IReadOnlyList<SeriesEpisode> Episodes,
    IReadOnlyList<SeriesFile> OwnedFiles,
    IReadOnlyList<int> SharedFileIds,
    bool StorageConsistent
);

public static class SeasonInventoryBuilder
{
    /// <summary>
    ///     Derives one inventory per season number that appears in the series' episode list, in ascending order. Files
    ///     are deduplicated by ID. A season is storage-inconsistent when one of its episodes names a file the series does
    ///     not list, or one of its files is listed twice with different values.
    /// </summary>
    public static IReadOnlyList<SeasonInventory> Derive(SeriesScoringInput series)
    {
        ArgumentNullException.ThrowIfNull(series);

        var conflictingFileIds = series
            .Files
            .GroupBy(f => f.FileId)
            .Where(g => g
                            .Distinct()
                            .Count() >
                        1)
            .Select(g => g.Key)
            .ToHashSet();

        var files = series
            .Files
            .DistinctBy(f => f.FileId)
            .ToDictionary(f => f.FileId);

        var seasonsByFile = series
            .Episodes
            .Where(e => e.FileId is > 0)
            .GroupBy(e => e.FileId!.Value)
            .ToDictionary(g => g.Key,
                g => g
                    .Select(e => e.SeasonNumber)
                    .Distinct()
                    .ToArray());

        return series
            .Episodes
            .GroupBy(e => e.SeasonNumber)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var season = g.Key;

                var referenced = g
                    .Where(e => e.FileId is > 0)
                    .Select(e => e.FileId!.Value)
                    .Distinct()
                    .Order()
                    .ToArray();

                var owned = referenced
                    .Where(id => files.TryGetValue(id, out var file) &&
                                 seasonsByFile[id] is [var only] &&
                                 only == season &&
                                 (file.SeasonNumber is null || file.SeasonNumber == season))
                    .Select(id => files[id])
                    .ToArray();

                var shared = referenced
                    .Where(id => files.ContainsKey(id) && owned.All(f => f.FileId != id))
                    .ToArray();

                var consistent = referenced.All(id => files.ContainsKey(id) && !conflictingFileIds.Contains(id));

                return new SeasonInventory(season,
                    g
                        .OrderBy(e => e.EpisodeNumber)
                        .ThenBy(e => e.EpisodeId)
                        .ToArray(),
                    owned,
                    shared,
                    consistent);
            })
            .ToArray();
    }
}

public sealed record SeasonScoringInput
{
    public required SeasonKey Key { get; init; }

    /// <summary>The series input this season came from. Series fields are read from it, never copied.</summary>
    public required SeriesScoringInput Series { get; init; }

    public IReadOnlyList<SeriesEpisode> Episodes { get; init; } = [];

    public IReadOnlyList<SeriesFile> OwnedFiles { get; init; } = [];

    public IReadOnlyList<int> SharedFileIds { get; init; } = [];

    /// <summary>False when an episode names a file the series does not list, or a file is listed inconsistently.</summary>
    public bool StorageConsistent { get; init; } = true;

    /// <summary>Null when season watch activity is unavailable; never turned into zero plays.</summary>
    public SeasonWatchAggregate? Watch { get; init; }

    /// <summary>Season-only source findings, such as the season watch findings, which never reach the series row.</summary>
    public IReadOnlyList<SeriesFinding> SourceFindings { get; init; } = [];

    public long StoredBytes =>
        OwnedFiles
            .DistinctBy(f => f.FileId)
            .Sum(f => f.SizeBytes);

    public int StoredFileCount =>
        OwnedFiles
            .DistinctBy(f => f.FileId)
            .Count();

    public int StoredEpisodeCount => Episodes.Count(e => e.FileId is > 0);

    /// <summary>The later of series-added and every owned file's added time; null if any of them is unknown.</summary>
    public DateTimeOffset? EffectiveAddedUtc =>
        Series.SeriesAddedUtc is null || OwnedFiles.Any(f => f.AddedUtc is null)
            ? null
            : OwnedFiles
                .Select(f => f.AddedUtc)
                .Append(Series.SeriesAddedUtc)
                .Max();

    public DateTimeOffset? LatestAiredUtc(DateTimeOffset now) =>
        Episodes
            .Where(e => e.AirDateUtc <= now)
            .Select(e => e.AirDateUtc)
            .Max();

    /// <summary>Builds one input per season of the series, with each season's watch aggregate and findings.</summary>
    public static IReadOnlyList<SeasonScoringInput> FromSeries(
        SeriesScoringInput series,
        IReadOnlyDictionary<int, SeasonWatchAggregate>? watch,
        IReadOnlyList<SeriesFinding> seasonFindings) =>
        SeasonInventoryBuilder
            .Derive(series)
            .Select(inventory => new SeasonScoringInput
            {
                Key = new(series.Identity.SonarrId, series.Identity.TvdbId, inventory.SeasonNumber),
                Series = series,
                Episodes = inventory.Episodes,
                OwnedFiles = inventory.OwnedFiles,
                SharedFileIds = inventory.SharedFileIds,
                StorageConsistent = inventory.StorageConsistent,
                Watch = watch?.GetValueOrDefault(inventory.SeasonNumber),
                SourceFindings = seasonFindings,
            })
            .ToArray();
}

public sealed record SeasonEvaluation
{
    public required SeasonScoringInput Input { get; init; }

    public required int PolicyVersion { get; init; }

    public required DateTimeOffset EvaluatedUtc { get; init; }

    public required IReadOnlyList<SeriesFinding> EligibilityFindings { get; init; }

    public required IReadOnlyList<SeriesFinding> ProtectionFindings { get; init; }

    public required IReadOnlyList<SeriesFinding> ScoringFindings { get; init; }

    public required IReadOnlyList<ScoreContribution> Contributions { get; init; }

    public double? TotalScore { get; init; }

    public bool IsEligible => EligibilityFindings.Count == 0;

    public bool IsProtected => ProtectionFindings.Count != 0;

    public bool CanRecommend => IsEligible && !IsProtected && TotalScore.HasValue && Input.StoredBytes > 0;
}
