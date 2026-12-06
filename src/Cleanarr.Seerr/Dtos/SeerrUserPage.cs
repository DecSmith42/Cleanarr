namespace Cleanarr.Seerr.Dtos;

// One page of api/v1/user. Each user binds only id, userType and plexId: a deliberate exception to the rule that Seerr
// DTOs bind no user field but id and displayName, because matching a requester to a Plex account needs the link. The
// user name, display name, email, Plex user name, avatar and every other field are left out, so System.Text.Json never
// reads them into an object.

internal sealed class SeerrUserPage
{
    [JsonPropertyName("pageInfo")]
    public SeerrPageInfo? PageInfo { get; init; }

    [JsonPropertyName("results")]
    public List<SeerrUserDto?>? Results { get; init; }
}

internal sealed class SeerrUserDto
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonRequired]
    [JsonPropertyName("userType")]
    public int UserType { get; init; }

    // Required as a property, nullable as a value. Seerr omits plexId entirely for a caller without MANAGE_USERS, so a
    // missing property fails the read instead of reading as "no Plex link".
    [JsonRequired]
    [JsonPropertyName("plexId")]
    public long? PlexId { get; init; }
}
