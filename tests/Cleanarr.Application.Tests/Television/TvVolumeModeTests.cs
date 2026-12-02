using Cleanarr.Application.Deletion;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Ranking;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Television;
using Cleanarr.Domain.Time;
using static Cleanarr.Application.Tests.Ranking.VolumeRunLayouts;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     Volume mode for TV (design 07 sections 8.6, 8.7 and 10): the per-volume preview from the run-context overload,
///     the library-level checks that withhold every group, the per-volume records and failures of a TV run, and the
///     query service reading the completed run's fingerprint and allocations. Every path is a placeholder.
/// </summary>
public sealed class TvVolumeModeTests
{
    private const long SeriesBytes = 1_000;
    private static readonly DateTimeOffset Now = TvTestData.Now;

    private static readonly TvPolicySettings Policy = new()
    {
        FreeSpaceBufferBytes = 2_000,
    };

    [Fact]
    public async Task RunContextOverload_PlansEachGroupAgainstItsOwnDeficit_AndListsUnallocatedSeries()
    {
        var layout = ThreeVolumes();

        // disk_a is Radarr only, so it forms no TV group. disk_b needs 1,500 bytes, disk_c needs 500.
        var measurements = Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
            Available("disk_b", "fs-b", 500, 10_000, Now),
            Available("disk_c", "fs-c", 1_500, 10_000, Now));

        var allocations = new Dictionary<int, StorageAllocation>
        {
            [1] = On("disk_b"),
            [2] = On("disk_b"),
            [3] = On("disk_c"),
            [4] = Not(StorageAllocationCode.Unmapped),
            [5] = On("disk_c"),
        };

        var recommendation = await Workflow(layout, new(), measurements)
            .RecommendAsync(Items(1, 2, 3, 4, 5, 6), Policy, new(layout.Fingerprint, allocations), null);

        Assert.Equal(1, measurements.Calls);
        AssertNoSinglePreview(recommendation);
        Assert.True(recommendation.IsPerVolume);
        Assert.Equal(StorageVolumeMode.TvShownPerVolumeReason, recommendation.UnavailableReason);

        Assert.Equal(["disk_b", "disk_c"], recommendation.Volumes.Select(group => group.GroupName));

        var diskB = recommendation.Volumes[0];
        Assert.Equal([Name("disk_b")], diskB.Members);
        Assert.Equal(StorageVolumeStatus.Available, diskB.Status);
        Assert.Null(diskB.FailureCategory);
        Assert.Equal((500L, 10_000L, Now), (diskB.CurrentFreeBytes!.Value, diskB.StorageTotalBytes!.Value, diskB.StorageAsOfUtc!.Value));
        Assert.Equal(2_000, diskB.TargetFreeBytes);
        Assert.Equal([1, 2], diskB.Items.Select(item => item.SonarrId));
        Assert.Equal(2 * SeriesBytes, diskB.TotalReclaimedBytes);
        Assert.True(diskB.TargetSatisfied);

        // The smaller deficit stops after one series, although disk_c holds two.
        var diskC = recommendation.Volumes[1];
        Assert.Equal(1_500, diskC.CurrentFreeBytes);
        Assert.Equal([3], diskC.Items.Select(item => item.SonarrId));
        Assert.Equal(SeriesBytes, diskC.TotalReclaimedBytes);
        Assert.True(diskC.TargetSatisfied);

