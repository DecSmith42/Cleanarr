namespace Cleanarr.E2EHost.Scenarios;

internal static class SeriesFixture
{
    public const int BaselineId = 100_001;
    public const int UnwatchedId = 100_002;
    public const int ContinuingId = 100_003;
    public const int RecentlyAiredId = 100_004;
    public const int RecentlyAddedId = 100_005;
    public const int IncompleteId = 100_006;
    public const int ManualId = 100_007;

    public static FakeSonarrClient Build(E2EScenario scenario, DateTimeOffset now)
    {
        var series = scenario == E2EScenario.Empty
            ? []
            : new[]
            {
                Create(BaselineId, "Cobalt Observatory", now),
                Create(UnwatchedId, "Moss Archive", now),
                Create(ContinuingId, "Silver Estuary", now, "continuing"),
                Create(RecentlyAiredId, "Ember Almanac", now),
                Create(RecentlyAddedId, "Saffron Station", now),
                Create(IncompleteId, "Opal Chronicle", now, "unknown"),
                Create(ManualId, "Velvet Signal", now),
            };

        var episodes = new Dictionary<int, IReadOnlyList<SonarrEpisode>>();
        var files = new Dictionary<int, IReadOnlyList<SonarrEpisodeFile>>();

        foreach (var show in series)
        {
            var aired = show.Id == RecentlyAiredId
                ? now.AddDays(-2)
                : now.AddYears(-2);

            var added = show.Id == RecentlyAddedId
                ? now.AddDays(-2)
                : now.AddYears(-1);

            var firstFile = show.Id * 10;

            episodes[show.Id] =
            [
                Episode(show.Id, 1, 1, firstFile, aired),
                Episode(show.Id, 1, 2, firstFile, aired),
                Episode(show.Id, 2, 1, firstFile + 1, aired),
                Episode(show.Id, 0, 1, firstFile + 2, aired),
            ];

            files[show.Id] =
            [
                new()
                {
                    Id = firstFile,
                    SeriesId = show.Id,
                    Size = 4_000_000_000,
                    DateAdded = added,
                },
                new()
                {
                    Id = firstFile + 1,
                    SeriesId = show.Id,
                    Size = 3_000_000_000,
                    DateAdded = added,
                },
                new()
                {
                    Id = firstFile + 2,
                    SeriesId = show.Id,
                    Size = 1_000_000_000,
                    DateAdded = added,
                },
            ];
        }

        if (scenario == E2EScenario.ProtectedIncomplete)
            files[IncompleteId] = files[IncompleteId]
                .Take(2)
                .ToArray();

        return new(SyntheticServices.HealthySonarrStatus(now),
            scenario == E2EScenario.IntegrationErrors
                ? new HttpRequestException("Synthetic E2E failure: Sonarr status probe unreachable.")
                : null,
            scenario == E2EScenario.Loading
                ? TimeSpan.FromMilliseconds(300)
                : TimeSpan.Zero)
        {
            Series = series,
            Episodes = episodes,
            EpisodeFiles = files,
        };
    }

    private static SonarrSeries Create(int id, string title, DateTimeOffset now, string status = "ended") =>
        new()
        {
            Id = id,
            TmdbId = id,
            TvdbId = id + 1_000_000,
            ImdbId = $"tt{id + 2_000_000}",
            Title = title,
            Year = 2018,
            Status = status,
            Added = now.AddYears(-3),
            Monitored = false,
            Tags = [42],
            Statistics = new()
            {
                EpisodeCount = 4,
                TotalEpisodeCount = 4,
                EpisodeFileCount = 3,
                SizeOnDisk = 8_000_000_000,
            },
        };

    private static SonarrEpisode Episode(int seriesId, int season, int episode, int fileId, DateTimeOffset aired) =>
        new()
        {
            Id = seriesId * 100 + season * 10 + episode,
            SeriesId = seriesId,
            SeasonNumber = season,
            EpisodeNumber = episode,
            EpisodeFileId = fileId,
            HasFile = true,
            Monitored = false,
            AirDateUtc = aired,
        };

    public static void ConfigureWatch(FakeTautulliClient client, FakeSonarrClient sonarr, DateTimeOffset now)
    {
        var show = sonarr.Series.FirstOrDefault(s => s.Id == BaselineId);

        if (show is null)
            return;

        // Two Plex show keys resolve to one series; repeated episode plays remain distinct.
        client.ShowMetadata = new Dictionary<int, TautulliShowMetadata>
        {
            [800_001] = ShowMetadata(show, 800_001),
            [800_002] = ShowMetadata(show, 800_002),
        };

        client.EpisodeHistory = Enumerable
            .Range(1, 4)
            .Select(index => new TautulliEpisodeHistoryRecord
            {
                RowId = index,
                Date = now
                    .AddDays(-40 + index)
                    .ToUnixTimeSeconds(),
                Started = now
                    .AddDays(-40 + index)
                    .ToUnixTimeSeconds(),
                Stopped = now
                    .AddDays(-40 + index)
                    .AddMinutes(45)
                    .ToUnixTimeSeconds(),
                UserId = index % 2 + 1,
                RatingKey = 900_000 + index,
                GrandparentRatingKey = index < 3
                    ? 800_001
                    : 800_002,
                MediaType = "episode",
            })
            .ToArray();
    }

    private static TautulliShowMetadata ShowMetadata(SonarrSeries show, int key) =>
        new()
        {
            RatingKey = key,
            MediaType = "show",
            Title = show.Title,
            Year = show.Year,
            Guids = [$"tmdb://{show.TmdbId}", $"tvdb://{show.TvdbId}", $"imdb://{show.ImdbId}"],
        };
}
