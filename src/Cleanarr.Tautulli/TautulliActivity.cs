namespace Cleanarr.Tautulli;

/// <summary>The current Plex sessions, as Tautulli's <c>get_activity</c> reports them.</summary>
public sealed class TautulliActivity
{
    /// <summary>The number of sessions Tautulli reports; Tautulli sends it as a string.</summary>
    [JsonRequired]
    [JsonPropertyName("stream_count")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int StreamCount { get; init; }

    [JsonRequired]
    [JsonPropertyName("sessions")]
    public IReadOnlyList<TautulliActivitySession> Sessions { get; init; } = [];
}

/// <summary>One current Plex session, in any state (playing, paused or buffering), of any media type.</summary>
public sealed record TautulliActivitySession
{
    [JsonPropertyName("media_type")]
    public string? MediaType { get; init; }

    [JsonPropertyName("user_id")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? UserId { get; init; }

    [JsonPropertyName("rating_key")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? RatingKey { get; init; }

    /// <summary>The show's Plex rating key, or null when missing, empty, or unparsable.</summary>
    [JsonPropertyName("grandparent_rating_key")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? GrandparentRatingKey { get; init; }

    /// <summary>The Plex season number, or null when missing, empty, or unparsable.</summary>
    [JsonPropertyName("parent_media_index")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? ParentMediaIndex { get; init; }

    /// <summary>The Plex episode number, or null when missing, empty, or unparsable.</summary>
    [JsonPropertyName("media_index")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? MediaIndex { get; init; }

    [JsonPropertyName("grandparent_title")]
    public string? GrandparentTitle { get; init; }

    [JsonPropertyName("guid")]
    public string? Guid { get; init; }
}
