using Cleanarr.Application.Requests;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Storage;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Television;

public sealed class TvWorkflowTests
{
    [Fact]
    public async Task RealPipelineGathersEvaluatesPersistsAndPreviewsOneWholeSeries()
    {
        var stores = new TvMemoryStores
        {
            Policy = new()
            {
                FreeSpaceBufferBytes = 100,
            },
        };

        var sonarr = new TvSonarrClient
        {
            Series =
            [
                new()
                {
                    Id = 1,
                    TvdbId = 101,
                    ImdbId = " ",
                    Title = "Synthetic",
                    Status = "ended",
                    Added = TvTestData.Now.AddYears(-2),
                },
            ],
            Episodes =
            [
                new()
                {
                    Id = 1,
                    SeriesId = 1,
                    EpisodeNumber = 1,
                    SeasonNumber = 1,
                    AirDateUtc = TvTestData.Now.AddYears(-1),
                    EpisodeFileId = 10,
                    HasFile = true,
                },
            ],
            Files =
            [
                new()
                {
                    Id = 10,
                    SeriesId = 1,
                    Size = 1000,
                    DateAdded = TvTestData.Now.AddYears(-1),
                },
            ],
        };

        var progress = new TvRankingProgressTracker();
        var clock = new FrozenClock(TvTestData.Now);
        var storage = new TvStorageRecommendationWorkflow(new Measurement(), stores, stores, clock);

        var tautulli = new TvTautulliClient
        {
            Rows = [TvTestData.Row(1)],
        };

        tautulli.Shows[50] = new()
        {
            RatingKey = 50,
            MediaType = "show",
            Guids = ["imdb://tt1001"],
        };

        var gatherer = new TvRankingInputGatherer(new SonarrInventoryProvider(sonarr),
            new TvMetadataProvider(new TvTmdbClient(), stores),
            new TvWatchAggregator(tautulli,
                stores,
                Options.Create(new TautulliOptions()),
                Options.Create(new SonarrOptions())),
            progress,
            new(),
            new FakeSeerrRequestHistoryProvider());

        var workflow = new TvRankingWorkflow(stores,
            stores,
            gatherer,
            stores,
            progress,
            clock,
            storage,
            new SeerrRequesterDirectory());
        await workflow.RunAsync();
        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.Equal(1, run.RecommendationItemCount);
        var snapshot = Assert.Single(stores.Snapshots[run.RunId]);
        Assert.True(snapshot.CanRecommend);
        Assert.Equal("tt1001", snapshot.ImdbId);
        Assert.Equal(1, snapshot.EpisodePlays);
        Assert.Equal(6, snapshot.Contributions.Count);
        Assert.Null(progress.Current);
        Assert.Contains(snapshot.Credits, c => c.Role == TvCreditRole.Creator);
    }

    [Fact]
    public async Task ContainerStoragePathOutsideEveryMountWithholdsThePreviewWithoutARunFailure()
    {
        var stores = new TvMemoryStores();
        var clock = new FrozenClock(TvTestData.Now);

        var storage = new TvStorageRecommendationWorkflow(
            new FileSystemTvStorageMeasurementProvider("/media", new ContainerRootOnlyVolumeSource(), clock),
            stores,
            stores,
            clock);

        var workflow = new TvRankingWorkflow(stores,
            stores,
            new Gatherer(),
            stores,
            new TvRankingProgressTracker(),
            clock,
            storage,
            new SeerrRequesterDirectory());

        await workflow.RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.Empty(run.Failures);
        Assert.Null(run.RecommendationItemCount);
        Assert.Null(run.RecommendationTotalReclaimedBytes);

        var preview = await storage.RecommendAsync([TvTestData.Item()], new());
        Assert.False(preview.IsAvailable);
        Assert.Equal("TV storage measurement is unavailable.", preview.UnavailableReason);
    }

