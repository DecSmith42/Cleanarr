namespace Cleanarr.E2EHost.Scenarios;

/// <summary>Builds minimal, deterministic synthetic TMDb credits/details fixtures for E2E scenarios.</summary>
internal static class TmdbFixture
{
    public static TmdbMovieDetails BuildDetails(RadarrMovie movie) =>
        new()
        {
            Id = movie.TmdbId,
            ImdbId = movie.ImdbId,
            Title = movie.Title,
            OriginalTitle = movie.Title,
            Overview = movie.Overview ?? "Synthetic overview for E2E testing.",
            Status = "Released",
            ReleaseDate = movie.DigitalRelease is { } release
                ? DateOnly.FromDateTime(release.UtcDateTime)
                : null,
            Runtime = movie.Runtime > 0
                ? movie.Runtime
                : 100,
            Popularity = movie.Popularity,
            VoteAverage = movie.Ratings?.Tmdb?.Value ?? 0m,
            VoteCount = movie.Ratings?.Tmdb?.Votes ?? 0,
            ProductionCompanies = [],
        };

    public static TmdbMovieCredits BuildCredits(RadarrMovie movie) =>
        new()
        {
            Id = movie.TmdbId,
            Cast =
            [
                new()
                {
                    Id = movie.TmdbId + 1_000_000,
                    Name = $"Lead performer for {movie.Title}",
                    Character = "Lead",
                    Order = 0,
                },
                new()
                {
                    Id = movie.TmdbId + 2_000_000,
                    Name = $"Supporting performer for {movie.Title}",
                    Character = "Supporting",
                    Order = 1,
                },
            ],
            Crew =
            [
                new()
                {
                    Id = movie.TmdbId + 3_000_000,
                    Name = $"Director for {movie.Title}",
                    Department = "Directing",
                    Job = "Director",
                },
            ],
        };
}
