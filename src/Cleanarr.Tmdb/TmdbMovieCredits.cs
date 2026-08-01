namespace Cleanarr.Tmdb;

public sealed class TmdbMovieCredits
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("cast")]
    public IReadOnlyList<TmdbCastMember> Cast { get; init; } = [];

    [JsonPropertyName("crew")]
    public IReadOnlyList<TmdbCrewMember> Crew { get; init; } = [];
}

/// <summary>
///     A cast credit. <see cref="Id" /> is the stable TMDb person ID, distinct from the per-credit
///     <see cref="CreditId" />.
/// </summary>
public sealed class TmdbCastMember
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("character")]
    public string? Character { get; init; }

    [JsonPropertyName("order")]
    public int Order { get; init; }

    [JsonPropertyName("credit_id")]
    public string? CreditId { get; init; }
}

/// <summary>
///     A crew credit. <see cref="Id" /> is the stable TMDb person ID, distinct from the per-credit
///     <see cref="CreditId" />.
/// </summary>
public sealed class TmdbCrewMember
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("department")]
    public string? Department { get; init; }

    [JsonPropertyName("job")]
    public string? Job { get; init; }

    [JsonPropertyName("credit_id")]
    public string? CreditId { get; init; }
}
