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

    /// <summary>The file path as Sonarr sees it, built from the series folder. Optional, and never logged.</summary>
    public string? Path { get; init; }
}
