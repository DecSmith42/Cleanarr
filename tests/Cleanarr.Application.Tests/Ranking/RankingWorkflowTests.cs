using Cleanarr.Application.Correlation;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Requests;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Tests.Storage;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Time;
using static Cleanarr.Application.Tests.Storage.VolumeModeLayouts;

namespace Cleanarr.Application.Tests.Ranking;

public sealed class RankingWorkflowTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly RankingRunSourceFailure TautulliFailure = new()
    {
        Source = RankingInputGatherer.SourceNames.Tautulli,
        ErrorMessage = "Tautulli is unreachable.",
        OccurredUtc = Now,
    };

    [Fact]
    public async Task RunAsync_WhenStorageCannotBeMeasured_CompletesTheRunAndRecordsTheStorageFailure()
    {
        var runStore = new RecordingRunStore();
        var snapshotStore = new RecordingSnapshotStore();

        var workflow = CreateWorkflow(new ThrowingMeasurementProvider(new IOException("The volume is not ready.")),
            snapshotStore,
            runStore);

        await workflow.RunAsync();

        Assert.True(snapshotStore.Saved);
        Assert.False(runStore.FailRunCalled);
        Assert.True(runStore.CompleteRunCalled);
        Assert.Null(runStore.StorageFreeBytes);
        Assert.Null(runStore.StorageTotalBytes);
        Assert.Null(runStore.RecommendationItemCount);
        Assert.Null(runStore.RecommendationTotalReclaimedBytes);

        Assert.Collection(runStore.Failures,
            failure => Assert.Same(TautulliFailure, failure),
            failure =>
            {
                Assert.Equal(StorageSourceNames.Storage, failure.Source);
                Assert.Equal("The configured storage volume could not be measured.", failure.ErrorMessage);
                Assert.Equal(Now, failure.OccurredUtc);
            });
    }

    [Fact]
    public async Task RunAsync_InAContainer_WhenTheStoragePathIsOutsideEveryMount_RecordsTheStorageFailure()
    {
        var runStore = new RecordingRunStore();
        var snapshotStore = new RecordingSnapshotStore();

        var provider = new FileSystemStorageMeasurementProvider("/media",
            new ContainerRootOnlyVolumeSource(),
            new FrozenClock(Now));

        var workflow = CreateWorkflow(provider,
            snapshotStore,
            runStore);

        await workflow.RunAsync();

        Assert.True(snapshotStore.Saved);
        Assert.True(runStore.CompleteRunCalled);
        Assert.False(runStore.FailRunCalled);
        Assert.Null(runStore.StorageFreeBytes);
        Assert.Null(runStore.StorageTotalBytes);
        Assert.Null(runStore.RecommendationItemCount);
        Assert.Null(runStore.RecommendationTotalReclaimedBytes);

        Assert.Collection(runStore.Failures,
            failure => Assert.Same(TautulliFailure, failure),
            failure =>
            {
                Assert.Equal(StorageSourceNames.Storage, failure.Source);
                Assert.Equal("The configured storage path is not on a mounted volume.", failure.ErrorMessage);
            });
    }

    [Fact]
    public async Task RunAsync_WhenStorageIsMeasured_RecordsTheMeasurementWithoutAStorageFailure()
    {
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(new()
            {
                FreeBytes = 250,
                TotalBytes = 1_000,
                AsOfUtc = Now,
            }),
            new RecordingSnapshotStore(),
            runStore);

        await workflow.RunAsync();

        Assert.True(runStore.CompleteRunCalled);
        Assert.Equal(250, runStore.StorageFreeBytes);
        Assert.Equal(1_000, runStore.StorageTotalBytes);
        Assert.Equal(0, runStore.RecommendationItemCount);
        Assert.Equal([TautulliFailure], runStore.Failures);
    }

    [Fact]
    public async Task RunAsync_WhenCancelledDuringMeasurement_FailsTheRun()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new ThrowingMeasurementProvider(new OperationCanceledException(cancellation.Token)),
            new RecordingSnapshotStore(),
            runStore);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workflow.RunAsync(cancellation.Token));

        Assert.True(runStore.FailRunCalled);
        Assert.False(runStore.CompleteRunCalled);
        Assert.Equal("Ranking run was cancelled.", Assert.Single(runStore.Failures).ErrorMessage);
    }

    [Fact]
    public async Task RunAsync_WhenACallTimesOutWithoutCancellation_FailsWithTheRealCauseRatherThanCancelled()
    {
        var runStore = new RecordingRunStore();

        // What HttpClient throws when its own timeout elapses while the run's token is still live.
        var workflow = CreateWorkflow(new ThrowingMeasurementProvider(new TaskCanceledException("Synthetic timeout.")),
            new RecordingSnapshotStore(),
            runStore);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workflow.RunAsync());

        Assert.True(runStore.FailRunCalled);
        Assert.Equal("Synthetic timeout.", Assert.Single(runStore.Failures).ErrorMessage);
    }

    [Fact]
    public async Task RunAsync_CopiesSeerrRequestsToSnapshotsAndFillsTheDirectoryOnCompletion()
    {
        var snapshotStore = new RecordingSnapshotStore();
        var directory = new SeerrRequesterDirectory();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            snapshotStore,
            new RecordingRunStore(),
            new FakeInputGatherer([
                Candidate(603, new(2, Now.AddDays(-3), Now), new(9, "Synthetic Requester A")),
                Candidate(604, new(0, null, Now), null),
                Candidate(605, null, null),
            ]),
            directory);

        var snapshots = await workflow.RunAsync();

        Assert.Equal(new RequestHistorySummary(2, Now.AddDays(-3), Now), snapshots[0].Requests);
        Assert.Equal(9, snapshots[0].SeerrLatestRequesterId);
        Assert.Equal(0, snapshots[1].Requests!.RequestCount);
        Assert.Null(snapshots[1].SeerrLatestRequesterId);
        Assert.Null(snapshots[2].Requests);
        Assert.Same(snapshots, snapshotStore.Snapshots);

        var runId = snapshots[0].RunId;

        Assert.Equal(new SeerrRequestDisplay(SeerrRequestLibrary.Movies, 603, Now.AddDays(-3), 2, "Synthetic Requester A", 9),
            directory.Find(SeerrRequestLibrary.Movies, runId, 603));

        Assert.Null(directory.Find(SeerrRequestLibrary.Movies, runId, 604));
        Assert.Null(directory.Find(SeerrRequestLibrary.Tv, runId, 603));
    }

    [Fact]
    public async Task RunAsync_WhenTheRunFails_LeavesTheDirectoryUnchanged()
    {
        var directory = new SeerrRequesterDirectory();
        var previousRun = Guid.NewGuid();
        directory.Replace(SeerrRequestLibrary.Movies, previousRun, [new(SeerrRequestLibrary.Movies, 603, Now, 1, null, 1)]);

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            new RecordingRunStore
            {
                ThrowOnComplete = true,
            },
            new FakeInputGatherer([Candidate(603, new(1, Now.AddDays(-1), Now), new(2, null))]),
            directory);

        await Assert.ThrowsAnyAsync<Exception>(() => workflow.RunAsync());

        Assert.NotNull(directory.Find(SeerrRequestLibrary.Movies, previousRun, 603));
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_PersistsOneAllocationPerSnapshotAndTheFingerprint()
    {
        var layout = TwoVolumes();
        var snapshotStore = new RecordingSnapshotStore();
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            snapshotStore,
            runStore,
            new FakeInputGatherer([
                Candidate(701, null, null, new("/remote/movies/Sample Film A (2001)", ["/remote/movies/Sample Film A (2001)/a.mkv"])),
                Candidate(702, null, null, new("/remote/movies-uhd/Sample Film B (2002)", [null])),
                Candidate(703, null, null, new("/remote/elsewhere/Sample Film C (2003)", [])),
                Candidate(704, null, null, null),
                Candidate(705, null, null, new("relative/Sample Film E", [])),
                Candidate(706, null, null, new("/remote/movies/Sample Film F (2006)", ["/remote/movies-uhd/f.mkv"])),
            ]),
            layout: layout);

        await workflow.RunAsync();

        Assert.NotNull(runStore.StartedFingerprint);
        Assert.Equal(layout.Fingerprint, runStore.StartedFingerprint);

        Assert.Equal(new Dictionary<int, StorageAllocation>
            {
                [701] = On("disk_a"),
                [702] = On("disk_b"),
                [703] = Not(StorageAllocationCode.Unmapped),
                [704] = Not(StorageAllocationCode.PathMissing),
                [705] = Not(StorageAllocationCode.PathInvalid),
                [706] = Not(StorageAllocationCode.Inconsistent),
            },
            snapshotStore.Allocations);

        Assert.Equal(snapshotStore.Snapshots.Select(s => s.Movie.TmdbId).Order(), snapshotStore.Allocations!.Keys.Order());

        var allocationFailure = Assert.Single(runStore.Failures, f => f.Source == StorageSourceNames.StorageAllocation);
        Assert.Equal(SourceFailureSeverity.Informational, allocationFailure.Severity);
        Assert.Equal("4 movies could not be assigned to a storage volume.", allocationFailure.ErrorMessage);
        Assert.Equal(Now, allocationFailure.OccurredUtc);

        Assert.DoesNotContain(runStore.Failures,
            f => f.ErrorMessage.Contains('/') || f.ErrorMessage.Contains("Sample Film", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_WithOneUnallocatedMovie_UsesTheSingularMessage()
    {
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([Candidate(701, null, null)]),
            layout: TwoVolumes());

        await workflow.RunAsync();

        Assert.Equal("1 movie could not be assigned to a storage volume.",
            Assert.Single(runStore.Failures, f => f.Source == StorageSourceNames.StorageAllocation).ErrorMessage);
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_WhenEveryMovieIsAllocated_RecordsNoAllocationFailure()
    {
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([Candidate(701, null, null, new("/remote/movies/a", []))]),
            layout: TwoVolumes());

        await workflow.RunAsync();

        Assert.Equal([TautulliFailure], runStore.Failures.Where(failure => failure.Source != StorageSourceNames.Storage));
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_NeverMeasuresOrSelects_SoAnUnallocatedMovieIsNeverRecommended()
    {
        var runStore = new RecordingRunStore();

        var provider = new CountingMeasurementProvider(new()
        {
            FreeBytes = 0,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        });

        var workflow = CreateWorkflow(provider,
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([Candidate(701, null, null, null, 900)]),
            layout: TwoVolumes(),
            selector: new ThrowingSelector());

        await workflow.RunAsync();

        Assert.Equal(0, provider.Calls);
        Assert.True(runStore.CompleteRunCalled);
        Assert.Null(runStore.StorageFreeBytes);
        Assert.Null(runStore.StorageTotalBytes);
        Assert.Null(runStore.RecommendationItemCount);
        Assert.Null(runStore.RecommendationTotalReclaimedBytes);

        Assert.Contains(runStore.Failures,
            f => f is { Source: StorageSourceNames.StorageAllocation, Severity: SourceFailureSeverity.Informational });
    }

    [Fact]
    public async Task RunAsync_InLegacyMode_StoresNoFingerprintAndNoAllocations()
    {
        var snapshotStore = new RecordingSnapshotStore();
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            snapshotStore,
            runStore,
            new FakeInputGatherer([Candidate(701, null, null, new("/remote/movies/a", []))]));

        await workflow.RunAsync();

        Assert.True(runStore.StartCalled);
        Assert.Null(runStore.StartedFingerprint);
        Assert.True(snapshotStore.Saved);
        Assert.Null(snapshotStore.Allocations);
        Assert.DoesNotContain(runStore.Failures, f => f.Source == StorageSourceNames.StorageAllocation);
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_RecordsOneEntryPerConfiguredVolume_WithItsGroupStatusAndOwnCounts()
    {
        var runStore = new RecordingRunStore();

        // disk_a and disk_b share one filesystem, so they form one group; disk_c (Sonarr only) is not mounted.
        var measurements = VolumeRunLayouts.Measuring(VolumeRunLayouts.Available("disk_a", "fs-1", 0, 1_000, Now),
            VolumeRunLayouts.Available("disk_b", "fs-1", 0, 1_000, Now),
            VolumeRunLayouts.Withheld("disk_c", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.NotMounted));

        // The group needs 100 bytes: the selector takes 702 (70, disk_b) and then 701 (60, disk_a), and stops before
        // 704 (50, disk_a). 703 is unmapped, so no group counts it.
        var workflow = CreateWorkflow(new ThrowingMeasurementProvider(new InvalidOperationException("Never legacy.")),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([
                RankableCandidate(701, new("/remote/movies/Sample Film A", []), 60),
                RankableCandidate(702, new("/remote/movies-uhd/Sample Film B", []), 70),
                RankableCandidate(703, new("/remote/elsewhere/Sample Film C", []), 900),
                RankableCandidate(704, new("/remote/movies/Sample Film D", []), 50),
            ]),
            layout: VolumeRunLayouts.ThreeVolumes(),
            volumeMeasurements: measurements);

        var snapshots = await workflow.RunAsync();

        Assert.All(snapshots, snapshot => Assert.True(snapshot.IsRankable));
        Assert.Equal(1, measurements.Calls);
        Assert.True(runStore.CompleteRunCalled);

        Assert.Equal([
                new RunVolumeMeasurement
                {
                    VolumeName = VolumeRunLayouts.Name("disk_a"),
                    GroupName = "disk_a + disk_b",
                    Status = StorageVolumeStatus.Available,
                    FreeBytes = 0,
                    TotalBytes = 1_000,
                    AsOfUtc = Now,
                    RecommendationItemCount = 1,
                    RecommendationReclaimedBytes = 60,
                },
                new RunVolumeMeasurement
                {
                    VolumeName = VolumeRunLayouts.Name("disk_b"),
                    GroupName = "disk_a + disk_b",
                    Status = StorageVolumeStatus.Available,
                    FreeBytes = 0,
                    TotalBytes = 1_000,
                    AsOfUtc = Now,
                    RecommendationItemCount = 1,
                    RecommendationReclaimedBytes = 70,
                },
                new RunVolumeMeasurement
                {
                    VolumeName = VolumeRunLayouts.Name("disk_c"),
                    Status = StorageVolumeStatus.Failed,
                    FailureCategory = StorageVolumeFailureCategory.NotMounted,
                },
            ],
            runStore.VolumeMeasurements);

        // The legacy single-figure columns stay null in volume mode.
        Assert.Null(runStore.StorageFreeBytes);
        Assert.Null(runStore.StorageTotalBytes);
        Assert.Null(runStore.RecommendationItemCount);
        Assert.Null(runStore.RecommendationTotalReclaimedBytes);

        var storage = Assert.Single(runStore.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal("Storage volume 'disk_c' is not on a mounted volume.", storage.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Informational, storage.Severity);
        Assert.Equal(Now, storage.OccurredUtc);
    }

    [Theory]
    [InlineData(StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady,
        "Storage volume 'disk_b' is not ready.")]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed,
        "Storage volume 'disk_b' could not be measured.")]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.NotMounted,
        "Storage volume 'disk_b' is not on a mounted volume.")]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut,
        "Storage volume 'disk_b' did not respond within the measurement timeout.")]
    [InlineData(StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid,
        "Storage volume 'disk_b' reported an invalid measurement.")]
    [InlineData(StorageVolumeStatus.IdentityUnknown, StorageVolumeFailureCategory.IdentityUnknown,
        "Storage volume 'disk_b' has an unknown identity, so it cannot be told apart from other volumes.")]
    public async Task RunAsync_InVolumeMode_AWithheldRadarrVolume_IsABlockingFailureWithFixedTextAndNoPath(
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category,
        string expectedMessage)
    {
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([
                RankableCandidate(701, new("/remote/movies/Sample Film A", []), 60),
                RankableCandidate(702, new("/remote/movies-uhd/Sample Film B", []), 70),
                RankableCandidate(704, new("/remote/movies/Sample Film D", []), 50),
            ]),
            layout: VolumeRunLayouts.ThreeVolumes(),
            volumeMeasurements: VolumeRunLayouts.Measuring(
                VolumeRunLayouts.Available("disk_a", "fs-a", 0, 1_000, Now),
                VolumeRunLayouts.Withheld("disk_b", status, category),
                VolumeRunLayouts.Available("disk_c", "fs-c", 0, 1_000, Now)));

        await workflow.RunAsync();

        var storage = Assert.Single(runStore.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal(expectedMessage, storage.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Blocking, storage.Severity);
        Assert.DoesNotContain('/', storage.ErrorMessage);
        Assert.DoesNotContain('\\', storage.ErrorMessage);
        Assert.DoesNotContain("media", storage.ErrorMessage, StringComparison.Ordinal);

        var records = runStore.VolumeMeasurements!;
        Assert.Equal(["disk_a", "disk_b", "disk_c"], records.Select(record => record.VolumeName.Value));

        // disk_a selects from its own movies only (60 + 50): 702 is on the withheld disk_b and counts nowhere.
        Assert.Equal(("disk_a", StorageVolumeStatus.Available, (int?)2, (long?)110),
            (records[0].GroupName, records[0].Status, records[0].RecommendationItemCount,
                records[0].RecommendationReclaimedBytes));

        Assert.Equal((null, status, category, (int?)null, (long?)null),
            (records[1].GroupName, records[1].Status, records[1].FailureCategory, records[1].RecommendationItemCount,
                records[1].RecommendationReclaimedBytes));

        // disk_c is Sonarr only: available in the set, never planned for movies, so it has no counts and no failure.
        Assert.Equal(("disk_c", StorageVolumeStatus.Available, (StorageVolumeFailureCategory?)null, (int?)null),
            (records[2].GroupName, records[2].Status, records[2].FailureCategory, records[2].RecommendationItemCount));
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_AStaleRadarrGroup_KeepsItsGroupName_IsStaleWithNoCounts_AndBlocks()
    {
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([
                RankableCandidate(701, new("/remote/movies/Sample Film A", []), 60),
                RankableCandidate(702, new("/remote/movies-uhd/Sample Film B", []), 70),
            ]),
            layout: VolumeRunLayouts.ThreeVolumes(),
            volumeMeasurements: VolumeRunLayouts.Measuring(
                VolumeRunLayouts.Available("disk_a", "fs-a", 0, 1_000, Now.AddHours(-2)),
                VolumeRunLayouts.Available("disk_b", "fs-b", 0, 1_000, Now),
                VolumeRunLayouts.Withheld("disk_c",
                    StorageVolumeStatus.IdentityUnknown,
                    StorageVolumeFailureCategory.IdentityUnknown)));

        await workflow.RunAsync();

        var records = runStore.VolumeMeasurements!;

        Assert.Equal(new RunVolumeMeasurement
            {
                VolumeName = VolumeRunLayouts.Name("disk_a"),
                GroupName = "disk_a",
                Status = StorageVolumeStatus.Stale,
                FailureCategory = StorageVolumeFailureCategory.Stale,
                FreeBytes = 0,
                TotalBytes = 1_000,
                AsOfUtc = Now.AddHours(-2),
            },
            records[0]);

        Assert.Equal((1, 70L), (records[1].RecommendationItemCount!.Value, records[1].RecommendationReclaimedBytes!.Value));

        Assert.Equal([
                ("Storage volume 'disk_a' has a measurement that is too old to use.", SourceFailureSeverity.Blocking),
                ("Storage volume 'disk_c' has an unknown identity, so it cannot be told apart from other volumes.",
                    SourceFailureSeverity.Informational),
            ],
            runStore
                .Failures
                .Where(failure => failure.Source == StorageSourceNames.Storage)
                .Select(failure => (failure.ErrorMessage, failure.Severity)));
    }

    /// <summary>
    ///     disk_c is Sonarr only but shares a filesystem with disk_a, whose group is stale for movies. Design 07 section 10
    ///     keeps a group with any Radarr-mapped member, Sonarr-only members included, and withholds the whole group as
    ///     stale; section 8.7 makes a failure on a volume the library does not map Informational. So disk_c is recorded as
    ///     stale for this movie run, with an Informational failure.
    /// </summary>
    [Fact]
    public async Task RunAsync_InVolumeMode_AnUnmappedMemberOfAStaleGroup_IsWithheldWithTheGroup_AsInformational()
    {
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([RankableCandidate(701, new("/remote/movies/Sample Film A", []), 60)]),
            layout: VolumeRunLayouts.ThreeVolumes(),
            volumeMeasurements: VolumeRunLayouts.Measuring(
                VolumeRunLayouts.Available("disk_a", "fs-1", 0, 1_000, Now.AddHours(-2)),
                VolumeRunLayouts.Available("disk_b", "fs-b", 0, 1_000, Now),
                VolumeRunLayouts.Available("disk_c", "fs-1", 0, 1_000, Now.AddHours(-2))));

        await workflow.RunAsync();

        var diskC = runStore.VolumeMeasurements!.Single(record => record.VolumeName.Value == "disk_c");
        Assert.Equal(StorageVolumeStatus.Stale, diskC.Status);
        Assert.Equal(StorageVolumeFailureCategory.Stale, diskC.FailureCategory);
        Assert.Equal("disk_a + disk_c", diskC.GroupName);
        Assert.Null(diskC.RecommendationItemCount);

        var failure = Assert.Single(runStore.Failures,
            failure => failure.ErrorMessage.Contains("'disk_c'", StringComparison.Ordinal));
        Assert.Equal(SourceFailureSeverity.Informational, failure.Severity);
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_WithAnInformationalAllocationFailure_NeverSelectsAnUnallocatedTopMovie()
    {
        var runStore = new RecordingRunStore();
        var selector = new RecordingSelector();

        // 703 and 705 are the largest files, so with equal scores the selector would take them first if any group
        // were given them.
        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([
                RankableCandidate(701, new("/remote/movies/Sample Film A", []), 60),
                RankableCandidate(702, new("/remote/movies-uhd/Sample Film B", []), 70),
                RankableCandidate(703, new("/remote/elsewhere/Sample Film C", []), 900),
                RankableCandidate(705, null, 800),
            ]),
            layout: VolumeRunLayouts.ThreeVolumes(),
            selector: selector,
            volumeMeasurements: VolumeRunLayouts.Measuring(VolumeRunLayouts.Available("disk_a", "fs-a", 0, 1_000, Now),
                VolumeRunLayouts.Available("disk_b", "fs-b", 0, 1_000, Now),
                VolumeRunLayouts.Available("disk_c", "fs-c", 0, 1_000, Now)));

        var snapshots = await workflow.RunAsync();

        Assert.All(snapshots, snapshot => Assert.True(snapshot.IsRankable));
        Assert.Single(snapshots.Select(snapshot => snapshot.Score!.TotalScore).Distinct());

        Assert.Contains(runStore.Failures,
            failure => failure is
            {
                Source: StorageSourceNames.StorageAllocation,
                Severity: SourceFailureSeverity.Informational,
            });

        Assert.Equal([[701], [702]], selector.Calls);
        Assert.DoesNotContain(selector.Calls, call => call.Contains(703) || call.Contains(705));

        Assert.Equal(2, runStore.VolumeMeasurements!.Sum(record => record.RecommendationItemCount ?? 0));
        Assert.Equal(130, runStore.VolumeMeasurements!.Sum(record => record.RecommendationReclaimedBytes ?? 0));
    }

    [Fact]
    public async Task RunAsync_InVolumeMode_WithNoRadarrMapping_RecordsEveryVolumeWithNoCountsAndOnlyInformationalFailures()
    {
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(null),
            new RecordingSnapshotStore(),
            runStore,
            new FakeInputGatherer([RankableCandidate(701, new("/remote/movies/Sample Film A", []), 60)]),
            layout: VolumeRunLayouts.SonarrOnly(),
            selector: new ThrowingSelector(),
            volumeMeasurements: VolumeRunLayouts.Measuring(VolumeRunLayouts.Available("disk_a", "fs-a", 0, 1_000, Now),
                VolumeRunLayouts.Withheld("disk_b", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut)));

        await workflow.RunAsync();

        Assert.Equal([("disk_a", StorageVolumeStatus.Available), ("disk_b", StorageVolumeStatus.Failed)],
            runStore.VolumeMeasurements!.Select(record => (record.VolumeName.Value, record.Status)));

        Assert.All(runStore.VolumeMeasurements!, record => Assert.Null(record.RecommendationItemCount));
        Assert.All(runStore.VolumeMeasurements!, record => Assert.Null(record.RecommendationReclaimedBytes));

        var storage = Assert.Single(runStore.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal("Storage volume 'disk_b' did not respond within the measurement timeout.", storage.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Informational, storage.Severity);
    }

    [Fact]
    public async Task RunAsync_InLegacyMode_StoresNoVolumeRecordsAndNeverMeasuresVolumes()
    {
        var snapshotStore = new RecordingSnapshotStore();
        var runStore = new RecordingRunStore();

        var workflow = CreateWorkflow(new FakeMeasurementProvider(new()
            {
                FreeBytes = 0,
                TotalBytes = 1_000,
                AsOfUtc = Now,
            }),
            snapshotStore,
            runStore,
            new FakeInputGatherer([RankableCandidate(701, new("/remote/movies/Sample Film A", []), 60)]),
            volumeMeasurements: new ForbiddenVolumeMeasurementService());

        await workflow.RunAsync();

        Assert.True(runStore.CompleteRunCalled);
        Assert.Null(runStore.StartedFingerprint);
        Assert.Null(snapshotStore.Allocations);
        Assert.Null(runStore.VolumeMeasurements);
        Assert.Equal(0, runStore.StorageFreeBytes);
        Assert.Equal(1, runStore.RecommendationItemCount);
        Assert.Equal([TautulliFailure], runStore.Failures);
    }

    [Theory]
    [InlineData("io", "The configured storage volume could not be measured.")]
    [InlineData("unauthorized", "The configured storage volume could not be measured.")]
    [InlineData("invalid-operation", "The configured storage volume could not be measured.")]
    [InlineData("argument", "The configured storage volume could not be measured.")]
    [InlineData("not-mounted", "The configured storage path is not on a mounted volume.")]
    [InlineData("not-ready", "The configured storage volume is not ready.")]
    public async Task RunAsync_InLegacyMode_PersistsFixedStorageFailureText_NeverTheExceptionMessage(
        string kind,
        string expectedMessage)
    {
        const string sentinel = "/media/sentinel-path";
        var runStore = new RecordingRunStore();

        IStorageMeasurementProvider provider = kind switch
        {
            "io" => new ThrowingMeasurementProvider(new IOException($"Could not find a part of the path '{sentinel}'.")),
            "unauthorized" => new ThrowingMeasurementProvider(
                new UnauthorizedAccessException($"Access to the path '{sentinel}' is denied.")),
            "invalid-operation" => new ThrowingMeasurementProvider(
                new InvalidOperationException($"The volume at '{sentinel}' failed.")),
            "argument" => new ThrowingMeasurementProvider(new ArgumentException($"Bad path '{sentinel}'.")),
            "not-mounted" => new FileSystemStorageMeasurementProvider(sentinel,
                new ContainerRootOnlyVolumeSource(),
                new FrozenClock(Now)),
            "not-ready" => new ThrowingMeasurementProvider(new StorageVolumeNotReadyException()),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

        await CreateWorkflow(provider, new RecordingSnapshotStore(), runStore).RunAsync();

        Assert.True(runStore.CompleteRunCalled);
        Assert.False(runStore.FailRunCalled);

        var storage = Assert.Single(runStore.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal(expectedMessage, storage.ErrorMessage);
        Assert.Equal(SourceFailureSeverity.Blocking, storage.Severity);
        Assert.DoesNotContain("sentinel", storage.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain('/', storage.ErrorMessage);
        Assert.Null(runStore.VolumeMeasurements);
    }

    private static RankingCandidate Candidate(
        int tmdbId,
        RequestHistorySummary? requests,
        SeerrRequester? requester,
        ArrStorageLocation? location = null,
        long? fileSizeBytes = null)
    {
        var identity = new MovieIdentity
        {
            TmdbId = tmdbId,
        };

        return new()
        {
            Correlation = MovieIdentityCorrelation.Resolved(new()
                {
                    Source = MovieSource.Radarr,
                    SourceId = tmdbId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
                identity,
                CorrelationConfidence.Confirmed,
                Now),
            MovieTitle = "Synthetic movie",
            ReleaseYear = 2000,
            Input = new()
            {
                Identity = identity,
                Release = new(),
                File = new()
                {
                    HasFile = fileSizeBytes is not null,
                    FileSizeBytes = fileSizeBytes,
                },
                Requests = requests,
            },
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            LatestRequester = requester,
            StorageLocation = location,
        };
    }

    private static RankingWorkflow CreateWorkflow(
        IStorageMeasurementProvider measurementProvider,
        IRankingSnapshotStore snapshotStore,
        IRankingRunStore runStore,
        IRankingInputGatherer? gatherer = null,
        ISeerrRequesterDirectory? directory = null,
        StorageLayout? layout = null,
        IStorageRecommendationSelector? selector = null,
        IStorageVolumeMeasurementService? volumeMeasurements = null) =>
        new(new FrozenClock(Now),
            new FakePolicyStore(),
            new FakeProtectionRuleStore(),
            gatherer ?? new FakeInputGatherer(),
            new EligibilityEvaluator(),
            new MovieProtectionEvaluator(new ProtectionEvaluator()),
            new ScoreAggregator([]),
            measurementProvider,
            selector ?? new StorageRecommendationSelector(),
            snapshotStore,
            runStore,
            new RankingProgressTracker(),
            directory ?? new SeerrRequesterDirectory(),
            layout ?? StorageLayout.Empty,
            volumeMeasurements);

    /// <summary>
    ///     A movie that is eligible, unprotected and scored under the fake policy: released and added long ago, with
    ///     fresh watch data and known import-list membership. Every such movie scores the same with no rules, so the
    ///     selector orders them by reclaimable bytes, largest first.
    /// </summary>
    private static RankingCandidate RankableCandidate(int tmdbId, ArrStorageLocation? location, long fileSizeBytes)
    {
        var candidate = Candidate(tmdbId, null, null, location, fileSizeBytes);

        return candidate with
        {
            Input = candidate.Input! with
            {
                Release = new()
                {
                    DigitalReleaseUtc = Now.AddYears(-2),
                },
                File = new()
                {
                    HasFile = true,
                    FileSizeBytes = fileSizeBytes,
                    AddedUtc = Now.AddYears(-1),
                },
                Watch = new(0, 0, null, Now.AddDays(-365), Now, Now),
                IsOnRadarrImportList = false,
            },
        };
    }

    private sealed class FakePolicyStore : IScoringPolicyStore
    {
        public Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScoringPolicyDefinition
            {
                Policy = new()
                {
                    PolicyVersion = 1,
                    PostReleaseGracePeriod = TimeSpan.FromDays(30),
                    WatchLookbackWindow = TimeSpan.FromDays(365),
                    DataFreshnessThreshold = TimeSpan.FromDays(1),
                    RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
                    FreeSpaceBufferBytes = 100,
                    StorageMeasurementFreshnessThreshold = TimeSpan.FromHours(1),
                },
                RuleSettings = [],
            });

        public Task<ScoringPolicyDefinition> SaveNewVersionAsync(
            ScoringPolicyContext policy,
            IReadOnlyList<ScoringRuleSetting> ruleSettings,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProtectionRuleStore : IProtectionRuleStore
    {
        public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProtectionRuleDefinition>>([]);

        public Task<ProtectionRuleDefinition> AddOrUpdateAsync(
            ProtectionRuleDefinition rule,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeInputGatherer(IReadOnlyList<RankingCandidate>? candidates = null) : IRankingInputGatherer
    {
        public Task<RankingInputGatheringResult> GatherAsync(
            ScoringPolicyContext policy,
            DateTimeOffset asOfUtc,
            bool requesterWatchEnabled = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new RankingInputGatheringResult
            {
                InventoryAvailable = true,
                Candidates = candidates ?? [],
                Failures = [TautulliFailure],
            });
    }

    private sealed class FakeMeasurementProvider(StorageMeasurement? measurement) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(measurement);
    }

    private sealed class CountingMeasurementProvider(StorageMeasurement measurement) : IStorageMeasurementProvider
    {
        public int Calls { get; private set; }

        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Task.FromResult<StorageMeasurement?>(measurement);
        }
    }

    private sealed class ThrowingSelector : IStorageRecommendationSelector
    {
        public StorageRecommendationSet Select(
            IReadOnlyList<RankingSnapshot> snapshots,
            long currentFreeBytes,
            long freeSpaceBufferBytes,
            DateTimeOffset asOfUtc) =>
            throw new InvalidOperationException("The selector must not run in volume mode.");
    }

    /// <summary>The real selector, recording the TMDb IDs of every candidate list it is given.</summary>
    private sealed class RecordingSelector : IStorageRecommendationSelector
    {
        private readonly StorageRecommendationSelector _inner = new();

        public List<IReadOnlyList<int>> Calls { get; } = [];

        public StorageRecommendationSet Select(
            IReadOnlyList<RankingSnapshot> snapshots,
            long currentFreeBytes,
            long freeSpaceBufferBytes,
            DateTimeOffset asOfUtc)
        {
            Calls.Add([.. snapshots.Select(snapshot => snapshot.Movie.TmdbId)]);

            return _inner.Select(snapshots, currentFreeBytes, freeSpaceBufferBytes, asOfUtc);
        }
    }

    private sealed class ThrowingMeasurementProvider(Exception exception) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<StorageMeasurement?>(exception);
    }

    private sealed class RecordingSnapshotStore : IRankingSnapshotStore
    {
        public bool Saved { get; private set; }

        public IReadOnlyList<RankingSnapshot> Snapshots { get; private set; } = [];

        public IReadOnlyDictionary<int, StorageAllocation>? Allocations { get; private set; }

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            CancellationToken cancellationToken = default)
        {
            Saved = true;
            Snapshots = snapshots;

            return Task.CompletedTask;
        }

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            IReadOnlyDictionary<int, StorageAllocation> allocations,
            CancellationToken cancellationToken = default)
        {
            Saved = true;
            Snapshots = snapshots;
            Allocations = allocations;

            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingRunStore : IRankingRunStore
    {
        public bool CompleteRunCalled { get; private set; }

        public bool ThrowOnComplete { get; init; }

        public bool FailRunCalled { get; private set; }

        public long? StorageFreeBytes { get; private set; }

        public long? StorageTotalBytes { get; private set; }

        public int? RecommendationItemCount { get; private set; }

        public long? RecommendationTotalReclaimedBytes { get; private set; }

        public IReadOnlyList<RankingRunSourceFailure> Failures { get; private set; } = [];

        public IReadOnlyList<RunVolumeMeasurement>? VolumeMeasurements { get; private set; }

        public bool StartCalled { get; private set; }

        public string? StartedFingerprint { get; private set; }

        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            string? storageLayoutFingerprint,
            CancellationToken cancellationToken = default)
        {
            StartCalled = true;
            StartedFingerprint = storageLayoutFingerprint;

            return Task.FromResult(Guid.NewGuid());
        }

        public Task<string?> GetStorageLayoutFingerprintAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CompleteRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            long? storageFreeBytes,
            long? storageTotalBytes,
            DateTimeOffset? storageAsOfUtc,
            int? recommendationItemCount,
            long? recommendationTotalReclaimedBytes,
            IReadOnlyList<RankingRunSourceFailure>? failures = null,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnComplete)
                throw new InvalidOperationException("Synthetic run-store failure.");

            CompleteRunCalled = true;
            StorageFreeBytes = storageFreeBytes;
            StorageTotalBytes = storageTotalBytes;
            RecommendationItemCount = recommendationItemCount;
            RecommendationTotalReclaimedBytes = recommendationTotalReclaimedBytes;
            Failures = failures ?? [];

            return Task.CompletedTask;
        }

        public async Task CompleteVolumeRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            IReadOnlyList<RankingRunSourceFailure> failures,
            IReadOnlyList<RunVolumeMeasurement> volumeMeasurements,
            CancellationToken cancellationToken = default)
        {
            await CompleteRunAsync(runId, completedUtc, null, null, null, null, null, failures, cancellationToken);
            VolumeMeasurements = volumeMeasurements;
        }

        public Task FailRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            IReadOnlyList<RankingRunSourceFailure> failures,
            CancellationToken cancellationToken = default)
        {
            FailRunCalled = true;
            Failures = failures;

            return Task.CompletedTask;
        }

        public Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
