using Cleanarr.Application.Deletion;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     Design 06 PR 3 in the single-path layout: the season preview (section 9), Season rules in both previews, and the
///     D17 exclusion of series changed by deletions, which lives in the workflow so every caller gets it.
/// </summary>
public sealed class TvSeasonPreviewTests
{
    private static readonly DateTimeOffset Now = TvTestData.Now;

    private static readonly TvPolicySettings Policy = new()
    {
        FreeSpaceBufferBytes = 10_000,
    };

    // ---------------------------------------------------------------- D17 in the whole-series preview

    [Fact]
    public async Task SeriesPreview_ExcludesAPendingAttemptWhateverItsAge_AndAChangeAfterTheRunStart()
    {
        var stores = new TvMemoryStores();
        stores.DeletionAttempts.Add((Attempt(1, DeletionAuditOutcome.Pending, Now.AddYears(-2), null), null));
        // Started before the run, completed after it.
        stores.DeletionAttempts.Add((Attempt(2, DeletionAuditOutcome.Deleted, Now.AddMinutes(-5), Now.AddMinutes(5)), null));

        var preview = await Workflow(stores).RecommendAsync(Items(1, 2, 3), Policy);

        Assert.True(preview.IsAvailable);
        Assert.Equal([3], preview.Items.Select(i => i.SonarrId));
        Assert.Equal([2], preview.ExcludedChangedSonarrIds);
        Assert.Equal([1], preview.ExcludedPendingSonarrIds);
    }

    public static TheoryData<DeletionAuditOutcome, bool, int> NonExcludingAttempts() =>
        new()
        {
            // Completed before the run started: the run's Sonarr read already saw it.
            { DeletionAuditOutcome.Deleted, true, -1 },
            // A busy lock or any other refusal is written straight as final with nothing sent.
            { DeletionAuditOutcome.Refused, false, 5 },
            // An attempt whose only sent write was an unmonitor step (design 06 X4) changes no bytes.
            { DeletionAuditOutcome.Failed, false, 5 },
            { DeletionAuditOutcome.IdentityChanged, false, 5 },
        };

    [Theory]
    [MemberData(nameof(NonExcludingAttempts))]
    public async Task SeriesPreview_KeepsSeriesWhoseAttemptsSentNothingOrCompletedBeforeTheRun(
        DeletionAuditOutcome outcome,
        bool sent,
        int completedMinutesAfterRunStart)
    {
        var stores = new TvMemoryStores();

        stores.DeletionAttempts.Add((Attempt(1, outcome, Now.AddMinutes(-10), Now.AddMinutes(completedMinutesAfterRunStart)) with
            {
                DeleteRequestSent = sent,
            },
            null));

        var preview = await Workflow(stores).RecommendAsync(Items(1, 2), Policy);

        Assert.Equal([1, 2], preview.Items.Select(i => i.SonarrId));
        Assert.Empty(preview.ExcludedChangedSonarrIds);
        Assert.Empty(preview.ExcludedPendingSonarrIds);
    }

    [Fact]
    public async Task SeriesPreview_AReviewedPendingAttemptStopsExcludingAtTheNextRun()
    {
        var stores = new TvMemoryStores();
        stores.DeletionAttempts.Add((Attempt(1, DeletionAuditOutcome.Pending, Now.AddDays(-3), null), Now.AddDays(-1)));

        var preview = await Workflow(stores).RecommendAsync(Items(1), Policy);

        Assert.Equal([1], preview.Items.Select(i => i.SonarrId));
        Assert.Empty(preview.ExcludedPendingSonarrIds);
    }

    [Fact]
    public async Task SeriesPreview_CountsOnlyRankedSeries()
    {
        var stores = new TvMemoryStores();
        stores.DeletionAttempts.Add((Attempt(99, DeletionAuditOutcome.Pending, Now, null), null));

        var preview = await Workflow(stores).RecommendAsync(Items(1), Policy);

        Assert.Empty(preview.ExcludedPendingSonarrIds);
        Assert.Equal([1], preview.Items.Select(i => i.SonarrId));
    }

    [Fact]
    public async Task SeriesPreview_AnUnreadableAuditTrailWithholdsThePreview()
    {
        var stores = new TvMemoryStores
        {
            DeletionHistoryFailure = new TimeoutException("Synthetic."),
        };

        var preview = await Workflow(stores).RecommendAsync(Items(1), Policy);

        Assert.False(preview.IsAvailable);
        Assert.Equal(TvStorageRecommendationWorkflow.DeletionHistoryUnavailableReason, preview.UnavailableReason);
        Assert.Empty(preview.Items);
    }

