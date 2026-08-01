namespace Cleanarr.Tmdb;

public sealed class TmdbMovieDetails
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("imdb_id")]
    public string? ImdbId { get; init; }

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("original_title")]
    public string? OriginalTitle { get; init; }

    [JsonPropertyName("overview")]
    public string? Overview { get; init; }

    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("release_date")]
    [JsonConverter(typeof(TmdbNullableDateOnlyConverter))]
    public DateOnly? ReleaseDate { get; init; }

    [JsonPropertyName("runtime")]
    public int? Runtime { get; init; }

    [JsonPropertyName("popularity")]
    public decimal Popularity { get; init; }

    [JsonPropertyName("vote_average")]
    public decimal VoteAverage { get; init; }

    [JsonPropertyName("vote_count")]
    public int VoteCount { get; init; }

    [JsonPropertyName("adult")]
    public bool Adult { get; init; }

    [JsonPropertyName("production_companies")]
    public IReadOnlyList<TmdbProductionCompanyReference> ProductionCompanies { get; init; } = [];
}

/// <summary>
///     The abbreviated production-company representation embedded in movie details. Use
///     <see cref="ITmdbClient.GetProductionCompanyAsync" /> for full company metadata.
/// </summary>
public sealed class TmdbProductionCompanyReference
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("origin_country")]
    public string? OriginCountry { get; init; }

    [JsonPropertyName("logo_path")]
    public string? LogoPath { get; init; }
}
