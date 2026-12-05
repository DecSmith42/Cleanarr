using Cleanarr.Application.Ranking;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Ranking;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Application.Tests.Storage;

public sealed class StorageOverviewServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private const string Fingerprint = "layout-fingerprint";

    // ---- Rule 1: one measurement, one set, both workflows; legacy never measures ----

    [Fact]
    public async Task GetAsync_InVolumeMode_MeasuresOnceAndPassesTheSameSetToBothWorkflows()
    {
        var measurements = Measuring(Available("disk_x", "id-x", 1_000), Available("disk_y", "id-y", 2_000));

        var subject = Create(SharedLayout(),
            measurements,
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x", Reclaiming(100))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_y", 50)],
            });

        var overview = await subject.Service.GetAsync();

        Assert.True(overview.IsVolumeMode);
        Assert.Equal(1, measurements.Calls);
        Assert.NotNull(subject.Movie.ReceivedSet);
        Assert.Same(subject.Movie.ReceivedSet, subject.Tv.ReceivedSet);
        Assert.Equal(1, subject.Movie.SetCalls);
        Assert.Equal(1, subject.Tv.SetCalls);
        Assert.Equal(0, subject.Movie.LegacyCalls);
        Assert.Equal(0, subject.Tv.LegacyCalls);
        Assert.Null(overview.LegacyMovie);
        Assert.Null(overview.LegacyTv);
    }

    [Fact]
    public async Task GetAsync_InVolumeMode_PassesTheLatestCompletedTvRunsFingerprintAndAllocationsToTheTvWorkflow()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "id-x", 1_000)),
            StorageRecommendationOutcome.PerVolume([], []),
            new()
            {
                IsPerVolume = true,
            });

        await subject.Service.GetAsync();

        var context = Assert.IsType<TvStorageRunContext>(subject.Tv.ReceivedContext);
        Assert.Equal(Fingerprint, context.StorageLayoutFingerprint);
        Assert.Same(subject.TvAllocations, context.Allocations);
        Assert.Same(subject.TvSnapshots, subject.Tv.ReceivedSnapshots);
    }

    [Fact]
    public async Task GetAsync_InLegacyMode_NeverMeasuresAndUsesTheLegacyOverloads()
    {
        var subject = Create(StorageLayout.Empty,
            new ForbiddenVolumeMeasurementService(),
            StorageRecommendationOutcome.Available(new()
            {
                GeneratedAtUtc = Now,
                CurrentFreeBytes = 100,
                FreeSpaceBufferBytes = 150,
                StorageTotalBytes = 1_000,
                Items = [Item(40), Item(90)],
            }),
            new()
            {
                IsAvailable = true,
                CurrentFreeBytes = 200,
                StorageTotalBytes = 2_000,
                TargetFreeBytes = 300,
                TotalReclaimedBytes = 70,
                TargetSatisfied = true,
            });

        var overview = await subject.Service.GetAsync();

        Assert.False(overview.IsVolumeMode);
        Assert.Empty(overview.Rows);
        Assert.Equal(1, subject.Movie.LegacyCalls);
        Assert.Equal(1, subject.Tv.LegacyCalls);
        Assert.Equal(0, subject.Movie.SetCalls);
        Assert.Equal(0, subject.Tv.SetCalls);

        var movie = Assert.IsType<StorageOverviewPreview>(overview.LegacyMovie);
        Assert.Equal(StorageOverviewPreviewState.Available, movie.State);
        Assert.Equal(90, movie.ReclaimBytes);
        Assert.Equal(2, movie.ItemCount);
        Assert.Equal(150, movie.BufferBytes);
        Assert.True(movie.MeetsBuffer);
        Assert.Equal(100, movie.FreeBytes);
        Assert.Equal(1_000, movie.TotalBytes);

        var tv = Assert.IsType<StorageOverviewPreview>(overview.LegacyTv);
        Assert.Equal(StorageOverviewPreviewState.Available, tv.State);
        Assert.Equal(70, tv.ReclaimBytes);
        Assert.Equal(300, tv.BufferBytes);
        Assert.True(tv.MeetsBuffer);
        Assert.Equal(200, tv.FreeBytes);
        Assert.Equal(2_000, tv.TotalBytes);
    }

    [Fact]
    public async Task GetAsync_InLegacyMode_WithholdsAWithheldMoviePreviewWithItsReason()
    {
        var subject = Create(StorageLayout.Empty,
            new ForbiddenVolumeMeasurementService(),
            StorageRecommendationOutcome.RankingOutdated("Ranking outdated."),
            new()
            {
                UnavailableReason = "TV withheld.",
            });

        var overview = await subject.Service.GetAsync();

        Assert.Equal(StorageOverviewPreviewState.Withheld, overview.LegacyMovie!.State);
        Assert.Equal("Ranking outdated.", overview.LegacyMovie.WithheldReason);
        Assert.Equal(StorageOverviewPreviewState.Withheld, overview.LegacyTv!.State);
        Assert.Equal("TV withheld.", overview.LegacyTv.WithheldReason);
    }

    // ---- Rule 2: the combined figure ----

    [Fact]
    public async Task GetAsync_WhenBothPreviewsAreAvailableForAGroup_CombinesFreeOnceWithBothReclaims()
    {
        // disk_x and disk_y share one identity, so they form one group named "disk_x + disk_y" whose free bytes are
        // its first member's figure, counted once.
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "same", 1_000), Available("disk_y", "same", 1_000)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x + disk_y", Reclaiming(100, 300))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_x + disk_y", 70)],
            });

        var overview = await subject.Service.GetAsync();

        var row = Assert.Single(overview.Rows);
        Assert.Equal("disk_x + disk_y", row.GroupName);
        Assert.Equal(StorageOverviewPreviewState.Available, row.Movie.State);
        Assert.Equal(300, row.Movie.ReclaimBytes);
        Assert.Equal(StorageOverviewPreviewState.Available, row.Tv.State);
        Assert.Equal(70, row.Tv.ReclaimBytes);
        Assert.Equal(1_000 + 300 + 70, row.CombinedFreeBytes);
        Assert.Null(row.NotCombinedReason);
    }

    // ---- Rule 3: a withheld preview gives no combined figure ----

    [Fact]
    public async Task GetAsync_WhenTheMoviePreviewIsWithheldForTheGroup_HasNoCombinedFigure()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "same", 1_000), Available("disk_y", "same", 1_000)),
            StorageRecommendationOutcome.PerVolume([WithheldMovieGroup("disk_x + disk_y", StorageVolumeStatus.Stale)],
                []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_x + disk_y", 70)],
            });

        var overview = await subject.Service.GetAsync();

        var row = Assert.Single(overview.Rows);
        Assert.Equal(StorageOverviewPreviewState.Withheld, row.Movie.State);
        Assert.Equal(StorageVolumeDisplay.WithheldMessage(StorageVolumeStatus.Stale, StorageVolumeFailureCategory.Stale),
            row.Movie.WithheldReason);
        Assert.Equal(StorageOverviewPreviewState.Available, row.Tv.State);
        Assert.Null(row.CombinedFreeBytes);
        Assert.Equal(StorageOverviewText.MovieWithheld, row.NotCombinedReason);
    }

    [Fact]
    public async Task GetAsync_WhenTheTvPreviewIsWithheldForTheGroup_HasNoCombinedFigure()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "same", 1_000), Available("disk_y", "same", 1_000)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x + disk_y", Reclaiming(100))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [WithheldTvGroup("disk_x + disk_y", StorageVolumeStatus.Stale)],
            });

        var overview = await subject.Service.GetAsync();

        var row = Assert.Single(overview.Rows);
        Assert.Equal(StorageOverviewPreviewState.Available, row.Movie.State);
        Assert.Equal(StorageOverviewPreviewState.Withheld, row.Tv.State);
        Assert.Null(row.CombinedFreeBytes);
        Assert.Equal(StorageOverviewText.TvWithheld, row.NotCombinedReason);
    }

    // ---- Rule 4: library-level withholding ----

    [Fact]
    public async Task GetAsync_WhenTheMovieLibraryIsWithheld_PutsItsReasonOnEveryRadarrMappedRowAndCombinesNothing()
    {
        // ThreeVolumes: Radarr maps disk_a and disk_b; Sonarr maps disk_b and disk_c.
        var subject = Create(VolumeRunLayouts.ThreeVolumes(),
            Measuring(Available("disk_a", "id-a", 1_000), Available("disk_b", "id-b", 2_000),
                Available("disk_c", "id-c", 3_000)),
            StorageRecommendationOutcome.RankingOutdated("The ranking is outdated."),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_b", 70), TvGroup("disk_c", 80)],
            });

        var overview = await subject.Service.GetAsync();

        Assert.Equal(["disk_a", "disk_b", "disk_c"], overview.Rows.Select(row => row.GroupName));

        foreach (var row in overview.Rows.Where(row => row.GroupName is "disk_a" or "disk_b"))
        {
            Assert.Equal(StorageOverviewPreviewState.Withheld, row.Movie.State);
            Assert.Equal("The ranking is outdated.", row.Movie.WithheldReason);
        }

        var diskC = overview.Rows.Single(row => row.GroupName == "disk_c");
        Assert.Equal(StorageOverviewPreviewState.NotMapped, diskC.Movie.State);

        Assert.All(overview.Rows, row => Assert.Null(row.CombinedFreeBytes));

        Assert.Equal(StorageOverviewText.MovieWithheld,
            overview
                .Rows.Single(row => row.GroupName == "disk_b")
                .NotCombinedReason);
    }

    // ---- Rule 5: the dash rule is decided from the layout ----

    [Fact]
    public async Task GetAsync_ForAGroupOnlySonarrMaps_ShowsTheMovieLibraryAsNotMapped()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "id-x", 1_000), Available("disk_y", "id-y", 2_000),
                Available("disk_z", "id-z", 3_000)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x", Reclaiming(10))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_y", 20)],
            });

        var overview = await subject.Service.GetAsync();

        var row = overview.Rows.Single(r => r.GroupName == "disk_y");
        Assert.Equal(StorageOverviewPreviewState.NotMapped, row.Movie.State);
        Assert.Null(row.Movie.WithheldReason);
        Assert.Equal(StorageOverviewPreviewState.Available, row.Tv.State);
        Assert.Null(row.CombinedFreeBytes);
        Assert.Equal(StorageOverviewText.OneLibraryMapped, row.NotCombinedReason);

        var radarrOnly = overview.Rows.Single(r => r.GroupName == "disk_x");
        Assert.Equal(StorageOverviewPreviewState.NotMapped, radarrOnly.Tv.State);
        Assert.Equal(StorageOverviewText.OneLibraryMapped, radarrOnly.NotCombinedReason);
    }

    [Fact]
    public async Task GetAsync_ForAGroupNeitherLibraryMaps_ShowsBothAsNotMapped()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "id-x", 1_000), Available("disk_y", "id-y", 2_000),
                Available("disk_z", "id-z", 3_000)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x", Reclaiming(10))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_y", 20)],
            });

        var overview = await subject.Service.GetAsync();

        var row = overview.Rows.Single(r => r.GroupName == "disk_z");
        Assert.Equal(StorageOverviewPreviewState.NotMapped, row.Movie.State);
        Assert.Equal(StorageOverviewPreviewState.NotMapped, row.Tv.State);
        Assert.Null(row.CombinedFreeBytes);
        Assert.Equal(StorageOverviewText.NoLibraryMapped, row.NotCombinedReason);
    }

    [Fact]
    public async Task GetAsync_ForARadarrMappedGroupMissingFromAnEmptyPerVolumeOutcome_WithholdsWithNoMovieRanking()
    {
        // No snapshots and no entries: the group is mapped by the layout, so it is withheld, never "not mapped".
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "id-x", 1_000), Available("disk_y", "id-y", 2_000)),
            StorageRecommendationOutcome.PerVolume([], []),
            new()
            {
                IsPerVolume = true,
            });

        var overview = await subject.Service.GetAsync();

        var row = overview.Rows.Single(r => r.GroupName == "disk_x");
        Assert.Equal(StorageOverviewPreviewState.Withheld, row.Movie.State);
        Assert.Equal(StorageOverviewText.NoMovieRanking, row.Movie.WithheldReason);

        var tvRow = overview.Rows.Single(r => r.GroupName == "disk_y");
        Assert.Equal(StorageOverviewPreviewState.Withheld, tvRow.Tv.State);
        Assert.Equal(StorageOverviewText.NoTvPreview, tvRow.Tv.WithheldReason);
    }

    [Fact]
    public async Task GetAsync_ForARadarrMappedGroupMissingFromAPerVolumeOutcomeWithSnapshots_WithholdsWithNoMoviePreview()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "id-x", 1_000)),
            StorageRecommendationOutcome.PerVolume([], []),
            new()
            {
                IsPerVolume = true,
            },
            [Snapshot()]);

        var overview = await subject.Service.GetAsync();

        var row = Assert.Single(overview.Rows);
        Assert.Equal(StorageOverviewPreviewState.Withheld, row.Movie.State);
        Assert.Equal(StorageOverviewText.NoMoviePreview, row.Movie.WithheldReason);
        Assert.Null(row.CombinedFreeBytes);
    }

    // ---- Rule 6: a volume that formed no group ----

    [Fact]
    public async Task GetAsync_ForAVolumeThatIsNotAvailable_ListsItOnItsOwnRowWithItsStatusAndNoCombinedFigure()
    {
        var failed = VolumeRunLayouts.Withheld("disk_b", StorageVolumeStatus.Failed,
            StorageVolumeFailureCategory.MeasurementFailed);

        var subject = Create(VolumeRunLayouts.ThreeVolumes(),
            Measuring(Available("disk_a", "id-a", 1_000), failed, Available("disk_c", "id-c", 3_000)),
            StorageRecommendationOutcome.PerVolume([
                MovieGroup("disk_a", Reclaiming(10)),
                WithheldMovieGroup("disk_b", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
            ], []),
            new()
            {
                IsPerVolume = true,
                Volumes =
                [
                    WithheldTvGroup("disk_b", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
                    TvGroup("disk_c", 30),
                ],
            });

        var overview = await subject.Service.GetAsync();

        Assert.Equal(["disk_a", "disk_b", "disk_c"], overview.Rows.Select(row => row.GroupName));

        var row = overview.Rows.Single(r => r.GroupName == "disk_b");
        Assert.Equal(StorageVolumeStatus.Failed, row.Status);
        Assert.Equal(StorageVolumeFailureCategory.MeasurementFailed, row.FailureCategory);
        Assert.Equal([VolumeRunLayouts.Name("disk_b")], row.Members);
        Assert.Null(row.FreeBytes);
        Assert.Null(row.TotalBytes);
        Assert.Null(row.AsOfUtc);

        var expected = StorageVolumeDisplay.WithheldMessage(StorageVolumeStatus.Failed,
            StorageVolumeFailureCategory.MeasurementFailed);

        Assert.Equal(StorageOverviewPreviewState.Withheld, row.Movie.State);
        Assert.Equal(expected, row.Movie.WithheldReason);
        Assert.Equal(StorageOverviewPreviewState.Withheld, row.Tv.State);
        Assert.Equal(expected, row.Tv.WithheldReason);
        Assert.Null(row.CombinedFreeBytes);
        Assert.Equal(StorageOverviewText.MovieWithheld, row.NotCombinedReason);

        Assert.Equal(StorageVolumeStatus.Available,
            overview
                .Rows.Single(r => r.GroupName == "disk_a")
                .Status);
    }

    // ---- Rule 7: saturation ----

    [Fact]
    public async Task GetAsync_WhenTheFiguresWouldOverflow_SaturatesTheCombinedFigureAtLongMaxValue()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "same", long.MaxValue - 10), Available("disk_y", "same", long.MaxValue - 10)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x + disk_y", Reclaiming(long.MaxValue - 5))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_x + disk_y", long.MaxValue - 1)],
            });

        var overview = await subject.Service.GetAsync();

        var row = Assert.Single(overview.Rows);
        Assert.Equal(long.MaxValue, row.CombinedFreeBytes);
        Assert.Null(row.NotCombinedReason);
    }

    [Fact]
    public async Task GetAsync_WhenOnlyTheLastAdditionWouldOverflow_StillSaturates()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "same", 100), Available("disk_y", "same", 100)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x + disk_y", Reclaiming(long.MaxValue - 100))],
                []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_x + disk_y", 1)],
            });

        var overview = await subject.Service.GetAsync();

        Assert.Equal(long.MaxValue, Assert.Single(overview.Rows).CombinedFreeBytes);
    }

    // ---- Rule 8: never across groups ----

    [Fact]
    public async Task GetAsync_WithMovieAvailableOnOneGroupAndTvOnAnother_CombinesNeitherRow()
    {
        var subject = Create(BothMapBothLayout(),
            Measuring(Available("disk_p", "id-p", 1_000), Available("disk_q", "id-q", 2_000)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_p", Reclaiming(100))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_q", 200)],
            });

        var overview = await subject.Service.GetAsync();

        Assert.Equal(2, overview.Rows.Count);
        Assert.All(overview.Rows, row => Assert.Null(row.CombinedFreeBytes));

        var p = overview.Rows.Single(row => row.GroupName == "disk_p");
        Assert.Equal(StorageOverviewPreviewState.Available, p.Movie.State);
        Assert.Equal(StorageOverviewPreviewState.Withheld, p.Tv.State);
        Assert.Equal(StorageOverviewText.TvWithheld, p.NotCombinedReason);

        var q = overview.Rows.Single(row => row.GroupName == "disk_q");
        Assert.Equal(StorageOverviewPreviewState.Withheld, q.Movie.State);
        Assert.Equal(StorageOverviewPreviewState.Available, q.Tv.State);
        Assert.Equal(StorageOverviewText.MovieWithheld, q.NotCombinedReason);
    }

    // ---- Rule 9: no completed TV run ----

    [Fact]
    public async Task GetAsync_InVolumeModeWithNoCompletedTvRun_WithholdsTheTvPreviewWithoutCallingTheTvWorkflow()
    {
        var subject = Create(SharedLayout(),
            Measuring(Available("disk_x", "same", 1_000), Available("disk_y", "same", 1_000)),
            StorageRecommendationOutcome.PerVolume([MovieGroup("disk_x + disk_y", Reclaiming(100))], []),
            new()
            {
                IsPerVolume = true,
                Volumes = [TvGroup("disk_x + disk_y", 70)],
            },
            hasCompletedTvRun: false);

        var overview = await subject.Service.GetAsync();

        var row = Assert.Single(overview.Rows);
        Assert.Equal(StorageOverviewPreviewState.Withheld, row.Tv.State);
        Assert.Equal(StorageOverviewText.NoTvRanking, row.Tv.WithheldReason);
        Assert.Null(row.CombinedFreeBytes);
        Assert.Equal(StorageOverviewText.TvWithheld, row.NotCombinedReason);
        Assert.Equal(0, subject.Tv.SetCalls);
        Assert.Equal(0, subject.Tv.LegacyCalls);
    }

    [Fact]
    public async Task GetAsync_InLegacyModeWithNoCompletedTvRun_WithholdsTheTvPreviewWithoutCallingTheTvWorkflow()
    {
        var subject = Create(StorageLayout.Empty,
            new ForbiddenVolumeMeasurementService(),
            StorageRecommendationOutcome.Unavailable(),
            new()
            {
                IsAvailable = true,
            },
            hasCompletedTvRun: false);

        var overview = await subject.Service.GetAsync();

        Assert.Equal(StorageOverviewPreviewState.Withheld, overview.LegacyTv!.State);
        Assert.Equal(StorageOverviewText.NoTvRanking, overview.LegacyTv.WithheldReason);
        Assert.Equal(0, subject.Tv.LegacyCalls);
        Assert.Equal(0, subject.Tv.SetCalls);
    }

    // ---- The service has no destructive member ----

    [Fact]
    public void StorageOverviewServiceInterface_ExposesOnlyGetAsync()
    {
        var method = Assert.Single(typeof(IStorageOverviewService).GetMethods());

        Assert.Equal(nameof(IStorageOverviewService.GetAsync), method.Name);
    }

    // ---- Helpers ----

    private static Subject Create(
        StorageLayout layout,
        IStorageVolumeMeasurementService measurements,
        StorageRecommendationOutcome movie,
        TvStorageRecommendation tv,
        IReadOnlyList<RankingSnapshot>? snapshots = null,
        bool hasCompletedTvRun = true)
    {
        var movieWorkflow = new FakeMovieWorkflow(movie);
        var tvWorkflow = new FakeTvWorkflow(tv);
        var stores = new TvMemoryStores();
        IReadOnlyList<TvRankingItem> tvSnapshots = [];

        IReadOnlyDictionary<int, StorageAllocation> tvAllocations = new Dictionary<int, StorageAllocation>
        {
            [7] = StorageAllocation.Allocated(StorageVolumeName.Create("disk_x")),
        };

        if (hasCompletedTvRun)
        {
            var runId = Guid.NewGuid();

            stores.Runs.Add(new()
            {
                RunId = runId,
                StartedUtc = Now,
                CompletedUtc = Now,
                Status = RankingRunStatus.Completed,
                PolicyVersion = 1,
                StorageLayoutFingerprint = Fingerprint,
                Failures = [],
            });

            stores.Snapshots[runId] = tvSnapshots;
            stores.Allocations[runId] = tvAllocations;
        }

        var service = new StorageOverviewService(layout,
            measurements,
            new FakeSnapshotStore(snapshots ?? []),
            movieWorkflow,
            stores,
            stores,
            tvWorkflow);

        return new(service, movieWorkflow, tvWorkflow, tvSnapshots, tvAllocations);
    }

    private static FixedVolumeMeasurementService Measuring(params StorageVolumeMeasurementEntry[] entries) =>
        VolumeRunLayouts.Measuring(entries);

    private static StorageVolumeMeasurementEntry Available(string volume, string identity, long freeBytes) =>
        VolumeRunLayouts.Available(volume, identity, freeBytes, long.MaxValue, Now);

    private static StorageRecommendationItem Item(long cumulative) =>
        new()
        {
            Movie = new()
            {
                TmdbId = 1,
            },
            ReclaimableBytes = 1,
            CumulativeReclaimedBytes = cumulative,
            Score = new()
            {
                Contributions = [],
                PolicyVersion = 1,
                CalculatedAtUtc = Now,
            },
        };

    private static StorageRecommendationSet Reclaiming(params long[] cumulative) =>
        new()
        {
            GeneratedAtUtc = Now,
            CurrentFreeBytes = 0,
            FreeSpaceBufferBytes = 1,
            Items = [.. cumulative.Select(Item)],
        };

    private static VolumeGroupRecommendation MovieGroup(string groupName, StorageRecommendationSet set) =>
        new()
        {
            GroupName = groupName,
            Members = Members(groupName),
            Status = StorageVolumeStatus.Available,
            Set = set,
        };

    private static VolumeGroupRecommendation WithheldMovieGroup(
        string groupName,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory? category = null) =>
        new()
        {
            GroupName = groupName,
            Members = Members(groupName),
            Status = status,
            FailureCategory = category ?? StorageVolumeFailureCategory.Stale,
        };

    private static TvVolumeGroupRecommendation TvGroup(string groupName, long reclaimed) =>
        new()
        {
            GroupName = groupName,
            Members = Members(groupName),
            Status = StorageVolumeStatus.Available,
            TotalReclaimedBytes = reclaimed,
        };

    private static TvVolumeGroupRecommendation WithheldTvGroup(
        string groupName,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory? category = null) =>
        new()
        {
            GroupName = groupName,
            Members = Members(groupName),
            Status = status,
            FailureCategory = category ?? StorageVolumeFailureCategory.Stale,
        };

    private static IReadOnlyList<StorageVolumeName> Members(string groupName) =>
        [
            .. groupName
                .Split(StorageVolumeMeasurementSet.GroupNameSeparator)
                .Select(StorageVolumeName.Create),
        ];

    private static RankingSnapshot Snapshot() =>
        new()
        {
            RunId = Guid.NewGuid(),
            Movie = new()
            {
                TmdbId = 1,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = new()
            {
                Contributions = [],
                PolicyVersion = 1,
                CalculatedAtUtc = Now,
            },
            ReclaimableBytes = 500,
            DistinctViewersInLookback = 1,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = Now,
        };

    /// <summary>
    ///     Three volumes: Radarr maps <c>disk_x</c>, Sonarr maps <c>disk_y</c>, and neither maps <c>disk_z</c>. Giving
    ///     <c>disk_x</c> and <c>disk_y</c> one identity forms the group <c>disk_x + disk_y</c>, which both libraries map.
    /// </summary>
    private static StorageLayout SharedLayout() =>
        new([Volume("disk_x"), Volume("disk_y"), Volume("disk_z")],
        [
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_x"),
            Mapping(StorageSource.Sonarr, "/remote/tv", "disk_y"),
        ]);

    /// <summary>Two volumes that both libraries map.</summary>
    private static StorageLayout BothMapBothLayout() =>
        new([Volume("disk_p"), Volume("disk_q")],
        [
            Mapping(StorageSource.Radarr, "/remote/movies-p", "disk_p"),
            Mapping(StorageSource.Radarr, "/remote/movies-q", "disk_q"),
            Mapping(StorageSource.Sonarr, "/remote/tv-p", "disk_p"),
            Mapping(StorageSource.Sonarr, "/remote/tv-q", "disk_q"),
        ]);

    private static StorageVolume Volume(string name) =>
        new(StorageVolumeName.Create(name), $"/media/{name}");

    private static StoragePathMapping Mapping(StorageSource source, string remotePath, string volume)
    {
        Assert.True(RemotePathPrefix.TryParse(remotePath, out var prefix));

        return new(source, prefix!, StorageVolumeName.Create(volume));
    }

    private sealed record Subject(
        StorageOverviewService Service,
        FakeMovieWorkflow Movie,
        FakeTvWorkflow Tv,
        IReadOnlyList<TvRankingItem> TvSnapshots,
        IReadOnlyDictionary<int, StorageAllocation> TvAllocations);

    private sealed class FakeMovieWorkflow(StorageRecommendationOutcome outcome) : IStorageRecommendationWorkflow
    {
        public StorageVolumeMeasurementSet? ReceivedSet { get; private set; }

        public int SetCalls { get; private set; }

        public int LegacyCalls { get; private set; }

        public Task<StorageRecommendationOutcome> RecommendAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<StorageRecommendationOutcome> RecommendAsync(
            IReadOnlyList<RankingSnapshot> snapshots,
            CancellationToken cancellationToken = default)
        {
            LegacyCalls++;

            return Task.FromResult(outcome);
        }

        public Task<StorageRecommendationOutcome> RecommendAsync(
            IReadOnlyList<RankingSnapshot> snapshots,
            StorageVolumeMeasurementSet measurements,
            CancellationToken cancellationToken = default)
        {
            SetCalls++;
            ReceivedSet = measurements;

            return Task.FromResult(outcome);
        }
    }

    private sealed class FakeTvWorkflow(TvStorageRecommendation recommendation) : ITvStorageRecommendationWorkflow
    {
        public StorageVolumeMeasurementSet? ReceivedSet { get; private set; }

        public TvStorageRunContext? ReceivedContext { get; private set; }

        public IReadOnlyList<TvRankingItem>? ReceivedSnapshots { get; private set; }

        public int SetCalls { get; private set; }

        public int LegacyCalls { get; private set; }

        public Task<TvStorageRecommendation> RecommendAsync(
            IReadOnlyList<TvRankingItem> snapshots,
            TvPolicySettings policy,
            CancellationToken cancellationToken = default)
        {
            LegacyCalls++;
            ReceivedSnapshots = snapshots;

            return Task.FromResult(recommendation);
        }

        public Task<TvStorageRecommendation> RecommendAsync(
            IReadOnlyList<TvRankingItem> snapshots,
            TvPolicySettings policy,
            TvStorageRunContext run,
            StorageVolumeMeasurementSet? measurements,
            CancellationToken cancellationToken = default)
        {
            SetCalls++;
            ReceivedSnapshots = snapshots;
            ReceivedContext = run;
            ReceivedSet = measurements;

            return Task.FromResult(recommendation);
        }

        public Task<TvSeasonStorageRecommendation> RecommendSeasonsAsync(
            IReadOnlyList<TvSeasonRankingItem> seasons,
            IReadOnlyList<TvRankingItem> snapshots,
            TvPolicySettings policy,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSnapshotStore(IReadOnlyList<RankingSnapshot> snapshots) : IRankingSnapshotStore
    {
        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            IReadOnlyDictionary<int, StorageAllocation> allocations,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshotsToSave,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots);

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
