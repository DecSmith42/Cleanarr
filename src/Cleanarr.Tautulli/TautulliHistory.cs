namespace Cleanarr.Tautulli;

public sealed class TautulliHistoryPage
{
    [JsonPropertyName("recordsTotal")]
    public int RecordsTotal { get; init; }

    [JsonPropertyName("data")]
    public IReadOnlyList<TautulliHistoryRecord> Records { get; init; } = [];
}

public sealed class TautulliHistoryRecord
{
    [JsonPropertyName("date")]
    public long Date { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("year")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? Year { get; init; }

    [JsonPropertyName("media_type")]
    public string? MediaType { get; init; }

    [JsonPropertyName("rating_key")]
    public int? RatingKey { get; init; }

    [JsonPropertyName("play_duration")]
    public int PlayDuration { get; init; }

    /// <summary>
    ///     The Plex user's numeric identifier: the plex.tv account ID. It is user activity data, used to count distinct
    ///     viewers and, in memory for one ranking run only, to match Seerr requesters to their plays (design 09). Never
    ///     log, persist or display it. Usernames and friendly names are intentionally not exposed.
    /// </summary>
    [JsonPropertyName("user_id")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? UserId { get; init; }

    /// <summary>
    ///     The Plex GUID of the played item, e.g. "plex://movie/5d776b59ad5437001f79c6f8" for the
    ///     new Plex movie agent. Older agents use a different scheme and do not embed a stable
    ///     TMDb/IMDb identifier; use <see cref="ITautulliClient.GetMovieMetadataAsync" /> to resolve
    ///     external identifiers for a rating key.
    /// </summary>
    [JsonPropertyName("guid")]
    public string? Guid { get; init; }
}
