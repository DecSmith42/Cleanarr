namespace Cleanarr.E2EHost.Scenarios;

/// <summary>Builds small, deterministic synthetic Tautulli watch-history/metadata fixtures for E2E scenarios.</summary>
internal static class TautulliFixture
{
    /// <summary>
    ///     Builds <paramref name="plays" /> history rows for <paramref name="movie" />, the most recent dated
    ///     <paramref name="lastWatchedUtc" /> and earlier ones spaced three days apart, spread across
    ///     <paramref name="viewers" /> distinct synthetic Plex user IDs.
    /// </summary>
    public static List<TautulliHistoryRecord> BuildHistory(
        RadarrMovie movie,
        int ratingKey,
        int plays,
        int viewers,
        DateTimeOffset? lastWatchedUtc)
    {
        var records = new List<TautulliHistoryRecord>();

        if (plays <= 0 || lastWatchedUtc is null)
            return records;

        var distinctViewers = Math.Max(1, viewers);

        for (var i = 0; i < plays; i++)
        {
            var userId = 9_000 + i % distinctViewers;
            var watchedAt = lastWatchedUtc.Value.AddDays(-3 * i);

            records.Add(new()
            {
                Date = watchedAt.ToUnixTimeSeconds(),
                Title = movie.Title,
                Year = movie.Year,
                MediaType = "movie",
                RatingKey = ratingKey,
                PlayDuration = movie.Runtime > 0
                    ? movie.Runtime * 60
                    : 6_000,
                UserId = userId,
                Guid = $"plex://movie/{ratingKey:x24}",
            });
        }

        return records;
    }

    public static TautulliMovieMetadata BuildMetadata(RadarrMovie movie, int ratingKey) =>
        new()
        {
            RatingKey = ratingKey,
            MediaType = "movie",
            Title = movie.Title,
            Year = movie.Year,
            Guid = $"plex://movie/{ratingKey:x24}",
            Guids = [$"tmdb://{movie.TmdbId}"],
        };
}
