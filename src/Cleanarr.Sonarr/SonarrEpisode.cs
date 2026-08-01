namespace Cleanarr.Sonarr;

public sealed class SonarrEpisode
{
    [JsonRequired]
    public int Id { get; init; }

    [JsonRequired]
    public int SeriesId { get; init; }

    [JsonRequired]
    public int SeasonNumber { get; init; }

    [JsonRequired]
    public int EpisodeNumber { get; init; }

    public DateTimeOffset? AirDateUtc { get; init; }

    public int? EpisodeFileId { get; init; }

    public bool? HasFile { get; init; }

    public bool? Monitored { get; init; }
}
