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

    /// <summary>
    ///     The Plex user's numeric identifier: the plex.tv account ID. It is user activity data, used to count distinct
    ///     viewers and, in memory for one ranking run only, to match Seerr requesters to their plays (design 09). Never
    ///     log, persist or display it.
    /// </summary>
    [JsonPropertyName("user_id")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? UserId { get; init; }

    [JsonPropertyName("rating_key")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? RatingKey { get; init; }

    [JsonPropertyName("grandparent_rating_key")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? GrandparentRatingKey { get; init; }

    /// <summary>The season's Plex rating key, or null when missing, empty, or unparsable.</summary>
    [JsonPropertyName("parent_rating_key")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? ParentRatingKey { get; init; }

    /// <summary>The Plex season number at play time, or null when missing, empty, or unparsable.</summary>
    [JsonPropertyName("parent_media_index")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? ParentMediaIndex { get; init; }

    /// <summary>The Plex episode number at play time, or null when missing, empty, or unparsable.</summary>
    [JsonPropertyName("media_index")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? MediaIndex { get; init; }

    [JsonPropertyName("grandparent_title")]
    public string? GrandparentTitle { get; init; }

    [JsonPropertyName("guid")]
    public string? Guid { get; init; }

    [JsonPropertyName("media_type")]
    public string? MediaType { get; init; }
}
