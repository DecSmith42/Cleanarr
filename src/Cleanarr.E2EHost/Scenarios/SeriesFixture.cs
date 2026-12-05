namespace Cleanarr.E2EHost.Scenarios;

internal static class SeriesFixture
{
    public const int BaselineId = 100_001;
    /// <summary>An ended, unwatched series whose season 2 owns two episode files (S2E1 and S2E2).</summary>
    public const int UnwatchedId = 100_002;
    public const int ContinuingId = 100_003;
    public const int RecentlyAiredId = 100_004;
    public const int RecentlyAddedId = 100_005;
    public const int IncompleteId = 100_006;
    public const int ManualId = 100_007;

    /// <summary>
    ///     A continuing (protected) series with one episode file that holds an episode of season 1 and one of season 2,
    ///     so both seasons share it and neither owns it.
    /// </summary>
    public const int CrossSeasonId = 100_008;

    /// <summary>
    ///     A continuing (protected) series with in-window episode history whose Plex children list a season-1 episode 3
    ///     that Sonarr does not have, so Plex and Sonarr season numbering cannot be proven to agree.
    /// </summary>
    public const int NumberingMismatchId = 100_009;

    /// <summary>The two Plex show keys that both resolve to the baseline series.</summary>
    public const int BaselineShowKey = 800_001;

    public const int SecondBaselineShowKey = 800_002;

    /// <summary>The Plex show key of the numbering-mismatch series.</summary>
    public const int NumberingMismatchShowKey = 800_003;

    /// <summary>The series count of every non-empty scenario.</summary>
    public const int SeriesCount = 9;

