namespace Cleanarr.Tmdb;

public sealed class TmdbMovieSearchResult
{
    [JsonPropertyName("page")]
    public int Page { get; init; }

    [JsonPropertyName("results")]
    public IReadOnlyList<TmdbMovieSummary> Results { get; init; } = [];

    [JsonPropertyName("total_pages")]
    public int TotalPages { get; init; }

    [JsonPropertyName("total_results")]
    public int TotalResults { get; init; }
}

public sealed class TmdbMovieSummary
{
    [JsonRequired]
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("original_title")]
    public string? OriginalTitle { get; init; }

    [JsonPropertyName("release_date")]
    [JsonConverter(typeof(TmdbNullableDateOnlyConverter))]
    public DateOnly? ReleaseDate { get; init; }

    [JsonPropertyName("popularity")]
    public decimal Popularity { get; init; }

    [JsonPropertyName("vote_average")]
    public decimal VoteAverage { get; init; }

    [JsonPropertyName("vote_count")]
    public int VoteCount { get; init; }

    [JsonPropertyName("adult")]
    public bool Adult { get; init; }

    [JsonPropertyName("overview")]
    public string? Overview { get; init; }
}
