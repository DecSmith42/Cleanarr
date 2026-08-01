namespace Cleanarr.Tmdb;

public sealed class TmdbTvAggregateCredits
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonRequired]
    [JsonPropertyName("cast")]
    public IReadOnlyList<TmdbTvCastMember> Cast { get; init; } = [];

    [JsonRequired]
    [JsonPropertyName("crew")]
    public IReadOnlyList<TmdbTvCrewMember> Crew { get; init; } = [];
}

public sealed class TmdbTvCastMember
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("order")]
    public int? Order { get; init; }

    [JsonRequired]
    [JsonPropertyName("roles")]
    public IReadOnlyList<TmdbTvCastRole> Roles { get; init; } = [];
}

public sealed class TmdbTvCastRole
{
    [JsonPropertyName("character")]
    public string? Character { get; init; }

    [JsonPropertyName("credit_id")]
    public string? CreditId { get; init; }

    [JsonPropertyName("episode_count")]
    public int? EpisodeCount { get; init; }
}

public sealed class TmdbTvCrewMember
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("department")]
    public string? Department { get; init; }

    [JsonRequired]
    [JsonPropertyName("jobs")]
    public IReadOnlyList<TmdbTvCrewJob> Jobs { get; init; } = [];
}

public sealed class TmdbTvCrewJob
{
    [JsonPropertyName("job")]
    public string Job { get; init; } = string.Empty;

    [JsonPropertyName("credit_id")]
    public string? CreditId { get; init; }

    [JsonPropertyName("episode_count")]
    public int? EpisodeCount { get; init; }
}