    public static FakeSonarrClient Build(E2EScenario scenario, DateTimeOffset now)
    {
        var shows = scenario == E2EScenario.Empty
            ? []
            : new (int Id, string Title, string Status)[]
            {
                (BaselineId, "Cobalt Observatory", "ended"),
                (UnwatchedId, "Moss Archive", "ended"),
                (ContinuingId, "Silver Estuary", "continuing"),
                (RecentlyAiredId, "Ember Almanac", "ended"),
                (RecentlyAddedId, "Saffron Station", "ended"),
                (IncompleteId, "Opal Chronicle", "unknown"),
                (ManualId, "Velvet Signal", "ended"),
                (CrossSeasonId, "Amber Lattice", "continuing"),
                (NumberingMismatchId, "Indigo Harbor", "continuing"),
            };

        List<SonarrSeries> series = [];
        var episodes = new Dictionary<int, IReadOnlyList<SonarrEpisode>>();
        var files = new Dictionary<int, IReadOnlyList<SonarrEpisodeFile>>();

        foreach (var (id, title, status) in shows)
        {
            var aired = id == RecentlyAiredId
                ? now.AddDays(-2)
                : now.AddYears(-2);

            var added = id == RecentlyAddedId
                ? now.AddDays(-2)
                : now.AddYears(-1);

            var firstFile = id * 10;

            if (id == CrossSeasonId)
            {
                // File firstFile + 1 holds S1E2 and S2E1; Sonarr files it under season 1.
                episodes[id] =
                [
                    Episode(id, 1, 1, firstFile, aired),
                    Episode(id, 1, 2, firstFile + 1, aired),
                    Episode(id, 2, 1, firstFile + 1, aired),
                    Episode(id, 2, 2, firstFile + 3, aired),
                    Episode(id, 0, 1, firstFile + 2, aired),
                ];

                files[id] =
                [
                    EpisodeFile(firstFile, id, 2_000_000_000, 1, added),
                    EpisodeFile(firstFile + 1, id, 3_000_000_000, 1, added),
                    EpisodeFile(firstFile + 2, id, 1_000_000_000, 0, added),
                    EpisodeFile(firstFile + 3, id, 2_500_000_000, 2, added),
                ];
            }
            else if (id == UnwatchedId)
            {
                // As below, except that season 2 owns two files, S2E1 and S2E2, of the same total size, so a season
                // deletion has more than one file step. The series' bytes, scores and ranks are unchanged.
                episodes[id] =
                [
                    Episode(id, 1, 1, firstFile, aired),
                    Episode(id, 1, 2, firstFile, aired),
                    Episode(id, 2, 1, firstFile + 1, aired),
                    Episode(id, 2, 2, firstFile + 3, aired),
                    Episode(id, 0, 1, firstFile + 2, aired),
                ];

                files[id] =
                [
                    EpisodeFile(firstFile, id, 4_000_000_000, 1, added),
                    EpisodeFile(firstFile + 1, id, 1_500_000_000, 2, added),
                    EpisodeFile(firstFile + 3, id, 1_500_000_000, 2, added),
                    EpisodeFile(firstFile + 2, id, 1_000_000_000, 0, added),
                ];
            }
            else
            {
                // S1E1 and S1E2 share one multi-episode file, which season 1 owns.
                episodes[id] =
                [
                    Episode(id, 1, 1, firstFile, aired),
                    Episode(id, 1, 2, firstFile, aired),
                    Episode(id, 2, 1, firstFile + 1, aired),
                    Episode(id, 0, 1, firstFile + 2, aired),
                ];

                files[id] =
                [
                    EpisodeFile(firstFile, id, 4_000_000_000, 1, added),
                    EpisodeFile(firstFile + 1, id, 3_000_000_000, 2, added),
                    EpisodeFile(firstFile + 2, id, 1_000_000_000, 0, added),
                ];
            }

            series.Add(Create(id, title, now, status, episodes[id], files[id]));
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

    internal static SonarrSeries Create(
        int id,
        string title,
        DateTimeOffset now,
        string status,
        IReadOnlyList<SonarrEpisode> episodes,
        IReadOnlyList<SonarrEpisodeFile> files,
        string? path = null) =>
        new()
        {
            Id = id,
            Path = path,
            TmdbId = id,
            TvdbId = id + 1_000_000,
            ImdbId = $"tt{id + 2_000_000}",
            Title = title,
            Year = 2018,
            Status = status,
            SeriesType = "standard",
            Added = now.AddYears(-3),
            Monitored = false,
            Tags = [42],
            Statistics = new()
            {
                EpisodeCount = episodes.Count,
                TotalEpisodeCount = episodes.Count,
                EpisodeFileCount = files.Count,
                SizeOnDisk = files.Sum(file => file.Size),
            },
        };

    internal static SonarrEpisode Episode(int seriesId, int season, int episode, int fileId, DateTimeOffset aired) =>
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

    internal static SonarrEpisodeFile EpisodeFile(
        int id,
        int seriesId,
        long size,
        int season,
        DateTimeOffset added,
        string? path = null) =>
        new()
        {
            Id = id,
            Path = path,
            SeriesId = seriesId,
            SeasonNumber = season,
            Size = size,
            DateAdded = added,
        };

    public static void ConfigureWatch(FakeTautulliClient client, FakeSonarrClient sonarr, DateTimeOffset now)
    {
        var show = sonarr.Series.FirstOrDefault(s => s.Id == BaselineId);
        var mismatch = sonarr.Series.FirstOrDefault(s => s.Id == NumberingMismatchId);

        if (show is null || mismatch is null)
            return;

        // Two Plex show keys resolve to one series; repeated episode plays remain distinct.
        client.ShowMetadata = new Dictionary<int, TautulliShowMetadata>
        {
            [BaselineShowKey] = ShowMetadata(show, BaselineShowKey),
            [SecondBaselineShowKey] = ShowMetadata(show, SecondBaselineShowKey),
            [NumberingMismatchShowKey] = ShowMetadata(mismatch, NumberingMismatchShowKey),
        };

        // Each baseline row names a Sonarr episode by its Plex season and episode numbers.
        (int Season, int Episode)[] baselineEpisodes = [(1, 1), (1, 2), (2, 1), (0, 1)];

        var baselineRows = Enumerable
            .Range(1, 4)
            .Select(index => HistoryRow(index,
                now.AddDays(-40 + index),
                index % 2 + 1,
                index < 3
                    ? BaselineShowKey
                    : SecondBaselineShowKey,
                baselineEpisodes[index - 1]));

        // The mismatch series' one play names an episode Sonarr has, so only the numbering check fails.
        var mismatchRow = HistoryRow(5, now.AddDays(-50), 1, NumberingMismatchShowKey, (1, 1));

        client.EpisodeHistory = baselineRows
            .Append(mismatchRow)
            .ToArray();

        var baselineStored = StoredEpisodes(sonarr, BaselineId);
        Dictionary<(int RatingKey, TautulliChildrenParent Parent), IReadOnlyList<TautulliChildMetadata>> children = [];

        // Plex lists every stored Sonarr episode under the same numbers, and nothing Sonarr lacks.
        AddChildren(children, BaselineShowKey, baselineStored);
        AddChildren(children, SecondBaselineShowKey, baselineStored);

        AddChildren(children,
            NumberingMismatchShowKey,
            StoredEpisodes(sonarr, NumberingMismatchId)
                .Append((1, 3))
                .ToArray());

        client.ChildrenMetadata = children;
    }

    private static TautulliEpisodeHistoryRecord HistoryRow(
        int rowId,
        DateTimeOffset date,
        int userId,
        int showKey,
        (int Season, int Episode) episode) =>
        new()
        {
            RowId = rowId,
            Date = date.ToUnixTimeSeconds(),
            Started = date.ToUnixTimeSeconds(),
            Stopped = date
                .AddMinutes(45)
                .ToUnixTimeSeconds(),
            UserId = userId,
            RatingKey = 900_000 + rowId,
            GrandparentRatingKey = showKey,
            ParentMediaIndex = episode.Season,
            MediaIndex = episode.Episode,
            MediaType = "episode",
        };

    private static (int Season, int Episode)[] StoredEpisodes(FakeSonarrClient sonarr, int seriesId) =>
        sonarr
            .Episodes[seriesId]
            .Where(e => e.EpisodeFileId is > 0)
            .Select(e => (e.SeasonNumber, e.EpisodeNumber))
            .ToArray();

    /// <summary>
    ///     Adds a Plex show's seasons and each season's episodes. Season keys are derived from the show key and episode
    ///     keys from the season key, so two shows never share a child key.
    /// </summary>
    private static void AddChildren(
        Dictionary<(int RatingKey, TautulliChildrenParent Parent), IReadOnlyList<TautulliChildMetadata>> children,
        int showKey,
        IReadOnlyList<(int Season, int Episode)> episodes)
    {
        var seasons = episodes
            .GroupBy(e => e.Season)
            .OrderBy(g => g.Key)
            .ToArray();

        children[(showKey, TautulliChildrenParent.Show)] = seasons
            .Select(g => new TautulliChildMetadata(showKey * 10 + g.Key, showKey, g.Key, null))
            .ToArray();

        foreach (var season in seasons)
        {
            var seasonKey = showKey * 10 + season.Key;

            children[(seasonKey, TautulliChildrenParent.Season)] = season
                .OrderBy(e => e.Episode)
                .Select(e => new TautulliChildMetadata(seasonKey * 10 + e.Episode, seasonKey, e.Episode, season.Key))
                .ToArray();
        }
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
