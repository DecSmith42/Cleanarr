namespace Cleanarr.Tautulli;

/// <summary>The kind of Plex item whose children <see cref="ITautulliClient.GetChildrenMetadataAsync" /> lists.</summary>
public enum TautulliChildrenParent
{
    /// <summary>A show, whose children are seasons.</summary>
    Show,

    /// <summary>A season, whose children are episodes.</summary>
    Season,
}

/// <summary>One validated child of a Plex show or season.</summary>
/// <param name="RatingKey">The child's Plex rating key, always positive.</param>
/// <param name="ParentRatingKey">The parent's rating key, always the requested key.</param>
/// <param name="MediaIndex">The season number (for a show's child) or episode number (for a season's child).</param>
/// <param name="ParentMediaIndex">
///     For an episode, its season number, the same for every child of one season. Always null for a season.
/// </param>
public sealed record TautulliChildMetadata(int RatingKey, int ParentRatingKey, int MediaIndex, int? ParentMediaIndex);

internal sealed class TautulliChildrenResponse
{
    [JsonRequired]
    [JsonPropertyName("children_count")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? ChildrenCount { get; init; }

    [JsonRequired]
    [JsonPropertyName("children_list")]
    public IReadOnlyList<TautulliChildRecord?>? Children { get; init; }
}

internal sealed class TautulliChildRecord
{
    [JsonPropertyName("rating_key")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? RatingKey { get; init; }

    [JsonPropertyName("parent_rating_key")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? ParentRatingKey { get; init; }

    [JsonPropertyName("media_index")]
    [JsonConverter(typeof(TautulliNullableIntConverter))]
    public int? MediaIndex { get; init; }

    [JsonPropertyName("parent_media_index")]
    [JsonConverter(typeof(TautulliOptionalIndexConverter))]
    public int? ParentMediaIndex { get; init; }

    [JsonPropertyName("media_type")]
    public string? MediaType { get; init; }
}
