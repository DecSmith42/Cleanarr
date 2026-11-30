namespace Cleanarr.Seerr.Dtos;

/// <summary>The public <c>api/v1/status</c> response. Only the version is read.</summary>
internal sealed class SeerrStatus
{
    [JsonPropertyName("version")]
    public string? Version { get; init; }
}

/// <summary>
///     The <c>api/v1/auth/me</c> response. Only the ID and permission bits are bound; the user name, email and every
///     other field are never read.
/// </summary>
internal sealed class SeerrCurrentUser
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonRequired]
    [JsonPropertyName("permissions")]
    public long Permissions { get; init; }
}
