namespace Cleanarr.Application.Tmdb;

/// <summary>A persisted TMDb metadata snapshot for one movie.</summary>
public sealed record CachedTmdbMovieMetadata
{
    public required int TmdbMovieId { get; init; }

    public required MovieCredits Credits { get; init; }

    public required DateTimeOffset CachedUtc { get; init; }
}
