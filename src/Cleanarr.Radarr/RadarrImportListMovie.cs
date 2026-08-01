namespace Cleanarr.Radarr;

/// <summary>A movie currently returned by one or more enabled Radarr import lists.</summary>
public sealed class RadarrImportListMovie
{
    [JsonRequired]
    [JsonPropertyName("tmdbId")]
    public int TmdbId { get; init; }

    [JsonPropertyName("lists")]
    public IReadOnlyList<int> Lists { get; init; } = [];
}
