using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Storage;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Application.Tests.Storage;

/// <summary>
///     The movie preview's exclusion of movies a deletion attempt may have changed since the snapshots' run started, by
///     the design 06 D17 rule TV uses (<see cref="DeletionChanges.Classify" />).
/// </summary>
public sealed partial class StorageRecommendationWorkflowTests
{
    /// <summary>The run start of every snapshot here: the earliest snapshot calculation time.</summary>
    private static DateTimeOffset RunStart => Now;

    public static TheoryData<DeletionAuditOutcome, bool, int?, int?, bool, bool> AuditMatrix() =>
        new()
        {
            // Outcome, DELETE sent, completed (minutes from run start), reviewed, excluded as changed, as pending.
            { DeletionAuditOutcome.Deleted, true, 5, null, true, false },
            { DeletionAuditOutcome.Deleted, true, 0, null, true, false },
            { DeletionAuditOutcome.Deleted, true, -5, null, false, false },
            { DeletionAuditOutcome.Failed, true, 5, null, true, false },
            { DeletionAuditOutcome.Failed, true, -5, null, false, false },
            { DeletionAuditOutcome.Failed, false, 5, null, false, false },
            { DeletionAuditOutcome.Refused, false, 5, null, false, false },

            // A Pending entry with no review counts whatever its age; a reviewed one counts from its review.
            { DeletionAuditOutcome.Pending, true, null, null, false, true },
            { DeletionAuditOutcome.Pending, true, null, 5, true, false },
            { DeletionAuditOutcome.Pending, true, null, -5, false, false },

            // A review of a completed entry never changes how it counts.
            { DeletionAuditOutcome.Failed, true, -5, 5, false, false },
            { DeletionAuditOutcome.Deleted, true, 5, 10, true, false },
        };

    [Theory]
    [MemberData(nameof(AuditMatrix))]
    public async Task RecommendAsync_ExcludesMoviesByTheD17Rule(
        DeletionAuditOutcome outcome,
        bool deleteRequestSent,
        int? completedMinutes,
        int? reviewedMinutes,
        bool expectChanged,
        bool expectPending)
    {
        var deleted = WithRadarr(CreateSnapshot(603), 41);
        var kept = WithRadarr(CreateSnapshot(604), 42);
        var selector = new RecordingSelector();

        var deletions = new FakeDeletionHistory().AddMovie(41,
            outcome,
            deleteRequestSent,
            completedMinutes is { } completed ? RunStart.AddMinutes(completed) : null,
            reviewedMinutes is { } reviewed ? RunStart.AddMinutes(reviewed) : null);

        var result = await CreateWorkflow([deleted, kept], selector, deletions: deletions)
            .RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, result.MeasurementStatus);
        var excluded = expectChanged || expectPending;

        Assert.Equal(excluded
                ? [kept]
                : [deleted, kept],
            selector.ReceivedCandidates);

        Assert.Equal(expectChanged
                ? [603]
                : [],
            result.ExcludedChangedTmdbIds);

