namespace Cleanarr.E2EHost.Scenarios;

/// <summary>
///     Builds small, deterministic <see cref="RadarrMovie" /> fixtures for E2E scenarios. Every value is
///     synthetic: no real library titles, paths, or identifiers are used.
/// </summary>
internal static class MovieBuilder
{
    public static RadarrMovie Create(
        int tmdbId,
        string title,
        int year,
        bool hasFile,
        long fileSizeBytes,
        DateTimeOffset? digitalRelease,
        DateTimeOffset? added,
        decimal? criticScore = null,
        int? criticVotes = 500,
        decimal? audienceScore = null,
        int? audienceVotes = 500,
        IReadOnlyList<int>? tags = null,
        string? imdbId = null,
        string? folderPath = null)
    {
        var movieFile = hasFile
            ? new RadarrMovieFile
            {
                MovieId = tmdbId,
                RelativePath = $"{title}.mkv",
                // Radarr builds the file path from the movie folder, so a file always sits under it.
                Path = folderPath is null
                    ? null
                    : $"{folderPath}/{tmdbId}.mkv",
                Size = fileSizeBytes,
                DateAdded = added ?? digitalRelease ?? DateTimeOffset.UnixEpoch,
            }
            : null;

        return new()
        {
            Id = tmdbId,
            TmdbId = tmdbId,
            ImdbId = imdbId,
            Title = title,
            Path = folderPath,
            SortTitle = title,
            CleanTitle = title,
            Year = year,
            HasFile = hasFile,
            Monitored = true,
            IsAvailable = true,
            DigitalRelease = digitalRelease,
            ReleaseDate = digitalRelease,
            Added = added ?? digitalRelease ?? DateTimeOffset.UnixEpoch,
            SizeOnDisk = hasFile
                ? fileSizeBytes
                : 0,
            MovieFile = movieFile,
            Tags = tags ?? [],
            Ratings = new()
            {
                Metacritic = criticScore is { } critic
                    ? new RadarrRating
                    {
                        Value = critic,
                        Votes = criticVotes ?? 0,
                        Type = "user",
                    }
                    : null,
                Tmdb = audienceScore is { } audience
                    ? new RadarrRating
                    {
                        Value = audience,
                        Votes = audienceVotes ?? 0,
                        Type = "user",
                    }
                    : null,
            },
        };
    }
}
