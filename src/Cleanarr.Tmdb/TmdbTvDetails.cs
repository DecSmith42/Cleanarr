namespace Cleanarr.Tmdb;

public sealed class TmdbTvDetails
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("vote_average")]
    public decimal? VoteAverage { get; init; }

    [JsonPropertyName("vote_count")]
    public int? VoteCount { get; init; }

    [JsonPropertyName("first_air_date")]
    [JsonConverter(typeof(TmdbNullableDateOnlyConverter))]
    public DateOnly? FirstAirDate { get; init; }

    [JsonPropertyName("last_air_date")]
    [JsonConverter(typeof(TmdbNullableDateOnlyConverter))]
    public DateOnly? LastAirDate { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonRequired]
    [JsonPropertyName("production_companies")]
    public IReadOnlyList<TmdbProductionCompanyReference> ProductionCompanies { get; init; } = [];

    [JsonRequired]
    [JsonPropertyName("created_by")]
    public IReadOnlyList<TmdbTvCreator> CreatedBy { get; init; } = [];
}

public sealed class TmdbTvCreator
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;
}

public sealed class TmdbTvExternalIds
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonRequired]
    [JsonPropertyName("tvdb_id")]
    public int? TvdbId { get; init; }

    [JsonRequired]
    [JsonPropertyName("imdb_id")]
    public string? ImdbId { get; init; }
}

public sealed class TmdbTvSearchItem
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("first_air_date")]
    [JsonConverter(typeof(TmdbNullableDateOnlyConverter))]
    public DateOnly? FirstAirDate { get; init; }
}

public sealed class TmdbTvFindResult
{
    [JsonRequired]
    [JsonPropertyName("tv_results")]
    public IReadOnlyList<TmdbTvSearchItem> TvResults { get; init; } = [];
}