        Assert.Equal(expectPending
                ? [603]
                : [],
            result.ExcludedPendingTmdbIds);
    }

    [Fact]
    public async Task RecommendAsync_ReadsMovieAttemptsSinceTheEarliestSnapshot()
    {
        var earlier = WithRadarr(CreateSnapshot(603), 41) with
        {
            CalculatedAtUtc = Now.AddMinutes(-10),
        };

        var deletions = new FakeDeletionHistory();

        await CreateWorkflow([WithRadarr(CreateSnapshot(604), 42), earlier], new(), deletions: deletions)
            .RecommendAsync();

        var read = Assert.Single(deletions.Reads);
        Assert.Equal(Now.AddMinutes(-10), read.Since);
        Assert.Equal(DeletionAttemptResolution.KindsFor(AutomationLibrary.Movies), read.Kinds);
    }

    [Fact]
    public async Task RecommendAsync_IgnoresTvAttemptsWithTheSameManagerId()
    {
        var movie = WithRadarr(CreateSnapshot(603), 41);
        var selector = new RecordingSelector();
        var deletions = new FakeDeletionHistory();
        deletions.Attempts.Add((DeletionMediaKind.Series,
            new(41, DeletionAuditOutcome.Deleted, true, RunStart.AddMinutes(1), null)));
        deletions.Attempts.Add((DeletionMediaKind.Season,
            new(41, DeletionAuditOutcome.Pending, true, null, null)));

        var result = await CreateWorkflow([movie], selector, deletions: deletions)
            .RecommendAsync();

        Assert.Equal([movie], selector.ReceivedCandidates);
        Assert.Empty(result.ExcludedChangedTmdbIds);
        Assert.Empty(result.ExcludedPendingTmdbIds);
    }

    [Fact]
    public async Task RecommendAsync_NeverExcludesASnapshotWithNoRadarrId()
    {
        // The only movie delete path takes the Radarr ID from the snapshot, so no attempt can name this one.
        var movie = CreateSnapshot(41);
        var selector = new RecordingSelector();
        var deletions = new FakeDeletionHistory().AddMovie(41, DeletionAuditOutcome.Pending, true, null);

        var result = await CreateWorkflow([movie], selector, deletions: deletions)
            .RecommendAsync();

        Assert.Equal([movie], selector.ReceivedCandidates);
        Assert.Empty(result.ExcludedPendingTmdbIds);
    }

    [Fact]
    public async Task RecommendAsync_DoesNotReportAnExcludedSnapshotThatWasNeverACandidate()
    {
        var ineligible = WithRadarr(CreateSnapshot(603), 41) with
        {
            Score = null,
        };

        var deletions = new FakeDeletionHistory().AddMovie(41, DeletionAuditOutcome.Pending, true, null);

        var result = await CreateWorkflow([ineligible], new(), deletions: deletions)
            .RecommendAsync();

        Assert.Empty(result.ExcludedPendingTmdbIds);
        Assert.Empty(result.ExcludedChangedTmdbIds);
    }

    [Fact]
    public async Task RecommendAsync_WithNoSnapshots_DoesNotReadTheAuditTrail()
    {
        var deletions = new FakeDeletionHistory
        {
            Failure = new InvalidOperationException("Must not be read."),
        };

        var result = await CreateWorkflow([], new(), deletions: deletions)
            .RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, result.MeasurementStatus);
        Assert.Empty(deletions.Reads);
    }

    [Theory]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(TimeoutException))]
    public async Task RecommendAsync_WhenTheAuditTrailCannotBeRead_WithholdsThePreview(Type exceptionType)
    {
        var selector = new RecordingSelector();

        var deletions = new FakeDeletionHistory
        {
            Failure = (Exception)Activator.CreateInstance(exceptionType, "Database is locked.")!,
        };

        var result = await CreateWorkflow([WithRadarr(CreateSnapshot(603), 41)], selector, deletions: deletions)
            .RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Unavailable, result.MeasurementStatus);
        Assert.Equal(StorageRecommendationWorkflow.DeletionHistoryUnavailableReason, result.WithheldReason);
        Assert.Null(result.Recommendations);
        Assert.Null(selector.ReceivedCandidates);
        Assert.DoesNotContain("locked", result.WithheldReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RecommendAsync_WhenTheAuditReadThrowsSomethingElse_Propagates()
    {
        var deletions = new FakeDeletionHistory
        {
            Failure = new NotSupportedException(),
        };

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            CreateWorkflow([WithRadarr(CreateSnapshot(603), 41)], new(), deletions: deletions)
                .RecommendAsync());
    }

    [Fact]
    public async Task VolumeMode_ExcludesChangedMovies_FromEveryGroupAndFromUnallocated()
    {
        var deletedOnA = WithRadarr(VolumeSnapshot(RunA, 1), 41);
        var pendingOnB = WithRadarr(VolumeSnapshot(RunA, 2), 42);
        var keptOnA = WithRadarr(VolumeSnapshot(RunA, 3), 43);
        var deletedUnallocated = WithRadarr(VolumeSnapshot(RunA, 4), 44);
        var fixture = new VolumeFixture([deletedOnA, pendingOnB, keptOnA, deletedUnallocated]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(2, VolumeModeLayouts.On("disk_b"));
        fixture.Allocate(3, VolumeModeLayouts.On("disk_a"));
        fixture.Measurements.Set = VolumeSet(Available("disk_a", "dev:8:1", 300), Available("disk_b", "dev:8:2", 300));

        fixture
            .Deletions
            .AddMovie(41, DeletionAuditOutcome.Deleted, true, RunStart.AddMinutes(1))
            .AddMovie(42, DeletionAuditOutcome.Pending, true, null)
            .AddMovie(44, DeletionAuditOutcome.Failed, true, RunStart.AddMinutes(1));

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Equal(["disk_a", "disk_b"], outcome.Volumes.Select(volume => volume.GroupName));

        Assert.Equal(2, fixture.Selector.Calls.Count);
        Assert.Equal([keptOnA], fixture.Selector.Calls[0].Candidates);
        Assert.Empty(fixture.Selector.Calls[1].Candidates);

        Assert.Empty(outcome.Unallocated);
        Assert.Equal([1, 4], outcome.ExcludedChangedTmdbIds.Order());
        Assert.Equal([2], outcome.ExcludedPendingTmdbIds);

        Assert.Equal(1, outcome.Volumes[0].ExcludedChangedCount);
        Assert.Equal(0, outcome.Volumes[0].ExcludedPendingCount);
        Assert.Equal(0, outcome.Volumes[1].ExcludedChangedCount);
        Assert.Equal(1, outcome.Volumes[1].ExcludedPendingCount);
    }

    [Fact]
    public async Task VolumeMode_WhenTheAuditTrailCannotBeRead_WithholdsEveryGroupAfterMeasuring()
    {
        var fixture = new VolumeFixture([WithRadarr(VolumeSnapshot(RunA, 1), 41)]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Deletions.Failure = new InvalidOperationException("Database is locked.");

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Unavailable, outcome.MeasurementStatus);
        Assert.Equal(StorageRecommendationWorkflow.DeletionHistoryUnavailableReason, outcome.WithheldReason);
        Assert.Empty(outcome.Volumes);
        Assert.Empty(fixture.Selector.Calls);

        // Read after measuring, so an attempt that completed while volumes were measured is not missed.
        Assert.Equal(1, fixture.Measurements.Calls);
        Assert.Single(fixture.Deletions.Reads);
    }

    [Fact]
    public async Task VolumeMode_WithAnOutdatedRanking_DoesNotReadTheAuditTrail()
    {
        var fixture = new VolumeFixture([
            WithRadarr(VolumeSnapshot(RunA, 1), 41) with
            {
                PolicyVersion = 2,
            },
        ]);

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.RankingOutdated, outcome.MeasurementStatus);
        Assert.Empty(fixture.Deletions.Reads);
    }

    private static RankingSnapshot WithRadarr(RankingSnapshot snapshot, int radarrId) =>
        snapshot with
        {
            Movie = snapshot.Movie with
            {
                RadarrId = radarrId,
            },
        };
}
