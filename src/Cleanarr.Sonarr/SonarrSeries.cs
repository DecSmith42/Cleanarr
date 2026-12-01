namespace Cleanarr.Sonarr;

public sealed class SonarrSeries
{
    [JsonRequired]
    public int Id { get; init; }

    public int? TvdbId { get; init; }

    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public string Title { get; init; } = string.Empty;

    public int? Year { get; init; }

    public string Status { get; init; } = string.Empty;

    public bool? Monitored { get; init; }

    /// <summary>
    ///     Sonarr's series type as sent (<c>standard</c>, <c>daily</c>, or <c>anime</c>), or null when the response omits
    ///     it. It is not validated here.
    /// </summary>
    public string? SeriesType { get; init; }

    public DateTimeOffset? Added { get; init; }

    /// <summary>
    ///     The series folder as Sonarr sees it. Optional, so a missing path is a storage allocation finding rather than a
    ///     parse failure. Never log it.
    /// </summary>
    public string? Path { get; init; }

    [JsonRequired]
    public IReadOnlyList<int> Tags { get; init; } = [];

    public SonarrSeriesStatistics? Statistics { get; init; }
}

public sealed class SonarrSeriesStatistics
{
    public int? EpisodeFileCount { get; init; }

    public int? EpisodeCount { get; init; }

    public int? TotalEpisodeCount { get; init; }

    public long? SizeOnDisk { get; init; }
}