    [Fact]
    public async Task FailedAndCancelledAttemptsRetainPreviousCompletedSnapshotAndClearProgress()
    {
        var stores = new TvMemoryStores();
        var progress = new TvRankingProgressTracker();
        var gatherer = new Gatherer();
        var workflow = Workflow(stores, gatherer, progress);
        await workflow.RunAsync();
        var first = stores.Runs[0].RunId;
        gatherer.Failure = new HttpRequestException("credential-uri");
        await Assert.ThrowsAsync<HttpRequestException>(() => workflow.RunAsync());
        Assert.Equal(first, (await stores.GetLatestCompletedRunAsync())?.RunId);
        Assert.Equal(RankingRunStatus.Failed, stores.Runs[1].Status);

        Assert.DoesNotContain("credential-uri",
            stores
                .Runs[1]
                .Failures[0].ErrorMessage);

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        gatherer.Failure = new OperationCanceledException(cancellation.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workflow.RunAsync(cancellation.Token));
        Assert.Equal(RankingRunStatus.Failed, stores.Runs[2].Status);
        Assert.Single(stores.Snapshots);
        Assert.Null(progress.Current);
    }

    [Fact]
    public async Task UnexpectedFailureIsRecordedAndPropagatedWithoutPublishingSnapshots()
    {
        var stores = new TvMemoryStores();
        var progress = new TvRankingProgressTracker();
        var failure = new NullReferenceException("Unexpected implementation failure.");

        var workflow = Workflow(stores,
            new()
            {
                Failure = failure,
            },
            progress);

        Assert.Same(failure, await Assert.ThrowsAsync<NullReferenceException>(() => workflow.RunAsync()));

        Assert.Equal(RankingRunStatus.Failed,
            Assert.Single(stores.Runs)
                .Status);

        Assert.Empty(stores.Snapshots);
        Assert.Null(progress.Current);
    }

    [Fact]
    public async Task PerSeriesIncompleteInputsPersistExplicitScoringReasonsWithoutHidingSuccessfulSeries()
    {
        var stores = new TvMemoryStores();

        var gatherer = new Gatherer
        {
            Result = new([
                    TvTestData.Input(),
                    TvTestData.Input(2) with
                    {
                        Watch = null,
                    },
                ],
                [
                    new()
                    {
                        Source = "Tautulli",
                        ErrorMessage = "Incomplete show ancestry",
                        OccurredUtc = TvTestData.Now,
                    },
                ]),
        };

        await Workflow(stores, gatherer, new())
            .RunAsync();

        var run = stores.Runs.Single();
        Assert.Single(run.Failures);
        var snapshots = stores.Snapshots[run.RunId];

        Assert.True(snapshots.Single(s => s.SonarrId == 1)
            .CanRecommend);

        var incomplete = snapshots.Single(s => s.SonarrId == 2);
        Assert.Null(incomplete.TotalScore);
        Assert.Equal(3, incomplete.ScoringFindings.Count);
    }

    [Fact]
    public async Task IncompleteInventoryRemainsDistinguishableFromKnownZeroInSnapshots()
    {
        var stores = new TvMemoryStores();

        var gatherer = new Gatherer
        {
            Result = new([
                    TvTestData.Input() with
                    {
                        InventoryComplete = false,
                        Files = [],
                        Episodes = [],
                    },
                ],
                []),
        };

        await Workflow(stores, gatherer, new())
            .RunAsync();

        var snapshot = Assert.Single(stores.Snapshots.Single()
            .Value);

        Assert.False(snapshot.InventoryComplete);
        Assert.False(snapshot.CanRecommend);
        Assert.Contains(snapshot.EligibilityFindings, f => f.Code == "inventory-incomplete");
    }

