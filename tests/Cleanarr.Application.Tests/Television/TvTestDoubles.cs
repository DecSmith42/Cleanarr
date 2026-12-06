using Cleanarr.Domain.Storage;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;
using Cleanarr.Tmdb;

namespace Cleanarr.Application.Tests.Television;

internal static class TvTestData
{
    public static readonly DateTimeOffset Now = new(2026, 9, 19, 12, 0, 0, TimeSpan.Zero);

    public static SeriesScoringInput Input(int id = 1) =>
        new()
        {
            Identity = new(id, 100 + id, 200 + id, $"tt{1000 + id}"),
            Title = $"Synthetic series {id}",
            Lifecycle = SeriesLifecycle.Ended,
            SeriesAddedUtc = Now.AddYears(-2),
            Episodes = [new(1, 1, 1, Now.AddYears(-1), 10)],
            Files = [new(10, 1000, Now.AddYears(-1))],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = Now,
            MetadataComplete = true,
            MetadataAsOfUtc = Now,
            AudienceRating = 3,
            AudienceVotes = 500,
            Watch = new(0, 0, null, Now.AddDays(-365), Now),
        };

    /// <summary>A domain TV policy with season candidates on and every other value at its default.</summary>
    public static SeriesPolicy SeasonsOn => new()
    {
        Season = new()
        {
            EnableSeasonCandidates = true,
        },
    };

    /// <summary>The (season, episode) pairs of <see cref="SeasonInput" />, every one with a file.</summary>
    public static (int Season, int Episode)[] SeasonEpisodes => [(1, 1), (1, 2), (2, 1), (2, 2)];

    /// <summary>
    ///     A series that can have season candidates: two seasons of two episodes, one owned file each (1000 bytes in
    ///     season 1, 2000 in season 2), all aired and imported a year ago.
    /// </summary>
    public static SeriesScoringInput SeasonInput(int id = 1, string? seriesType = "standard") =>
        Input(id) with
        {
            SeriesType = seriesType,
            Episodes =
            [
                new(1, 1, 1, Now.AddYears(-1), 10),
                new(2, 1, 2, Now.AddYears(-1), 11),
                new(3, 2, 1, Now.AddYears(-1), 12),
                new(4, 2, 2, Now.AddYears(-1), 13),
            ],
            Files =
            [
                new(10, 1000, Now.AddYears(-1), 1),
                new(11, 1000, Now.AddYears(-1), 1),
                new(12, 2000, Now.AddYears(-1), 2),
                new(13, 2000, Now.AddYears(-1), 2),
            ],
        };

    /// <summary>A history row with Plex season and episode numbers.</summary>
    public static TautulliEpisodeHistoryRecord SeasonRow(
        long id,
        int? season,
        int? episode,
        int key = 50,
        int user = 1,
        int daysAgo = 1) =>
        Row(id, key, user, daysAgo, season: season, episode: episode);

    public static TvRankingItem Item(int id = 1) =>
        TvMapping.ToItem(new SeriesEvaluator().Evaluate(Input(id), new(), [], Now));

    public static TautulliEpisodeHistoryRecord Row(
        long id,
        int key = 50,
        int user = 1,
        int daysAgo = 1,
        string? guid = null,
        string? grandparentTitle = null,
        int? season = null,
        int? episode = null) =>
        new()
        {
            ParentMediaIndex = season,
            MediaIndex = episode,
            RowId = id,
            GrandparentRatingKey = key,
            UserId = user,
            RatingKey = 999,
            MediaType = "episode",
            Date = Now
                .AddDays(-daysAgo)
                .ToUnixTimeSeconds(),
            Guid = guid,
            GrandparentTitle = grandparentTitle,
        };

    public static TautulliShowMetadata Show(int key = 50, int tmdbId = 201) =>
        new()
        {
            RatingKey = key,
            MediaType = "show",
            Guids = [$"tmdb://{tmdbId}"],
        };
}

