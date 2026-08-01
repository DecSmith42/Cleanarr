namespace Cleanarr.Tautulli;

public sealed class TautulliEpisodeHistoryPage
{
    [JsonRequired]
    [JsonPropertyName("recordsFiltered")]
    public int RecordsFiltered { get; init; }

    [JsonRequired]
    [JsonPropertyName("recordsTotal")]
    public int RecordsTotal { get; init; }

    [JsonRequired]
    [JsonPropertyName("data")]
    public IReadOnlyList<TautulliEpisodeHistoryRecord> Records { get; init; } = [];
}

public sealed record TautulliEpisodeHistoryRecord
{
    [JsonRequired]
    [JsonPropertyName("row_id")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long RowId { get; init; }

    [JsonRequired]
    [JsonPropertyName("date")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long Date { get; init; }

    [JsonPropertyName("started")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? Started { get; init; }

    [JsonPropertyName("stopped")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? Stopped { get; init; }

    [JsonPropertyName("user_id")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? UserId { get; init; }

    [JsonPropertyName("rating_key")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? RatingKey { get; init; }

    [JsonPropertyName("grandparent_rating_key")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? GrandparentRatingKey { get; init; }

    [JsonPropertyName("grandparent_title")]
    public string? GrandparentTitle { get; init; }

    [JsonPropertyName("guid")]
    public string? Guid { get; init; }

    [JsonPropertyName("media_type")]
    public string? MediaType { get; init; }
}