        // 6 has no allocation at all, which is read as a missing path.
        Assert.Equal([new(4, StorageAllocationCode.Unmapped), new TvUnallocatedSeries(6, StorageAllocationCode.PathMissing)],
            recommendation.Unallocated);
    }

    [Fact]
    public async Task RunContextOverload_AWithheldVolume_FormsNoGroup_AndListsItsSeriesAsAllocated()
    {
        var layout = ThreeVolumes();

        var recommendation = await Workflow(layout,
                new(),
                Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 500, 10_000, Now),
                    Withheld("disk_c", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut)))
            .RecommendAsync(Items(1, 3, 5), Policy, new(layout.Fingerprint, Allocations()), null);

        AssertNoSinglePreview(recommendation);
        Assert.Equal(["disk_b", "disk_c"], recommendation.Volumes.Select(group => group.GroupName));
        Assert.Equal([1], recommendation.Volumes[0].Items.Select(item => item.SonarrId));

        var diskC = recommendation.Volumes[1];
        Assert.Equal((StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut), (diskC.Status, diskC.FailureCategory));
        Assert.Empty(diskC.Items);
        Assert.Null(diskC.CurrentFreeBytes);
        Assert.Equal(0, diskC.TotalReclaimedBytes);
        Assert.Equal(Policy.FreeSpaceBufferBytes, diskC.TargetFreeBytes);

        Assert.Equal([new(3, StorageAllocationCode.Allocated), new TvUnallocatedSeries(5, StorageAllocationCode.Allocated)],
            recommendation.Unallocated);
    }

    [Fact]
    public async Task RunContextOverload_AStaleGroup_IsWithheldForTv_AndItsSeriesAreListedAsAllocated()
    {
        var layout = ThreeVolumes();

        var recommendation = await Workflow(layout,
                new(),
                Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 500, 10_000, Now.AddHours(-2)),
                    Available("disk_c", "fs-c", 1_500, 10_000, Now)))
            .RecommendAsync(Items(1, 3), Policy, new(layout.Fingerprint, Allocations()), null);

        var diskB = recommendation.Volumes[0];
        Assert.Equal((StorageVolumeStatus.Stale, StorageVolumeFailureCategory.Stale), (diskB.Status, diskB.FailureCategory));
        Assert.Empty(diskB.Items);
        Assert.Equal(500, diskB.CurrentFreeBytes);
        Assert.Equal([3], recommendation.Volumes[1].Items.Select(item => item.SonarrId));
        Assert.Equal([new TvUnallocatedSeries(1, StorageAllocationCode.Allocated)], recommendation.Unallocated);
    }

    [Theory]
    [InlineData(null, StorageVolumeMode.RankingPredatesLayoutReason)]
    [InlineData("another-layout", StorageVolumeMode.LayoutChangedReason)]
    public async Task RunContextOverload_ARunWithNoOrAnotherFingerprint_WithholdsEverythingWithoutMeasuring(
        string? fingerprint,
        string expectedReason)
    {
        var recommendation = await Workflow(ThreeVolumes(), new(), new ForbiddenVolumeMeasurementService())
            .RecommendAsync(Items(1, 3), Policy, new(fingerprint, Allocations()), null);

        AssertWithheld(recommendation, expectedReason);
    }

    [Fact]
    public async Task RunContextOverload_WithNoSonarrMapping_WithholdsEverythingWithoutMeasuring()
    {
        var layout = RadarrOnly();

        var recommendation = await Workflow(layout, new(), new ForbiddenVolumeMeasurementService())
            .RecommendAsync(Items(1), Policy, new(layout.Fingerprint, new Dictionary<int, StorageAllocation>()), null);

        AssertWithheld(recommendation, StorageVolumeMode.NoSonarrMappingsReason);
    }

    [Theory]
    [InlineData("policy", "TV policy changed; refresh TV ranking before previewing recommendations.")]
    [InlineData("stale-sources", "TV ranking source data is stale or future-dated; refresh TV ranking.")]
    [InlineData("future-sources", "TV ranking source data is stale or future-dated; refresh TV ranking.")]
    [InlineData("protection", "TV protections changed; refresh TV ranking before previewing recommendations.")]
    public async Task RunContextOverload_EachLibraryLevelCheck_WithholdsEveryGroup(string check, string expectedReason)
    {
        var layout = ThreeVolumes();
        var stores = new TvMemoryStores();
        var policy = Policy;
        var items = Items(1, 3);

        switch (check)
        {
            case "policy":
                policy = Policy with
                {
                    PolicyVersion = 2,
                };

                break;
            case "stale-sources":
                items[0] = items[0] with
                {
                    MetadataAsOfUtc = Now.AddDays(-8),
                };

                break;
            case "future-sources":
                items[1] = items[1] with
                {
                    InventoryAsOfUtc = Now.AddMinutes(5),
                };

                break;
            case "protection":
                stores.Protections.Add(new()
                {
                    Kind = TvProtectionKind.Manual,
                    ExternalId = 99,
                    DisplayLabel = "Keep",
                    UpdatedUtc = Now.AddSeconds(1),
                });

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(check), check, null);
        }

        var recommendation = await Workflow(layout,
                stores,
                Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 0, 10_000, Now),
                    Available("disk_c", "fs-c", 0, 10_000, Now)))
            .RecommendAsync(items, policy, new(layout.Fingerprint, Allocations()), null);

        AssertWithheld(recommendation, expectedReason);
    }

    [Fact]
    public async Task RunContextOverload_ASeriesUnderACurrentRule_IsLeftOutOfItsGroup_AndIsNotListedAsUnallocated()
    {
        var layout = ThreeVolumes();
        var stores = new TvMemoryStores();

        // Saved at the ranking's own instant, so the ranking is not outdated, but the rule still covers series 1.
        stores.Protections.Add(new()
        {
            Kind = TvProtectionKind.Manual,
            ExternalId = 1,
            DisplayLabel = "Keep",
            UpdatedUtc = Now,
        });

        var recommendation = await Workflow(layout,
                stores,
                Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 500, 10_000, Now),
                    Available("disk_c", "fs-c", 1_500, 10_000, Now)))
            .RecommendAsync(Items(1, 2, 3),
                Policy,
                new(layout.Fingerprint,
                    new Dictionary<int, StorageAllocation>
                    {
                        [1] = On("disk_b"),
                        [2] = On("disk_b"),
                        [3] = On("disk_c"),
                    }),
                null);

        var diskB = recommendation.Volumes[0];
        Assert.Equal([2], diskB.Items.Select(item => item.SonarrId));
        Assert.False(diskB.TargetSatisfied);
        Assert.Empty(recommendation.Unallocated);
    }

    [Fact]
    public async Task RunContextOverload_AProtectionSavedWhileMeasuring_StillLeavesItsSeriesOut()
    {
        var layout = ThreeVolumes();
        var stores = new TvMemoryStores();

        var measurements = new FixedVolumeMeasurementService(new([
            Available("disk_a", "fs-a", 0, 10_000, Now),
            Available("disk_b", "fs-b", 500, 10_000, Now),
            Available("disk_c", "fs-c", 1_500, 10_000, Now),
        ]));

        // Another tab protects series 1 while the volumes are being measured.
        measurements.OnMeasure = () => stores.Protections.Add(new()
        {
            Kind = TvProtectionKind.Manual,
            ExternalId = 1,
            DisplayLabel = "Keep",
            UpdatedUtc = Now,
        });

        var recommendation = await Workflow(layout, stores, measurements)
            .RecommendAsync(Items(1, 2, 3),
                Policy,
                new(layout.Fingerprint,
                    new Dictionary<int, StorageAllocation>
                    {
                        [1] = On("disk_b"),
                        [2] = On("disk_b"),
                        [3] = On("disk_c"),
                    }),
                null);

        Assert.Equal([2], recommendation.Volumes[0].Items.Select(item => item.SonarrId));
    }

    [Fact]
    public async Task RunContextOverload_WithNoSnapshots_IsAnEmptyPerVolumePreviewWithoutMeasuring()
    {
        var layout = ThreeVolumes();

        var recommendation = await Workflow(layout, new(), new ForbiddenVolumeMeasurementService())
            .RecommendAsync([], Policy, new(layout.Fingerprint, new Dictionary<int, StorageAllocation>()), null);

        AssertNoSinglePreview(recommendation);
        Assert.True(recommendation.IsPerVolume);
        Assert.Empty(recommendation.Volumes);
        Assert.Empty(recommendation.Unallocated);
    }

    [Fact]
    public async Task RunContextOverload_WithASuppliedSet_DoesNotMeasureAgain()
    {
        var layout = ThreeVolumes();

        var recommendation = await Workflow(layout, new(), new ForbiddenVolumeMeasurementService())
            .RecommendAsync(Items(1),
                Policy,
                new(layout.Fingerprint, Allocations()),
                new([
                    Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 500, 10_000, Now),
                    Available("disk_c", "fs-c", 1_500, 10_000, Now),
                ]));

        Assert.Equal([1], recommendation.Volumes[0].Items.Select(item => item.SonarrId));
    }

    [Fact]
    public async Task LegacyLayout_ThePreviewIsUnchanged_AndTheRunContextIsIgnored()
    {
        var workflow = new TvStorageRecommendationWorkflow(new FixedTvMeasurement(new()
            {
                FreeBytes = 0,
                TotalBytes = 10_000,
                AsOfUtc = Now,
            }),
            new TvMemoryStores(),
            new TvMemoryStores(),
            new FrozenClock(Now),
            StorageLayout.Empty,
            new ForbiddenVolumeMeasurementService());

        var plain = await workflow.RecommendAsync(Items(1, 2, 3), Policy);

        var withContext = await workflow.RecommendAsync(Items(1, 2, 3),
            Policy,
            new("ignored", new Dictionary<int, StorageAllocation>()),
            null);

        foreach (var recommendation in new[] { plain, withContext })
        {
            Assert.True(recommendation.IsAvailable);
            Assert.False(recommendation.IsPerVolume);
            Assert.Empty(recommendation.Volumes);
            Assert.Empty(recommendation.Unallocated);
            Assert.Null(recommendation.UnavailableReason);
            Assert.Equal(0, recommendation.CurrentFreeBytes);
            Assert.Equal([1, 2], recommendation.Items.Select(item => item.SonarrId));
            Assert.Equal(2 * SeriesBytes, recommendation.TotalReclaimedBytes);
        }
    }

    [Fact]
    public async Task VolumeModeRun_RecordsEveryVolume_AndPerVolumeStorageFailuresWithSonarrSeverities()
    {
        var layout = ThreeVolumes();
        var clock = new FrozenClock(Now);

        var stores = new TvMemoryStores
        {
            Policy = Policy,
        };

        var measurements = Measuring(
            Withheld("disk_a", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.NotMounted),
            Available("disk_b", "fs-b", 500, 10_000, Now),
            Withheld("disk_c", StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady));

        var gatherer = new FixedGatherer(new([TvTestData.Input(1), TvTestData.Input(2), TvTestData.Input(3), TvTestData.Input(4)], [])
        {
            StorageLocations = new Dictionary<int, ArrStorageLocation>
            {
                [1] = new("/remote/tv/Sample Series A", []),
                [2] = new("/remote/tv/Sample Series B", []),
                [3] = new("/remote/tv-kids/Sample Series C", []),
            },
        });

        await new TvRankingWorkflow(stores,
                stores,
                gatherer,
                stores,
                new TvRankingProgressTracker(),
                clock,
                new TvStorageRecommendationWorkflow(new FixedTvMeasurement(null),
                    stores,
                    stores,
                    clock,
                    layout,
                    new ForbiddenVolumeMeasurementService()),
                new SeerrRequesterDirectory(),
                layout,
                measurements)
            .RunAsync();

        Assert.Equal(1, measurements.Calls);

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);

        Assert.Equal([
                new RunVolumeMeasurement
                {
                    VolumeName = Name("disk_a"),
                    Status = StorageVolumeStatus.Failed,
                    FailureCategory = StorageVolumeFailureCategory.NotMounted,
                },
                new RunVolumeMeasurement
                {
                    VolumeName = Name("disk_b"),
                    GroupName = "disk_b",
                    Status = StorageVolumeStatus.Available,
                    FreeBytes = 500,
                    TotalBytes = 10_000,
                    AsOfUtc = Now,
                    RecommendationItemCount = 2,
                    RecommendationReclaimedBytes = 2 * SeriesBytes,
                },
                new RunVolumeMeasurement
                {
                    VolumeName = Name("disk_c"),
                    Status = StorageVolumeStatus.Unavailable,
                    FailureCategory = StorageVolumeFailureCategory.NotReady,
                },
            ],
            run.VolumeMeasurements);

        // disk_a is Radarr only, so its failure is Informational for TV; disk_c is Sonarr-mapped, so it blocks.
        Assert.Equal([
                ("Storage volume 'disk_a' is not on a mounted volume.", SourceFailureSeverity.Informational),
                ("Storage volume 'disk_c' is not ready.", SourceFailureSeverity.Blocking),
            ],
            run
                .Failures
                .Where(failure => failure.Source == StorageSourceNames.Storage)
                .Select(failure => (failure.ErrorMessage, failure.Severity)));

        Assert.All(run.Failures, failure => Assert.DoesNotContain('/', failure.ErrorMessage));
        Assert.Contains(run.Failures, failure => failure.Source == StorageSourceNames.StorageAllocation);

        // The single preview stays unavailable in volume mode, so the legacy columns stay null.
        Assert.Null(run.StorageFreeBytes);
        Assert.Null(run.StorageTotalBytes);
        Assert.Null(run.StorageAsOfUtc);
        Assert.Null(run.RecommendationItemCount);
        Assert.Null(run.RecommendationTotalReclaimedBytes);
    }

    [Fact]
    public async Task VolumeModeRun_MembersOfOneGroup_EachRecordTheGroupAndOnlyTheirOwnSelectedSeries()
    {
        var layout = ThreeVolumes();

        var stores = new TvMemoryStores
        {
            Policy = Policy with
            {
                FreeSpaceBufferBytes = 2_500,
            },
        };

        // disk_b and disk_c share one filesystem. The group needs 2,500 bytes: it takes 1, 2 (disk_b) and 3 (disk_c),
        // and stops before 4 (disk_b).
        var run = await RunAsync(layout,
            stores,
            Measuring(Withheld("disk_a", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
                Available("disk_b", "fs-1", 0, 10_000, Now),
                Available("disk_c", "fs-1", 0, 10_000, Now)),
            new Dictionary<int, ArrStorageLocation>
            {
                [1] = new("/remote/tv/Sample Series A", []),
                [2] = new("/remote/tv/Sample Series B", []),
                [3] = new("/remote/tv-kids/Sample Series C", []),
                [4] = new("/remote/tv/Sample Series D", []),
            });

        var records = run.VolumeMeasurements;

        Assert.Equal([
                ("disk_b + disk_c", (int?)2, (long?)(2 * SeriesBytes)),
                ("disk_b + disk_c", 1, SeriesBytes),
            ],
            records
                .Skip(1)
                .Select(record => (record.GroupName, record.RecommendationItemCount, record.RecommendationReclaimedBytes)));

        Assert.Equal(3 * SeriesBytes, records.Sum(record => record.RecommendationReclaimedBytes ?? 0));
        Assert.Equal((null, StorageVolumeStatus.Failed, (int?)null), (records[0].GroupName, records[0].Status, records[0].RecommendationItemCount));

        var storage = Assert.Single(run.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal(("Storage volume 'disk_a' could not be measured.", SourceFailureSeverity.Informational),
            (storage.ErrorMessage, storage.Severity));
    }

    [Fact]
    public async Task VolumeModeRun_AStaleSonarrGroup_IsRecordedStaleWithItsGroupAndNoCounts_AndBlocks()
    {
        var layout = ThreeVolumes();

        var stores = new TvMemoryStores
        {
            Policy = Policy,
        };

        var run = await RunAsync(layout,
            stores,
            Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                Available("disk_b", "fs-b", 500, 10_000, Now.AddHours(-2)),
                Available("disk_c", "fs-c", 0, 10_000, Now)),
            new Dictionary<int, ArrStorageLocation>
            {
                [1] = new("/remote/tv/Sample Series A", []),
                [3] = new("/remote/tv-kids/Sample Series C", []),
            });

        Assert.Equal(new RunVolumeMeasurement
            {
                VolumeName = Name("disk_b"),
                GroupName = "disk_b",
                Status = StorageVolumeStatus.Stale,
                FailureCategory = StorageVolumeFailureCategory.Stale,
                FreeBytes = 500,
                TotalBytes = 10_000,
                AsOfUtc = Now.AddHours(-2),
            },
            run.VolumeMeasurements[1]);

        // disk_a is Radarr only: available in the set and never planned for TV.
        Assert.Equal(("disk_a", StorageVolumeStatus.Available, (int?)null),
            (run.VolumeMeasurements[0].GroupName, run.VolumeMeasurements[0].Status,
                run.VolumeMeasurements[0].RecommendationItemCount));

        Assert.Equal((1, SeriesBytes),
            (run.VolumeMeasurements[2].RecommendationItemCount!.Value,
                run.VolumeMeasurements[2].RecommendationReclaimedBytes!.Value));

        var storage = Assert.Single(run.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal(("Storage volume 'disk_b' has a measurement that is too old to use.", SourceFailureSeverity.Blocking),
            (storage.ErrorMessage, storage.Severity));
    }

    [Fact]
    public async Task LegacyRun_RecordsNoStorageFailureAndNoVolumes_EvenWhenMeasurementFails()
    {
        var stores = new TvMemoryStores
        {
            Policy = Policy,
        };

        var clock = new FrozenClock(Now);

        await new TvRankingWorkflow(stores,
                stores,
                new FixedGatherer(new([TvTestData.Input(1)], [])),
                stores,
                new TvRankingProgressTracker(),
                clock,
                new TvStorageRecommendationWorkflow(
                    new ThrowingTvMeasurement(new IOException("Could not find '/media/sentinel-path'.")),
                    stores,
                    stores,
                    clock),
                new SeerrRequesterDirectory(),
                StorageLayout.Empty,
                new ForbiddenVolumeMeasurementService())
            .RunAsync();

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.Null(run.StorageLayoutFingerprint);
        Assert.Empty(run.Failures);
        Assert.Empty(run.VolumeMeasurements);
        Assert.Empty(stores.Allocations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueryService_InVolumeMode_ReadsTheCompletedRunsFingerprintAndAllocations_NotANewerFailedRun(
        bool failedRunHasTheCurrentFingerprint)
    {
        var layout = ThreeVolumes();

        var stores = new TvMemoryStores
        {
            Policy = Policy,
        };

        var completed = new RankingRunRecord
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now.AddHours(-1),
            CompletedUtc = Now.AddHours(-1),
            Status = RankingRunStatus.Completed,
            PolicyVersion = 1,
            StorageLayoutFingerprint = layout.Fingerprint,
            Failures = [],
        };

        var failed = completed with
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now,
            CompletedUtc = Now,
            Status = RankingRunStatus.Failed,
            StorageLayoutFingerprint = failedRunHasTheCurrentFingerprint
                ? layout.Fingerprint
                : "another-layout",
        };

        stores.Runs.AddRange([completed, failed]);
        stores.Snapshots[completed.RunId] = Items(1, 2, 3);
        stores.Allocations[completed.RunId] = new Dictionary<int, StorageAllocation>
        {
            [1] = On("disk_b"),
            [2] = On("disk_b"),
            [3] = On("disk_c"),
        };

        // Reading the failed run would make every series unallocated, or the fingerprint changed.
        stores.Allocations[failed.RunId] = new Dictionary<int, StorageAllocation>
        {
            [1] = Not(StorageAllocationCode.Unmapped),
            [2] = Not(StorageAllocationCode.Unmapped),
            [3] = Not(StorageAllocationCode.Unmapped),
        };

        var measurements = Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
            Available("disk_b", "fs-b", 500, 10_000, Now),
            Available("disk_c", "fs-c", 1_500, 10_000, Now));

        var overview = await Query(stores, layout, measurements).GetOverviewAsync();

        Assert.Equal(failed.RunId, overview.LatestRun!.RunId);
        Assert.Equal(completed.RunId, overview.SnapshotRun!.RunId);
        Assert.Equal(1, measurements.Calls);

        var recommendation = overview.Recommendations;
        AssertNoSinglePreview(recommendation);
        Assert.True(recommendation.IsPerVolume);
        Assert.Equal([1, 2], recommendation.Volumes[0].Items.Select(item => item.SonarrId));
        Assert.Equal([3], recommendation.Volumes[1].Items.Select(item => item.SonarrId));
        Assert.Empty(recommendation.Unallocated);

        // The page reads each series' volume from the completed run's allocations, never the failed run's.
        Assert.Equal(stores.Allocations[completed.RunId], overview.StorageAllocations);
    }

    [Fact]
    public async Task QueryService_InVolumeMode_ACompletedRunWithNoFingerprint_IsOutdated()
    {
        var layout = ThreeVolumes();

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
        stores.Snapshots[run.RunId] = Items(1);

        var overview = await Query(stores, layout, new ForbiddenVolumeMeasurementService()).GetOverviewAsync();

        AssertWithheld(overview.Recommendations, StorageVolumeMode.RankingPredatesLayoutReason);
        Assert.True(StorageVolumeDisplay.IsLayoutMismatch(overview.Recommendations.UnavailableReason));
        Assert.Empty(overview.StorageAllocations);
    }

    /// <summary>Runs one volume-mode TV ranking over series 1 to 4 and returns its stored run.</summary>
    private static async Task<RankingRunRecord> RunAsync(
        StorageLayout layout,
        TvMemoryStores stores,
        FixedVolumeMeasurementService measurements,
        IReadOnlyDictionary<int, ArrStorageLocation> locations)
    {
        var clock = new FrozenClock(Now);

        await new TvRankingWorkflow(stores,
                stores,
                new FixedGatherer(new([TvTestData.Input(1), TvTestData.Input(2), TvTestData.Input(3), TvTestData.Input(4)], [])
                {
                    StorageLocations = locations,
                }),
                stores,
                new TvRankingProgressTracker(),
                clock,
                Workflow(layout, stores, new ForbiddenVolumeMeasurementService()),
                new SeerrRequesterDirectory(),
                layout,
                measurements)
            .RunAsync();

        Assert.Equal(1, measurements.Calls);

        var run = Assert.Single(stores.Runs);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.Equal(["disk_a", "disk_b", "disk_c"], run.VolumeMeasurements.Select(record => record.VolumeName.Value));

        return run;
    }

    // ---------------------------------------------------------------- design 06 D17 and the season preview

    [Fact]
    public async Task RunContextOverload_ExcludesChangedSeriesFromEveryGroup_CountsThemPerGroup_AndNeverListsThemAsUnallocated()
    {
        var layout = ThreeVolumes();
        var stores = new TvMemoryStores();

        // 1 (disk_b): a sent DELETE that started before the run and completed after it. 3 (disk_c): no outcome yet.
        // 4 (unallocated): a sent DELETE completed after the run. 2 and 5: untouched.
        stores.DeletionAttempts.Add((Attempt(1, DeletionAuditOutcome.Deleted, Now.AddMinutes(-5), Now.AddMinutes(1)), null));
        stores.DeletionAttempts.Add((Attempt(3, DeletionAuditOutcome.Pending, Now.AddYears(-1), null), null));
        stores.DeletionAttempts.Add((Attempt(4, DeletionAuditOutcome.Deleted, Now, Now.AddMinutes(1)), null));

        var measurements = Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
            Available("disk_b", "fs-b", 0, 10_000, Now),
            Available("disk_c", "fs-c", 0, 10_000, Now));

        var allocations = new Dictionary<int, StorageAllocation>
        {
            [1] = On("disk_b"),
            [2] = On("disk_b"),
            [3] = On("disk_c"),
            [4] = Not(StorageAllocationCode.Unmapped),
            [5] = On("disk_c"),
        };

        var recommendation = await Workflow(layout, stores, measurements)
            .RecommendAsync(Items(1, 2, 3, 4, 5), Policy, new(layout.Fingerprint, allocations), null);

        AssertNoSinglePreview(recommendation);
        Assert.True(recommendation.IsPerVolume);

        var diskB = recommendation.Volumes[0];
        Assert.Equal([2], diskB.Items.Select(item => item.SonarrId));
        Assert.Equal((1, 0), (diskB.ExcludedChangedCount, diskB.ExcludedPendingCount));

        var diskC = recommendation.Volumes[1];
        Assert.Equal([5], diskC.Items.Select(item => item.SonarrId));
        Assert.Equal((0, 1), (diskC.ExcludedChangedCount, diskC.ExcludedPendingCount));

        Assert.Empty(recommendation.Unallocated);
        Assert.Equal([1, 4], recommendation.ExcludedChangedSonarrIds.Order());
        Assert.Equal([3], recommendation.ExcludedPendingSonarrIds);

        // The run start is the snapshots' evaluation time, and TV covers the Series kind.
        var read = Assert.Single(stores.DeletionHistoryReads);
        Assert.Equal(Now, read.Since);
        Assert.Contains(DeletionMediaKind.Series, read.Kinds);
    }

    [Fact]
    public async Task RunContextOverload_AttemptsThatSentNothingOrCompletedBeforeTheRun_ExcludeNothing()
    {
        var layout = ThreeVolumes();
        var stores = new TvMemoryStores();

        stores.DeletionAttempts.Add((Attempt(1, DeletionAuditOutcome.Deleted, Now.AddDays(-1), Now.AddTicks(-1)), null));
        stores.DeletionAttempts.Add((Attempt(2, DeletionAuditOutcome.Refused, Now, Now.AddMinutes(1)) with
            {
                DeleteRequestSent = false,
            },
            null));

        var recommendation = await Workflow(layout,
                stores,
                Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 0, 10_000, Now),
                    Available("disk_c", "fs-c", 0, 10_000, Now)))
            .RecommendAsync(Items(1, 2), Policy, new(layout.Fingerprint, Allocations()), null);

        Assert.Equal([1, 2], recommendation.Volumes[0].Items.Select(item => item.SonarrId));
        Assert.Empty(recommendation.ExcludedChangedSonarrIds);
        Assert.Empty(recommendation.ExcludedPendingSonarrIds);
    }

    [Fact]
    public async Task RunContextOverload_AnUnreadableAuditTrail_WithholdsEveryGroup()
    {
        var layout = ThreeVolumes();

        var stores = new TvMemoryStores
        {
            DeletionHistoryFailure = new InvalidOperationException("Synthetic audit failure."),
        };

        var recommendation = await Workflow(layout,
                stores,
                Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 0, 10_000, Now),
                    Available("disk_c", "fs-c", 0, 10_000, Now)))
            .RecommendAsync(Items(1, 3), Policy, new(layout.Fingerprint, Allocations()), null);

        AssertWithheld(recommendation, TvStorageRecommendationWorkflow.DeletionHistoryUnavailableReason);
    }

    [Fact]
    public async Task SeasonPreview_IsWithheldInVolumeMode_WithoutMeasuringAnything()
    {
        var layout = ThreeVolumes();

        var recommendation = await Workflow(layout, new(), new ForbiddenVolumeMeasurementService())
            .RecommendSeasonsAsync([new() { SonarrId = 1, SeasonNumber = 1 }], Items(1), Policy);

        Assert.False(recommendation.IsAvailable);
        Assert.Equal(StorageVolumeMode.SeasonPreviewUnavailableReason, recommendation.UnavailableReason);
        Assert.Empty(recommendation.Items);
        Assert.Null(recommendation.CurrentFreeBytes);
    }

    [Fact]
    public async Task Query_InVolumeMode_WithholdsTheSeasonPreview()
    {
        var layout = ThreeVolumes();
        var stores = new TvMemoryStores();
        var run = new RankingRunRecord
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now,
            CompletedUtc = Now,
            Status = RankingRunStatus.Completed,
            PolicyVersion = 1,
            StorageLayoutFingerprint = layout.Fingerprint,
            Failures = [],
        };

        stores.Runs.Add(run);
        stores.Snapshots[run.RunId] = Items(1);
        stores.Allocations[run.RunId] = Allocations();
        stores.Seasons[run.RunId] = [new() { SonarrId = 1, SeasonNumber = 1, PolicyVersion = 1 }];

        var overview = await Query(stores,
                layout,
                Measuring(Available("disk_a", "fs-a", 0, 10_000, Now),
                    Available("disk_b", "fs-b", 0, 10_000, Now),
                    Available("disk_c", "fs-c", 0, 10_000, Now)))
            .GetOverviewAsync();

        Assert.False(overview.SeasonRecommendations.IsAvailable);
        Assert.Equal(StorageVolumeMode.SeasonPreviewUnavailableReason, overview.SeasonRecommendations.UnavailableReason);
    }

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

    private static TvStorageRecommendationWorkflow Workflow(
        StorageLayout layout,
        TvMemoryStores stores,
        IStorageVolumeMeasurementService measurements) =>
        new(new ThrowingTvMeasurement(new InvalidOperationException("Volume mode never reads the single TV path.")),
            stores,
            stores,
            new FrozenClock(Now),
            layout,
            measurements);

    private static TvRankingQueryService Query(
        TvMemoryStores stores,
        StorageLayout layout,
        IStorageVolumeMeasurementService measurements) =>
        new(stores,
            stores,
            Workflow(layout, stores, measurements),
            new NoScheduler(),
            new FakeSeerrRequestHistoryProvider(),
            new SeerrRequesterDirectory(),
            layout);

    private static TvRankingItem[] Items(params int[] sonarrIds)
    {
        var items = sonarrIds
            .Select(TvTestData.Item)
            .ToArray();

        // Preconditions: each item is recommendable on its own and stores exactly one file of known size.
        Assert.All(items, item => Assert.True(item.CanRecommend));
        Assert.All(items, item => Assert.Equal(SeriesBytes, item.StoredBytes));

        return items;
    }

    private static Dictionary<int, StorageAllocation> Allocations() =>
        new()
        {
            [1] = On("disk_b"),
            [2] = On("disk_b"),
            [3] = On("disk_c"),
            [5] = On("disk_c"),
        };

    private static StorageAllocation On(string volume) =>
        StorageAllocation.Allocated(Name(volume));

    private static StorageAllocation Not(StorageAllocationCode code) =>
        StorageAllocation.NotAllocated(code);

    /// <summary>The page-facing invariant of volume mode: no single preview, so nothing can bulk delete from it.</summary>
    private static void AssertNoSinglePreview(TvStorageRecommendation recommendation)
    {
        Assert.False(recommendation.IsAvailable);
        Assert.Empty(recommendation.Items);
        Assert.Null(recommendation.CurrentFreeBytes);
        Assert.Null(recommendation.StorageTotalBytes);
        Assert.Equal(0, recommendation.TotalReclaimedBytes);
    }

    private static void AssertWithheld(TvStorageRecommendation recommendation, string expectedReason)
    {
        AssertNoSinglePreview(recommendation);
        Assert.False(recommendation.IsPerVolume);
        Assert.Empty(recommendation.Volumes);
        Assert.Empty(recommendation.Unallocated);
        Assert.Equal(expectedReason, recommendation.UnavailableReason);
    }

    private sealed class FixedGatherer(TvGatheringResult result) : ITvRankingInputGatherer
    {
        public Task<TvGatheringResult> GatherAsync(
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class FixedTvMeasurement(StorageMeasurement? measurement) : ITvStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(measurement);
    }

    private sealed class ThrowingTvMeasurement(Exception exception) : ITvStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<StorageMeasurement?>(exception);
    }

    private sealed class NoScheduler : IRankingScheduler
    {
        public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