internal sealed class TvMemoryStores : ITvPolicyStore,
    ITvProtectionStore,
    ITvRankingStore,
    ITvMetadataCache,
    ITvIdentityMappingCache,
    IDeletionAuditHistory
{
    /// <summary>The deletion audit entries the D17 exclusion reads, with their review times when reviewed.</summary>
    public List<(DeletionAuditEntry Entry, DateTimeOffset? ReviewedUtc)> DeletionAttempts { get; } = [];

    /// <summary>When set, every deletion-history read throws it.</summary>
    public Exception? DeletionHistoryFailure { get; set; }

    /// <summary>The <c>since</c> and kinds of every deletion-history read.</summary>
    public List<(DateTimeOffset Since, IReadOnlySet<DeletionMediaKind> Kinds)> DeletionHistoryReads { get; } = [];

    public Task<IReadOnlyList<DeletionAuditEntry>> GetRecentAsync(
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DeletionAuditEntry>>(DeletionAttempts
            .Select(a => a.Entry)
            .Take(limit)
            .ToList());

    public Task<IReadOnlyList<DeletionAuditEntry>> GetLatestSeasonAttemptsAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DeletionAuditEntry>>(DeletionAttempts
            .Select((attempt, index) => (attempt.Entry, index))
            .Where(pair => pair.Entry.MediaKind == DeletionMediaKind.Season)
            .GroupBy(pair => (pair.Entry.ManagerId, pair.Entry.SeasonNumber))
            .Select(group => group
                .OrderByDescending(pair => pair.Entry.AttemptedUtc)
                .ThenByDescending(pair => pair.index)
                .First()
                .Entry)
            .ToList());

    public Task<DeletionChangedTargets> GetSentSinceAsync(
        DateTimeOffset since,
        IReadOnlySet<DeletionMediaKind> kinds,
        CancellationToken cancellationToken = default)
    {
        DeletionHistoryReads.Add((since, kinds));

        if (DeletionHistoryFailure is not null)
            return Task.FromException<DeletionChangedTargets>(DeletionHistoryFailure);

        return Task.FromResult(DeletionChanges.Classify(DeletionAttempts
                .Where(a => kinds.Contains(a.Entry.MediaKind))
                .Select(a => new DeletionAttemptChange(a.Entry.ManagerId,
                    a.Entry.Outcome,
                    a.Entry.DeleteRequestSent,
                    a.Entry.CompletedUtc,
                    a.ReviewedUtc)),
            since));
    }

    public TvPolicySettings Policy { get; set; } = new();

    public List<TvProtectionRule> Protections { get; } = [];

    public List<RankingRunRecord> Runs { get; } = [];

    public Dictionary<Guid, IReadOnlyList<TvRankingItem>> Snapshots { get; } = [];

    public Dictionary<Guid, IReadOnlyDictionary<int, StorageAllocation>> Allocations { get; } = [];

    /// <summary>The season rows each completed run was saved with, in the order the workflow passed them.</summary>
    public Dictionary<Guid, IReadOnlyList<TvSeasonRankingItem>> Seasons { get; } = [];

    public Dictionary<int, CachedTvMetadata> Metadata { get; } = [];

    public Dictionary<(string, string), TvIdentityMapping> Mappings { get; } = [];

    public Task<TvIdentityMapping?> GetAsync(
        string sourceInstance,
        string sourceKey,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Mappings.GetValueOrDefault((sourceInstance, sourceKey)));

    public Task SaveAsync(TvIdentityMapping mapping, CancellationToken cancellationToken = default)
    {
        Mappings[(mapping.SourceInstance, mapping.SourceKey)] = mapping;

        return Task.CompletedTask;
    }

    public Task<CachedTvMetadata?> GetAsync(int tmdbId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Metadata.GetValueOrDefault(tmdbId));

    public Task SaveAsync(CachedTvMetadata metadata, CancellationToken cancellationToken = default)
    {
        Metadata[metadata.TmdbId] = metadata;

        return Task.CompletedTask;
    }

    public Task<TvPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Policy);

    public Task<TvPolicySettings> SaveNewVersionAsync(
        TvPolicySettings policy,
        CancellationToken cancellationToken = default)
    {
        Policy = policy with
        {
            PolicyVersion = Policy.PolicyVersion + 1,
        };

        return Task.FromResult(Policy);
    }

    public Task<IReadOnlyList<TvProtectionRule>> GetActiveAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TvProtectionRule>>(Protections
            .Where(p => p.IsActive)
            .ToArray());

    public Task<TvProtectionRule> SaveAsync(TvProtectionRule rule, CancellationToken cancellationToken = default)
    {
        var saved = rule with
        {
            Id = rule.Id == Guid.Empty
                ? Guid.NewGuid()
                : rule.Id,
        };

        Protections.RemoveAll(r => r.Id == saved.Id);
        Protections.Add(saved);

        return Task.FromResult(saved);
    }

    public Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        Protections.RemoveAll(r => r.Id == id);

        return Task.CompletedTask;
    }

    public Task StartRunAsync(RankingRunRecord run, CancellationToken cancellationToken = default)
    {
        Runs.Add(run);

        return Task.CompletedTask;
    }

    public Task CompleteRunAsync(
        RankingRunRecord run,
        IReadOnlyList<TvRankingItem> snapshots,
        IReadOnlyDictionary<int, StorageAllocation>? allocations,
        IReadOnlyList<TvSeasonRankingItem> seasons,
        CancellationToken cancellationToken = default)
    {
        Runs[Runs.FindIndex(r => r.RunId == run.RunId)] = run;
        Snapshots[run.RunId] = snapshots;

        if (allocations is not null)
            Allocations[run.RunId] = allocations;

        if (seasons.Count != 0)
            Seasons[run.RunId] = seasons;

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TvSeasonRankingItem>> GetSeasonSnapshotsAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Seasons.TryGetValue(runId, out var seasons)
            ? seasons
            : []);

    public Task<TvSeasonRankingItem?> GetSeasonSnapshotAsync(
        Guid runId,
        int sonarrId,
        int seasonNumber,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Seasons.TryGetValue(runId, out var seasons)
            ? seasons.SingleOrDefault(s => s.SonarrId == sonarrId && s.SeasonNumber == seasonNumber)
            : null);

    public Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Allocations.TryGetValue(runId, out var allocations)
            ? allocations
            : new Dictionary<int, StorageAllocation>());

    public Task FailRunAsync(RankingRunRecord run, CancellationToken cancellationToken = default)
    {
        Runs[Runs.FindIndex(r => r.RunId == run.RunId)] = run;

        return Task.CompletedTask;
    }

    public Task<RankingRunRecord?> GetLatestRunAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Runs.LastOrDefault());

    public Task<RankingRunRecord?> GetLatestCompletedRunAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Runs.LastOrDefault(r => r.Status == RankingRunStatus.Completed));

    public Task<IReadOnlyList<TvRankingItem>> GetSnapshotsAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Snapshots[runId]);

    public Task<TvRankingItem?> GetSnapshotAsync(
        Guid runId,
        int sonarrId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Snapshots.TryGetValue(runId, out var items)
            ? items.SingleOrDefault(item => item.SonarrId == sonarrId)
            : null);
}