    [Fact]
    public async Task EmptyCompletedRunSupersedesPriorSnapshotAndQuerySeparatesLatestAttempt()
    {
        var stores = new TvMemoryStores();
        var gatherer = new Gatherer();
        var workflow = Workflow(stores, gatherer, new());
        await workflow.RunAsync();
        gatherer.Result = new([], []);
        await workflow.RunAsync();
        var emptyId = stores.Runs[1].RunId;
        gatherer.Failure = new InvalidOperationException();
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.RunAsync());
        var query = new TvRankingQueryService(stores,
            stores,
            Storage(stores),
            new Scheduler(),
            new FakeSeerrRequestHistoryProvider(),
            new SeerrRequesterDirectory());
        var overview = await query.GetOverviewAsync();
        Assert.Equal(RankingRunStatus.Failed, overview.LatestRun!.Status);
        Assert.Equal(emptyId, overview.SnapshotRun!.RunId);
        Assert.Empty(overview.Snapshots);
    }

    [Fact]
    public async Task OverviewCarriesRequesterOfCompletedRunUntilTheDirectoryIsLost()
    {
        var stores = new TvMemoryStores();
        var directory = new SeerrRequesterDirectory();

        var gatherer = new Gatherer
        {
            Result = new([
                    TvTestData.Input(1) with
                    {
                        Requests = new(2, TvTestData.Now.AddDays(-5), TvTestData.Now),
                    },
                    TvTestData.Input(2),
                ],
                [])
            {
                Requesters = new Dictionary<int, SeerrRequester>
                {
                    [1] = new(7, "Synthetic Requester A"),
                },
            },
        };

        await Workflow(stores, gatherer, new(), directory).RunAsync();

        var overview = await new TvRankingQueryService(stores,
                stores,
                Storage(stores),
                new Scheduler(),
                FakeSeerrRequestHistoryProvider.Healthy(),
                directory)
            .GetOverviewAsync();

        Assert.True(overview.ShowSeerrRequests);
        var entry = Assert.Single(overview.Requesters);
        Assert.Equal(1, entry.Key);
        Assert.Equal("Synthetic Requester A", entry.Value.RequesterDisplayName);
        Assert.Equal(2, entry.Value.RequestCount);

        // A restart loses the in-memory directory; the persisted count and date remain, the name does not.
        var afterRestart = await new TvRankingQueryService(stores,
                stores,
                Storage(stores),
                new Scheduler(),
                FakeSeerrRequestHistoryProvider.Healthy(),
                new SeerrRequesterDirectory())
            .GetOverviewAsync();

        Assert.Empty(afterRestart.Requesters);
        Assert.Equal(2, afterRestart.Snapshots.Single(item => item.SonarrId == 1).SeerrRequestCount);
    }

    [Fact]
    public async Task OverviewHidesRequestBlockWhenSeerrUnconfiguredAndNeverRead()
    {
        var stores = new TvMemoryStores();
        await Workflow(stores, new(), new()).RunAsync();

        var overview = await new TvRankingQueryService(stores,
                stores,
                Storage(stores),
                new Scheduler(),
                new FakeSeerrRequestHistoryProvider(),
                new SeerrRequesterDirectory())
            .GetOverviewAsync();

        Assert.False(overview.ShowSeerrRequests);
    }

    [Fact]
    public async Task OverviewExcludingDeletedSeriesRecalculatesRecommendationsWithoutThem()
    {
        // A buffer above both series' combined size selects every candidate, so the excluded one would be ranked.
        var stores = new TvMemoryStores
        {
            Policy = new()
            {
                FreeSpaceBufferBytes = 10_000,
            },
        };

        var gatherer = new Gatherer
        {
            Result = new([TvTestData.Input(1), TvTestData.Input(2)], []),
        };

        await Workflow(stores, gatherer, new()).RunAsync();
        var query = new TvRankingQueryService(stores,
            stores,
            Storage(stores),
            new Scheduler(),
            new FakeSeerrRequestHistoryProvider(),
            new SeerrRequesterDirectory());

        var full = await query.GetOverviewAsync();
        Assert.True(full.Recommendations.IsAvailable);
        Assert.Equal([1, 2], full.Snapshots.Select(s => s.SonarrId).Order());
        Assert.Equal([1, 2], full.Recommendations.Items.Select(s => s.SonarrId).Order());

        var excluded = await query.GetOverviewAsync(new HashSet<int> { 1 });
        Assert.True(excluded.Recommendations.IsAvailable);
        Assert.Equal(2, Assert.Single(excluded.Snapshots).SonarrId);
        Assert.Equal(2, Assert.Single(excluded.Recommendations.Items).SonarrId);
        Assert.Equal(full.SnapshotRun!.RunId, excluded.SnapshotRun!.RunId);

        Assert.Equal(full.Recommendations.TotalReclaimedBytes - full.Snapshots.Single(s => s.SonarrId == 1).StoredBytes,
            excluded.Recommendations.TotalReclaimedBytes);

        await Assert.ThrowsAsync<ArgumentNullException>(() => query.GetOverviewAsync(null!));
    }

    [Fact]
    public async Task StorageUnavailableStaleOrFutureNeverPreviewsButFreshSelectsWholeSeries()
    {
        var stores = new TvMemoryStores();

        var policy = new TvPolicySettings
        {
            FreeSpaceBufferBytes = 100,
        };

        var snapshots = new[] { TvTestData.Item() };
        var clock = new FrozenClock(TvTestData.Now);
        var none = new TvStorageRecommendationWorkflow(new NullTvStorageMeasurementProvider(), stores, stores, clock);
        Assert.False((await none.RecommendAsync(snapshots, policy)).IsAvailable);
        var measurement = new Measurement();
        var storage = new TvStorageRecommendationWorkflow(measurement, stores, stores, clock);
        Assert.Single((await storage.RecommendAsync(snapshots, policy)).Items);

        measurement.Value = measurement.Value! with
        {
            AsOfUtc = TvTestData.Now.AddHours(-2),
        };

        Assert.False((await storage.RecommendAsync(snapshots, policy)).IsAvailable);

        measurement.Value = measurement.Value with
        {
            AsOfUtc = TvTestData.Now.AddHours(1),
        };

        Assert.False((await storage.RecommendAsync(snapshots, policy)).IsAvailable);
    }

    [Fact]
    public async Task VolumeMode_WithoutTheRunContext_WithholdsTheTvPreview()
    {
        var stores = new TvMemoryStores();
        var clock = new FrozenClock(TvTestData.Now);

        var policy = new TvPolicySettings
        {
            FreeSpaceBufferBytes = 100,
        };

        // The same inputs give a preview in legacy mode, so only the layout withholds it.
        var legacy = new TvStorageRecommendationWorkflow(new Measurement(), stores, stores, clock, StorageLayout.Empty);
        Assert.True((await legacy.RecommendAsync([TvTestData.Item()], policy)).IsAvailable);

        var volumeMode = new TvStorageRecommendationWorkflow(new Measurement(),
            stores,
            stores,
            clock,
            StorageRecommendationWorkflowTests.VolumeLayout());

        var recommendation = await volumeMode.RecommendAsync([TvTestData.Item()], policy);

        Assert.False(recommendation.IsAvailable);
        Assert.False(recommendation.IsPerVolume);
        Assert.Equal("TV storage recommendations need the ranking run's storage allocations.",
            recommendation.UnavailableReason);
        Assert.Empty(recommendation.Items);
        Assert.Null(recommendation.CurrentFreeBytes);
    }

    [Fact]
    public async Task FreshMeasurementProducedAfterRecommendationStartsIsAvailable()
    {
        var stores = new TvMemoryStores();
        var measurement = new OrderedMeasurement();
        var storage = new TvStorageRecommendationWorkflow(measurement, stores, stores, new MeasurementAwareClock(measurement));

        var recommendation = await storage.RecommendAsync([TvTestData.Item()],
            new()
            {
                FreeSpaceBufferBytes = 100,
            });

        Assert.True(recommendation.IsAvailable);
        Assert.Single(recommendation.Items);
    }

    [Fact]
    public async Task NewPolicyOrProtectionWithholdsOldPreviewsAndInvalidSettingsFail()
    {
        var stores = new TvMemoryStores();
        var storage = Storage(stores);

        Assert.False((await storage.RecommendAsync([TvTestData.Item()],
            new()
            {
                PolicyVersion = 2,
            })).IsAvailable);

        stores.Protections.Add(new()
        {
            Kind = TvProtectionKind.Manual,
            ExternalId = 1,
            DisplayLabel = "Keep",
            UpdatedUtc = TvTestData.Now.AddSeconds(1),
        });

        Assert.False((await storage.RecommendAsync([TvTestData.Item()], new())).IsAvailable);
        var settings = new TvRankingSettingsService(stores, stores, new FakeSeerrRequestHistoryProvider(), NullLogger<TvRankingSettingsService>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() => settings.SavePolicyAsync(new()
        {
            StorageImpactNormalizationCapBytes = 0,
        }));

        await Assert.ThrowsAsync<ArgumentException>(() => settings.SaveProtectionRuleAsync(new()
        {
            Kind = TvProtectionKind.Person,
            ExternalId = 1,
            DisplayLabel = "Person",
        }));

        var saved = await settings.SavePolicyAsync(new()
        {
            EpisodePlaysNormalizationCap = 400,
            ProtectContinuingSeries = false,
        });

        Assert.Equal(2, saved.PolicyVersion);
        Assert.Equal(400, saved.EpisodePlaysNormalizationCap);
        Assert.False(saved.ProtectContinuingSeries);
    }

    [Theory]
    [InlineData(TvProtectionKind.Series)]
    [InlineData(TvProtectionKind.Manual)]
    public async Task EqualTimestampQuickProtectionStillExcludesSeriesAndOldSourcesWithholdPreview(
        TvProtectionKind kind)
    {
        var stores = new TvMemoryStores();
        var storage = Storage(stores);

        var policy = new TvPolicySettings
        {
            FreeSpaceBufferBytes = 100,
        };

        stores.Protections.Add(new()
        {
            Kind = kind,
            ExternalId = kind == TvProtectionKind.Series
                ? 101
                : 1,
            DisplayLabel = "Keep",
            UpdatedUtc = TvTestData.Now,
        });

        var preview = await storage.RecommendAsync([TvTestData.Item()], policy);
        Assert.True(preview.IsAvailable);
        Assert.Empty(preview.Items);
        stores.Protections.Clear();

        Assert.False((await storage.RecommendAsync([
                TvTestData.Item() with
                {
                    MetadataAsOfUtc = TvTestData.Now.AddDays(-8),
                },
            ],
            policy)).IsAvailable);

        Assert.False((await storage.RecommendAsync([
                TvTestData.Item() with
                {
                    WatchAsOfUtc = null,
                },
            ],
            policy)).IsAvailable);
    }

    [Fact]
    public async Task VolumeModeRunPersistsOneAllocationPerSnapshotTheFingerprintAndAnInformationalFailure()
    {
        var stores = new TvMemoryStores();
        var layout = VolumeModeLayouts.TwoVolumes();

        var gatherer = new Gatherer
        {
            Result = new([TvTestData.Input(1), TvTestData.Input(2), TvTestData.Input(3)], [])
            {
                StorageLocations = new Dictionary<int, ArrStorageLocation>
                {
                    [1] = new("/remote/tv/Sample Series A", ["/remote/tv/Sample Series A/s01e01.mkv", null]),
                    [2] = new("/remote/movies/Sample Series B", []),
                },
            },
        };

        var clock = new FrozenClock(TvTestData.Now);

        var workflow = new TvRankingWorkflow(stores,
            stores,
            gatherer,
            stores,
            new TvRankingProgressTracker(),
            clock,
            new TvStorageRecommendationWorkflow(new Measurement(), stores, stores, clock, layout),
            new SeerrRequesterDirectory(),
            layout);

        await workflow.RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.NotNull(run.StorageLayoutFingerprint);
        Assert.Equal(layout.Fingerprint, run.StorageLayoutFingerprint);

        Assert.Equal(new Dictionary<int, StorageAllocation>
            {
                [1] = VolumeModeLayouts.On("disk_b"),
                [2] = VolumeModeLayouts.Not(StorageAllocationCode.Unmapped),
                [3] = VolumeModeLayouts.Not(StorageAllocationCode.PathMissing),
            },
            stores.Allocations[run.RunId]);

        var failure = Assert.Single(run.Failures, failure => failure.Source != StorageSourceNames.Storage);
        Assert.Equal(StorageSourceNames.StorageAllocation, failure.Source);
        Assert.Equal(SourceFailureSeverity.Informational, failure.Severity);
        Assert.Equal("2 series could not be assigned to a storage volume.", failure.ErrorMessage);

        // Volume mode still withholds every TV preview, so no series is selected, allocated or not.
        Assert.Null(run.RecommendationItemCount);
        Assert.Null(run.RecommendationTotalReclaimedBytes);
        Assert.Null(run.StorageFreeBytes);
    }

    [Fact]
    public async Task VolumeModeRunWithEverySeriesAllocatedRecordsNoAllocationFailure()
    {
        var stores = new TvMemoryStores();
        var layout = VolumeModeLayouts.TwoVolumes();

        var gatherer = new Gatherer
        {
            Result = new([TvTestData.Input(1)], [])
            {
                StorageLocations = new Dictionary<int, ArrStorageLocation>
                {
                    [1] = new("/remote/tv/Sample Series A", []),
                },
            },
        };

        var clock = new FrozenClock(TvTestData.Now);

        await new TvRankingWorkflow(stores,
                stores,
                gatherer,
                stores,
                new TvRankingProgressTracker(),
                clock,
                new TvStorageRecommendationWorkflow(new Measurement(), stores, stores, clock, layout),
                new SeerrRequesterDirectory(),
                layout)
            .RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.DoesNotContain(run.Failures, failure => failure.Source != StorageSourceNames.Storage);
        Assert.Equal(VolumeModeLayouts.On("disk_b"), stores.Allocations[run.RunId][1]);
    }

    [Fact]
    public async Task LegacyRunStoresNoFingerprintAndNoAllocations()
    {
        var stores = new TvMemoryStores();

        var gatherer = new Gatherer
        {
            Result = new([TvTestData.Input(1)], [])
            {
                StorageLocations = new Dictionary<int, ArrStorageLocation>
                {
                    [1] = new("/remote/elsewhere/Sample Series A", []),
                },
            },
        };

        await Workflow(stores, gatherer, new()).RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.Null(run.StorageLayoutFingerprint);
        Assert.Empty(stores.Allocations);
        Assert.Empty(run.Failures);
    }

    private static TvStorageRecommendationWorkflow Storage(TvMemoryStores stores) =>
        new(new Measurement(), stores, stores, new FrozenClock(TvTestData.Now));

    private static TvRankingWorkflow Workflow(
        TvMemoryStores stores,
        Gatherer gatherer,
        TvRankingProgressTracker progress,
        ISeerrRequesterDirectory? directory = null) =>
        new(stores,
            stores,
            gatherer,
            stores,
            progress,
            new FrozenClock(TvTestData.Now),
            Storage(stores),
            directory ?? new SeerrRequesterDirectory());

    private sealed class Gatherer : ITvRankingInputGatherer
    {
        public Exception? Failure { get; set; }

        public TvGatheringResult Result { get; set; } = new([TvTestData.Input()], []);

        public Task<TvGatheringResult> GatherAsync(
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Failure is null
                ? Task.FromResult(Result)
                : Task.FromException<TvGatheringResult>(Failure);
    }

    private sealed class Measurement : ITvStorageMeasurementProvider
    {
        public StorageMeasurement? Value { get; set; } = new()
        {
            FreeBytes = 0,
            TotalBytes = 10000,
            AsOfUtc = TvTestData.Now,
        };

        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Value);
    }

    private sealed class OrderedMeasurement : ITvStorageMeasurementProvider
    {
        public bool WasMeasured { get; private set; }

        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default)
        {
            WasMeasured = true;

            return Task.FromResult<StorageMeasurement?>(new()
            {
                FreeBytes = 0,
                TotalBytes = 10000,
                AsOfUtc = TvTestData.Now.AddMilliseconds(1),
            });
        }
    }

    private sealed class MeasurementAwareClock(OrderedMeasurement measurement) : IClock
    {
        public DateTimeOffset UtcNow =>
            measurement.WasMeasured
                ? TvTestData.Now.AddMilliseconds(2)
                : TvTestData.Now;
    }

    private sealed class Scheduler : IRankingScheduler
    {
        public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
