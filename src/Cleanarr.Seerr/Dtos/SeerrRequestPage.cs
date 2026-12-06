namespace Cleanarr.Seerr.Dtos;

// These DTOs bind only the fields Cleanarr needs. Every other field Seerr sends, including the requester's email,
// Plex user name, Plex token, avatar and permissions, is left out, so System.Text.Json never reads it into an object.
// SeerrPageInfo is shared with the user list (SeerrUserPage.cs), the one DTO that binds a user's Plex link.

internal sealed class SeerrRequestPage
{
    [JsonPropertyName("pageInfo")]
    public SeerrPageInfo? PageInfo { get; init; }

    [JsonPropertyName("results")]
    public List<SeerrRequest?>? Results { get; init; }
}

internal sealed class SeerrPageInfo
{
    [JsonRequired]
    [JsonPropertyName("pages")]
    public int Pages { get; init; }

    [JsonRequired]
    [JsonPropertyName("pageSize")]
    public int PageSize { get; init; }

    [JsonRequired]
    [JsonPropertyName("results")]
    public int Results { get; init; }

    [JsonRequired]
    [JsonPropertyName("page")]
    public int Page { get; init; }
}

internal sealed class SeerrRequest
{
    [JsonPropertyName("id")]
    public int? Id { get; init; }

    [JsonPropertyName("status")]
    public int? Status { get; init; }

    [JsonPropertyName("type")]
    public string? Type { get; init; }

    [JsonPropertyName("is4k")]
    public bool? Is4k { get; init; }

    [JsonPropertyName("isAutoRequest")]
    public bool? IsAutoRequest { get; init; }

    [JsonPropertyName("createdAt")]
    [JsonConverter(typeof(SeerrUtcDateTimeOffsetConverter))]
    public DateTimeOffset? CreatedAt { get; init; }

    [JsonPropertyName("media")]
    public SeerrMedia? Media { get; init; }

    [JsonPropertyName("requestedBy")]
    public SeerrRequestUser? RequestedBy { get; init; }

    // Bound loosely and never validated: whole-series protection does not need season detail.
    [JsonPropertyName("seasons")]
    public List<SeerrSeasonRequest?>? Seasons { get; init; }
}

internal sealed class SeerrMedia
{
    [JsonPropertyName("id")]
    public int? Id { get; init; }

    [JsonPropertyName("mediaType")]
    public string? MediaType { get; init; }

    [JsonPropertyName("tmdbId")]
    public int? TmdbId { get; init; }

    [JsonPropertyName("tvdbId")]
    public int? TvdbId { get; init; }

    // Read only to decide whether clearing the record would also remove 4K data (design 09 section 9.2). Bound loosely:
    // a missing or unknown value can only stop a clear.
    [JsonPropertyName("status4k")]
    public int? Status4k { get; init; }
}

internal sealed class SeerrRequestUser
{
    [JsonPropertyName("id")]
    public int? Id { get; init; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }
}

internal sealed class SeerrSeasonRequest
{
    [JsonPropertyName("seasonNumber")]
    public int? SeasonNumber { get; init; }
}