    [Fact]
    public async Task RankingRun_RecordsThePreviewWithTheExclusionApplied()
    {
        // The run calls the workflow directly, as automation will; the exclusion is inherited, not added by a page.
        var stores = new TvMemoryStores
        {
            Policy = Policy,
        };

        stores.DeletionAttempts.Add((Attempt(1, DeletionAuditOutcome.Pending, Now.AddDays(-1), null), null));

        await new TvRankingWorkflow(stores,
                stores,
                new FixedGatherer(new([TvTestData.Input(1), TvTestData.Input(2)], [])),
                stores,
                new TvRankingProgressTracker(),
                new FrozenClock(Now),
                Workflow(stores),
                new SeerrRequesterDirectory(),
                StorageLayout.Empty)
            .RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.Equal(1, run.RecommendationItemCount);
        Assert.Equal(1_000, run.RecommendationTotalReclaimedBytes);
    }

    // ---------------------------------------------------------------- Season rules in the whole-series preview

    [Fact]
    public async Task SeriesPreview_ASeasonRuleExcludesItsWholeSeries()
    {
        var stores = new TvMemoryStores();
        stores.Protections.Add(SeasonRule(101, 4, Now.AddDays(-1)));

        var preview = await Workflow(stores).RecommendAsync(Items(1, 2), Policy);

        Assert.Equal([2], preview.Items.Select(i => i.SonarrId));
    }

    [Fact]
    public async Task BothPreviews_AreWithheldWhenASeasonRuleChangedAfterTheRun()
    {
        var stores = new TvMemoryStores();
        stores.Protections.Add(SeasonRule(101, 1, Now.AddSeconds(1)));

        var series = await Workflow(stores).RecommendAsync(Items(1, 2), Policy);
        var seasons = await Workflow(stores).RecommendSeasonsAsync([Season(2, 1, 5)], Items(1, 2), Policy);

        Assert.False(series.IsAvailable);
        Assert.Equal("TV protections changed; refresh TV ranking before previewing recommendations.", series.UnavailableReason);
        Assert.False(seasons.IsAvailable);
        Assert.Equal("TV protections changed; refresh TV ranking before previewing recommendations.", seasons.UnavailableReason);
    }

    // ---------------------------------------------------------------- the season preview

    [Fact]
    public async Task SeasonPreview_SelectsByScoreThenSonarrIdThenSeasonNumber_UntilTheDeficitIsMet()
    {
        var stores = new TvMemoryStores();

        IReadOnlyList<TvSeasonRankingItem> seasons =
        [
            Season(2, 2, 5, bytes: 4_000),
            Season(1, 3, 5, bytes: 4_000),
            Season(1, 1, 9, bytes: 4_000),
            Season(2, 1, 5, bytes: 4_000),
            Season(3, 1, 1, bytes: 4_000),
        ];

        var preview = await Workflow(stores).RecommendSeasonsAsync(seasons, Items(1, 2, 3), Policy);

        Assert.True(preview.IsAvailable);
        Assert.Equal([(1, 1), (1, 3), (2, 1)], preview.Items.Select(s => (s.SonarrId, s.SeasonNumber)));
        Assert.Equal(12_000, preview.TotalReclaimedBytes);
        Assert.True(preview.TargetSatisfied);
        Assert.Equal(0, preview.CurrentFreeBytes);
        Assert.Equal(10_000, preview.TargetFreeBytes);
    }

    [Fact]
    public async Task SeasonPreview_TwoCandidatesSharingAnEpisodeFileMakeItUnavailable()
    {
        var shared = Season(1, 2, 5) with
        {
            Files = [new(1_001, 1_000)],
        };

        var preview = await Workflow(new()).RecommendSeasonsAsync([Season(1, 1, 5), shared], Items(1), Policy);

        Assert.False(preview.IsAvailable);
        Assert.Equal(TvStorageRecommendationWorkflow.SeasonOwnershipInconsistentReason, preview.UnavailableReason);
        Assert.Empty(preview.Items);
    }

    [Fact]
    public async Task SeasonPreview_ASeasonRuleExcludesOnlyItsSeason_AndASeriesRuleExcludesEverySeason()
    {
        var stores = new TvMemoryStores();
        stores.Protections.Add(SeasonRule(101, 2, Now.AddDays(-1)));

        stores.Protections.Add(new()
        {
            Id = Guid.NewGuid(),
            Kind = TvProtectionKind.Series,
            ExternalId = 102,
            DisplayLabel = "Series 2",
            UpdatedUtc = Now.AddDays(-1),
        });

        var preview = await Workflow(stores)
            .RecommendSeasonsAsync([Season(1, 1, 5), Season(1, 2, 9), Season(1, 3, 5), Season(2, 1, 9)],
                Items(1, 2),
                Policy);

        Assert.Equal([(1, 1), (1, 3)], preview.Items.Select(s => (s.SonarrId, s.SeasonNumber)));
    }