internal sealed class TvTautulliClient : ITautulliClient
{
    public IReadOnlyList<TautulliEpisodeHistoryRecord> Rows { get; set; } = [];

    public Dictionary<int, TautulliShowMetadata> Shows { get; } = [];

    public Exception? Failure { get; set; }

    public int MetadataCalls { get; private set; }

    /// <summary>Children of a show (its seasons) or of a season (its episodes), keyed by the parent rating key.</summary>
    public Dictionary<(int RatingKey, TautulliChildrenParent Parent), IReadOnlyList<TautulliChildMetadata>> Children
    {
        get;
    } = [];

    /// <summary>When set, every children-metadata call fails with it.</summary>
    public Exception? ChildrenFailure { get; set; }

    public int ChildrenCalls { get; private set; }

    /// <summary>
    ///     Adds a Plex show whose seasons and episodes are the given (season, episode) pairs, with synthetic rating keys
    ///     derived from the show key.
    /// </summary>
    public void AddShowChildren(int showKey, params (int Season, int Episode)[] episodes)
    {
        List<TautulliChildMetadata> seasons = [];

        foreach (var season in episodes
                     .Select(e => e.Season)
                     .Distinct()
                     .Order())
        {
            var seasonKey = showKey * 1000 + season + 1;
            seasons.Add(new(seasonKey, showKey, season, null));

            Children[(seasonKey, TautulliChildrenParent.Season)] = episodes
                .Where(e => e.Season == season)
                .Select(e => new TautulliChildMetadata(seasonKey * 1000 + e.Episode, seasonKey, e.Episode, season))
                .ToArray();
        }

        Children[(showKey, TautulliChildrenParent.Show)] = seasons;
    }

