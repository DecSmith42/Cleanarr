namespace Cleanarr.Tautulli;

/// <summary>
///     Metadata for a single Plex library item as reported by Tautulli's <c>get_metadata</c> command.
///     Numeric fields are serialized as strings by Tautulli for this endpoint, unlike <c>get_history</c>.
/// </summary>
public sealed class TautulliMovieMetadata
{
    [JsonPropertyName("rating_key")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? RatingKey { get; init; }

    [JsonPropertyName("media_type")]
    public string? MediaType { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("year")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? Year { get; init; }

    /// <summary>
    ///     The Plex GUID for this item, e.g. "plex://movie/5d776b59ad5437001f79c6f8".
    /// </summary>
    [JsonPropertyName("guid")]
    public string? Guid { get; init; }

    /// <summary>
    ///     Stable external identifiers for this item in the form "imdb://ttXXXXXXX" or "tmdb://XXXXX".
    ///     Empty when Tautulli/Plex has not matched the item to an external agent.
    /// </summary>
    [JsonPropertyName("guids")]
    public IReadOnlyList<string> Guids { get; init; } = [];
}