    [Fact]
    public async Task SeasonPreview_ExcludesEverySeasonOfAChangedSeries()
    {
        var stores = new TvMemoryStores();
        stores.DeletionAttempts.Add((Attempt(1, DeletionAuditOutcome.Deleted, Now, Now.AddMinutes(1)), null));
        stores.DeletionAttempts.Add((Attempt(2, DeletionAuditOutcome.Pending, Now.AddDays(-9), null), null));

        var preview = await Workflow(stores)
            .RecommendSeasonsAsync([Season(1, 1, 9), Season(1, 2, 9), Season(2, 1, 9), Season(3, 1, 1)],
                Items(1, 2, 3),
                Policy);

        Assert.Equal([(3, 1)], preview.Items.Select(s => (s.SonarrId, s.SeasonNumber)));
        Assert.Equal([1], preview.ExcludedChangedSonarrIds);
        Assert.Equal([2], preview.ExcludedPendingSonarrIds);
    }

    [Fact]
    public async Task SeasonPreview_NeverSelectsASeasonWhoseSeriesRowIsNotShown()
    {
        var preview = await Workflow(new()).RecommendSeasonsAsync([Season(1, 1, 9), Season(2, 1, 1)], Items(2), Policy);

        Assert.Equal([(2, 1)], preview.Items.Select(s => (s.SonarrId, s.SeasonNumber)));
    }

    [Fact]
    public async Task SeasonPreview_LeavesOutSeasonsThatCannotBeRecommended()
    {
        var protectedSeason = Season(1, 2, 9) with
        {
            IsProtected = true,
        };

        var unscored = Season(1, 3, 9) with
        {
            TotalScore = null,
        };

        var preview = await Workflow(new())
            .RecommendSeasonsAsync([Season(1, 1, 1), protectedSeason, unscored], Items(1), Policy);

        Assert.Equal([(1, 1)], preview.Items.Select(s => (s.SonarrId, s.SeasonNumber)));
    }

    [Fact]
    public async Task SeasonPreview_WithNoSeasonRowsSaysSo()
    {
        var preview = await Workflow(new()).RecommendSeasonsAsync([], Items(1), Policy);

        Assert.False(preview.IsAvailable);
        Assert.Equal(TvStorageRecommendationWorkflow.NoSeasonRowsReason, preview.UnavailableReason);
    }

    [Fact]
    public async Task SeasonPreview_IsWithheldForAChangedPolicyStaleSourcesAMissingMeasurementOrAnUnreadableTrail()
    {
        var changedPolicy = await Workflow(new())
            .RecommendSeasonsAsync([Season(1, 1, 9)],
                Items(1),
                Policy with
                {
                    PolicyVersion = 2,
                });

        Assert.Equal("TV policy changed; refresh TV ranking before previewing recommendations.", changedPolicy.UnavailableReason);

        // The measurement is fresh at the later time, so only the ranking's sources are stale.
        var stale = await new TvStorageRecommendationWorkflow(new FixedMeasurement(Now.AddDays(8)),
                new TvMemoryStores(),
                new TvMemoryStores(),
                new FrozenClock(Now.AddDays(8)))
            .RecommendSeasonsAsync([Season(1, 1, 9)], Items(1), Policy);

        Assert.Equal("TV ranking source data is stale or future-dated; refresh TV ranking.", stale.UnavailableReason);

        var unmeasured = await new TvStorageRecommendationWorkflow(new NullTvStorageMeasurementProvider(),
                new TvMemoryStores(),
                new TvMemoryStores(),
                new FrozenClock(Now))
            .RecommendSeasonsAsync([Season(1, 1, 9)], Items(1), Policy);

        Assert.Equal("TV storage is not configured or is unavailable (Storage:TvPath).", unmeasured.UnavailableReason);

        var trail = await Workflow(new()
            {
                DeletionHistoryFailure = new InvalidOperationException("Synthetic."),
            })
            .RecommendSeasonsAsync([Season(1, 1, 9)], Items(1), Policy);

        Assert.Equal(TvStorageRecommendationWorkflow.DeletionHistoryUnavailableReason, trail.UnavailableReason);
    }

