namespace Cleanarr.Sonarr;

public sealed record SonarrEpisodeFile
{
    [JsonRequired]
    public int Id { get; init; }

    [JsonRequired]
    public int SeriesId { get; init; }

    [JsonRequired]
    public long Size { get; init; }

    public DateTimeOffset? DateAdded { get; init; }
}