    /// <summary>The current sessions <see cref="GetActivityAsync" /> returns.</summary>
    public IReadOnlyList<TautulliActivitySession> Activity { get; set; } = [];

    /// <summary>When set, every activity read fails with it.</summary>
    public Exception? ActivityFailure { get; set; }

    /// <summary>How many times activity was read, and the history-read count when it last was.</summary>
    public int ActivityCalls { get; private set; }

    public int HistoryCallsBeforeLastActivity { get; private set; }

    public Task<IReadOnlyList<TautulliActivitySession>> GetActivityAsync(CancellationToken cancellationToken = default)
    {
        ActivityCalls++;
        HistoryCallsBeforeLastActivity = HistoryCalls;

        return ActivityFailure is null
            ? Task.FromResult(Activity)
            : Task.FromException<IReadOnlyList<TautulliActivitySession>>(ActivityFailure);
    }

    /// <summary>How many times episode history was read, and the start of the last read. Rows are not filtered.</summary>
    public int HistoryCalls { get; private set; }

    public DateTimeOffset? LastHistorySince { get; private set; }

    public Task<IReadOnlyList<TautulliEpisodeHistoryRecord>> GetEpisodeHistoryAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        HistoryCalls++;
        LastHistorySince = since;

        return Failure is null
            ? Task.FromResult(Rows)
            : Task.FromException<IReadOnlyList<TautulliEpisodeHistoryRecord>>(Failure);
    }

    public Task<IReadOnlyList<TautulliUser>> GetUsersAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TautulliChildMetadata>> GetChildrenMetadataAsync(
        int ratingKey,
        TautulliChildrenParent parent,
        CancellationToken cancellationToken = default)
    {
        ChildrenCalls++;

        if (ChildrenFailure is not null)
            return Task.FromException<IReadOnlyList<TautulliChildMetadata>>(ChildrenFailure);

        return Children.TryGetValue((ratingKey, parent), out var children)
            ? Task.FromResult(children)
            : Task.FromException<IReadOnlyList<TautulliChildMetadata>>(
                new InvalidDataException("Synthetic children metadata is unavailable."));
    }

    public Task<TautulliShowMetadata> GetShowMetadataAsync(int ratingKey, CancellationToken cancellationToken = default)
    {
        MetadataCalls++;

        return Shows.TryGetValue(ratingKey, out var show)
            ? Task.FromResult(show)
            : Task.FromException<TautulliShowMetadata>(
                new HttpRequestException("Synthetic show metadata is unavailable."));
    }

    public Task<TautulliInfo> GetTautulliInfoAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TautulliHistoryRecord>> GetMovieHistoryAsync(
        DateOnly after,
        DateOnly before,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("TV must never fetch movie history.");

    public Task<TautulliMovieMetadata> GetMovieMetadataAsync(
        int ratingKey,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("TV must never fetch movie metadata.");
}

internal sealed class TvSonarrClient : ISonarrClient
{
    public IReadOnlyList<SonarrSeries> Series { get; set; } = [];

    public IReadOnlyList<SonarrEpisode> Episodes { get; set; } = [];

    public IReadOnlyList<SonarrEpisodeFile> Files { get; set; } = [];

    public Exception? Failure { get; set; }

    public int? DeletedSeriesId { get; private set; }

    public int GetSeriesCalls { get; private set; }

    public Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default)
    {
        GetSeriesCalls++;

        return Failure is null
            ? Task.FromResult(Series)
            : Task.FromException<IReadOnlyList<SonarrSeries>>(Failure);
    }

    public Task<IReadOnlyList<SonarrEpisode>> GetEpisodesAsync(
        int seriesId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Episodes);

    public Task<IReadOnlyList<SonarrEpisodeFile>> GetEpisodeFilesAsync(
        int seriesId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Files);

    /// <summary>The settings a read returns, or null to refuse the read as unused by the test.</summary>
    public SonarrMediaManagementSettings? MediaManagementSettings { get; set; }

    /// <summary>When set, every media-management settings read throws it.</summary>
    public Exception? MediaManagementException { get; set; }

    /// <summary>When true, every media-management settings read waits until it is canceled.</summary>
    public bool MediaManagementStalls { get; set; }

    public async Task<SonarrMediaManagementSettings> GetMediaManagementSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        if (MediaManagementStalls)
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        return await ReadMediaManagementSettingsAsync(cancellationToken);
    }

    private Task<SonarrMediaManagementSettings> ReadMediaManagementSettingsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (MediaManagementException is { } exception)
            return Task.FromException<SonarrMediaManagementSettings>(exception);

        return MediaManagementSettings is { } settings
            ? Task.FromResult(settings)
            : throw new NotSupportedException("Media-management settings are not used by this test.");
    }

    public Task<IReadOnlyList<SonarrQueueItem>> GetQueueForSeriesAsync(
        int seriesId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The download queue is not used by this fake yet.");

    public Task DeleteSeriesAsync(int seriesId, CancellationToken cancellationToken = default)
    {
        DeletedSeriesId = seriesId;

        return Task.CompletedTask;
    }

    // Nothing in the whole-series path writes episode files or monitoring; a call here would be a regression.
    public Task<SonarrEpisodeFileDeleteResult> DeleteEpisodeFileAsync(
        int episodeFileId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Whole-series deletion must never delete episode files one by one.");

    public Task SetEpisodesMonitoredAsync(
        IReadOnlyList<int> episodeIds,
        bool monitored,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Whole-series deletion must never change episode monitoring.");

    public Task<SonarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class TvTmdbClient : ITmdbClient
{
    public TmdbTvDetails Details { get; set; } = new()
    {
        Id = 201,
        VoteAverage = 4,
        VoteCount = 100,
        CreatedBy =
        [
            new()
            {
                Id = 5,
                Name = "Creator",
            },
        ],
        ProductionCompanies =
        [
            new()
            {
                Id = 8,
                Name = "Company",
            },
        ],
    };

    public TmdbTvExternalIds ExternalIds { get; set; } = new()
    {
        Id = 201,
        TvdbId = 101,
        ImdbId = "tt1001",
    };

    public TmdbTvAggregateCredits Credits { get; set; } = new()
    {
        Id = 201,
        Cast =
        [
            new()
            {
                Id = 6,
                Name = "Actor",
            },
        ],
        Crew =
        [
            new()
            {
                Id = 7,
                Name = "Writer",
                Department = "Writing",
                Jobs =
                [
                    new()
                    {
                        Job = "Story",
                    },
                ],
            },
        ],
    };

    public IReadOnlyList<TmdbTvSearchItem> Results { get; set; } =
    [
        new()
        {
            Id = 201,
        },
    ];

    public int DetailsCalls { get; private set; }

    public Task<TmdbTvDetails> GetTvDetailsAsync(int tvId, CancellationToken cancellationToken = default)
    {
        DetailsCalls++;

        return Task.FromResult(Details);
    }

    public Task<TmdbTvExternalIds> GetTvExternalIdsAsync(int tvId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ExternalIds);

    public Task<TmdbTvAggregateCredits> GetTvAggregateCreditsAsync(
        int tvId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Credits);

    /// <summary>When set, every TV lookup by TVDb ID fails with it.</summary>
    public Exception? Failure { get; set; }

    public Task<IReadOnlyList<TmdbTvSearchItem>> FindTvByTvdbIdAsync(
        int tvdbId,
        CancellationToken cancellationToken = default) =>
        Failure is null
            ? Task.FromResult(Results)
            : Task.FromException<IReadOnlyList<TmdbTvSearchItem>>(Failure);

    public Task<TmdbMovieSearchResult> SearchMoviesAsync(
        string query,
        int page = 1,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<TmdbMovieDetails> GetMovieDetailsAsync(int movieId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<TmdbMovieCredits> GetMovieCreditsAsync(int movieId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<TmdbProductionCompany> GetProductionCompanyAsync(
        int companyId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