    [Fact]
    public async Task SeasonPreview_StaleWatchMattersOnlyWhileASeasonWatchRuleIsEnabled()
    {
        var items = Items(1)
            .Select(i => i with
            {
                WatchAsOfUtc = Now.AddDays(-30),
            })
            .ToArray();

        var withWatchRules = await Workflow(new()).RecommendSeasonsAsync([Season(1, 1, 9)], items, Policy);
        Assert.Equal("TV ranking source data is stale or future-dated; refresh TV ranking.", withWatchRules.UnavailableReason);

        var noWatchRules = Policy with
        {
            Season = new()
            {
                RuleSettings = TvSeasonPolicySettings
                    .DefaultRuleSettings(true)
                    .Select(r => r.RuleId is SeasonRuleIds.EpisodePlays or SeasonRuleIds.DistinctViewers or SeasonRuleIds.WatchRecency
                        ? r with
                        {
                            IsEnabled = false,
                        }
                        : r)
                    .ToArray(),
            },
        };

        var preview = await Workflow(new()).RecommendSeasonsAsync([Season(1, 1, 9)], items, noWatchRules);
        Assert.True(preview.IsAvailable);
    }

    [Fact]
    public async Task Overview_ReturnsBothPreviewsAsAlternatives_NeverSummed()
    {
        var stores = new TvMemoryStores
        {
            Policy = Policy,
        };

        var run = new RankingRunRecord
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now,
            CompletedUtc = Now,
            Status = RankingRunStatus.Completed,
            PolicyVersion = 1,
            Failures = [],
        };

        stores.Runs.Add(run);
        stores.Snapshots[run.RunId] = Items(1, 2);
        stores.Seasons[run.RunId] = [Season(1, 1, 9, bytes: 500), Season(2, 1, 1, bytes: 400)];

        var overview = await new TvRankingQueryService(stores,
                stores,
                Workflow(stores),
                new NoScheduler(),
                new FakeSeerrRequestHistoryProvider(),
                new SeerrRequesterDirectory())
            .GetOverviewAsync();

        Assert.True(overview.Recommendations.IsAvailable);
        Assert.Equal(2_000, overview.Recommendations.TotalReclaimedBytes);
        Assert.True(overview.SeasonRecommendations.IsAvailable);
        Assert.Equal(900, overview.SeasonRecommendations.TotalReclaimedBytes);
        Assert.Equal([1, 2], overview.SeasonRecommendations.Items.Select(s => s.SonarrId));

        // Excluding a series in the page session removes its seasons from the season preview too.
        var reloaded = await new TvRankingQueryService(stores,
                stores,
                Workflow(stores),
                new NoScheduler(),
                new FakeSeerrRequestHistoryProvider(),
                new SeerrRequesterDirectory())
            .GetOverviewAsync(new HashSet<int> { 1 });

        Assert.Equal([2], reloaded.SeasonRecommendations.Items.Select(s => s.SonarrId));
    }

    private static TvStorageRecommendationWorkflow Workflow(TvMemoryStores stores) =>
        new(new FixedMeasurement(), stores, stores, new FrozenClock(Now));

    private static TvRankingItem[] Items(params int[] ids) =>
        ids
            .Select(TvTestData.Item)
            .ToArray();

    /// <summary>A recommendable season of series <paramref name="sonarrId" /> (TVDb 100 + ID) owning one file.</summary>
    private static TvSeasonRankingItem Season(int sonarrId, int seasonNumber, double score, long bytes = 1_000) =>
        new()
        {
            SonarrId = sonarrId,
            SeriesTvdbId = 100 + sonarrId,
            SeasonNumber = seasonNumber,
            StoredFileCount = 1,
            StoredEpisodeCount = 1,
            StoredBytes = bytes,
            PolicyVersion = 1,
            EvaluatedUtc = Now,
            IsEligible = true,
            TotalScore = score,
            Files = [new(sonarrId * 1_000 + seasonNumber, bytes)],
            Episodes = [new(sonarrId * 1_000 + seasonNumber, sonarrId * 1_000 + seasonNumber)],
        };

    private static TvProtectionRule SeasonRule(int tvdbId, int seasonNumber, DateTimeOffset updated) =>
        new()
        {
            Id = Guid.NewGuid(),
            Kind = TvProtectionKind.Season,
            ExternalId = tvdbId,
            SeasonNumber = seasonNumber,
            DisplayLabel = "Season rule",
            CreatedUtc = updated,
            UpdatedUtc = updated,
        };

    private static DeletionAuditEntry Attempt(
        int sonarrId,
        DeletionAuditOutcome outcome,
        DateTimeOffset attempted,
        DateTimeOffset? completed) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Series,
            ManagerId = sonarrId,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = attempted,
            CompletedUtc = completed,
            Outcome = outcome,
            DeleteRequestSent = true,
        };

    private sealed class FixedMeasurement(DateTimeOffset? asOf = null) : ITvStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<StorageMeasurement?>(new()
            {
                FreeBytes = 0,
                TotalBytes = 100_000,
                AsOfUtc = asOf ?? Now,
            });
    }

    private sealed class FixedGatherer(TvGatheringResult result) : ITvRankingInputGatherer
    {
        public Task<TvGatheringResult> GatherAsync(
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class NoScheduler : IRankingScheduler
    {
        public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
