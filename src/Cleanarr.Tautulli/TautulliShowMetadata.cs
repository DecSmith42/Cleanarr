namespace Cleanarr.Tautulli;

public sealed class TautulliShowMetadata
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

    [JsonPropertyName("guid")]
    public string? Guid { get; init; }

    [JsonPropertyName("guids")]
    public IReadOnlyList<string> Guids { get; init; } = [];
}
