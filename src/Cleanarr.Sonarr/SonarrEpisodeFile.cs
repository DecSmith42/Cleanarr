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

    /// <summary>
    ///     The season Sonarr files this episode file under, or null when the response omits it. It is read only for
    ///     display and cross-checks: a file's seasons come from the episodes that reference it, never from this value.
    /// </summary>
    public int? SeasonNumber { get; init; }
}
