using Cleanarr.Application.Ranking;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Storage;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Storage;

public sealed class StorageRecommendationWorkflowTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static ScoringPolicyContext CreatePolicy(
        long freeSpaceBufferBytes = 1_000,
        TimeSpan? freshnessThreshold = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = freeSpaceBufferBytes,
            StorageMeasurementFreshnessThreshold = freshnessThreshold ?? TimeSpan.FromHours(1),
        };

    private static RankingSnapshot CreateSnapshot() =>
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

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsUnavailable_ReturnsUnavailableWithoutQueryingSnapshots()
    {
        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(null),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new RecordingSelector(),
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Unavailable, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsStale_ReturnsStaleWithoutQueryingSnapshots()
    {
        var staleMeasurement = new StorageMeasurement
        {
            FreeBytes = 100,
            TotalBytes = 1_000,
            AsOfUtc = Now - TimeSpan.FromHours(2),
        };

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(staleMeasurement),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy(freshnessThreshold: TimeSpan.FromHours(1))),
            new RecordingSelector(),
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Stale, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsExactlyAtFreshnessBoundary_IsTreatedAsFresh()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 100,
            TotalBytes = 1_000,
            AsOfUtc = Now - TimeSpan.FromHours(1),
        };

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStore([]),
            new FakePolicyProvider(CreatePolicy(freshnessThreshold: TimeSpan.FromHours(1))),
            new RecordingSelector(),
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsFresh_DelegatesSelectionToTheSelector()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 250,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

        var snapshots = new[] { CreateSnapshot() };
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStore(snapshots),
            new FakePolicyProvider(CreatePolicy()),
            selector,
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
        Assert.Same(snapshots, selector.ReceivedCandidates);
        Assert.Equal(250, selector.ReceivedCurrentFreeBytes);
        Assert.Equal(1_000, selector.ReceivedFreeSpaceBufferBytes);
    }

    [Fact]
    public async Task RecommendAsync_WithProvidedSnapshots_DoesNotQuerySnapshotStore()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 250,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

        var snapshots = new[] { CreateSnapshot() };
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            selector,
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync(snapshots);

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.Same(snapshots, selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_WithNoCandidates_StillReturnsAvailableWithEmptySelection()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 0,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStore([]),
            new FakePolicyProvider(CreatePolicy()),
            new StorageRecommendationSelector(),
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
        Assert.Empty(outcome.Recommendations!.Items);
        Assert.False(outcome.Recommendations.MeetsBuffer);
    }

    private sealed class FakeMeasurementProvider(StorageMeasurement? measurement) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(measurement);
    }

    private sealed class FakeSnapshotStore(IReadOnlyList<RankingSnapshot> snapshots) : IRankingSnapshotStore
    {
        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots2,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots);
    }

    private sealed class FakeSnapshotStoreThatThrowsIfCalled : IRankingSnapshotStore
    {
        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "Snapshots must not be queried when the measurement is unavailable or stale.");
    }

    private sealed class FakePolicyProvider(ScoringPolicyContext policy) : IScoringPolicyProvider
    {
        public Task<ScoringPolicyContext> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(policy);
    }

    private sealed class RecordingSelector : IStorageRecommendationSelector
    {
        public IReadOnlyList<RankingSnapshot>? ReceivedCandidates { get; private set; }

        public long ReceivedCurrentFreeBytes { get; private set; }

        public long ReceivedFreeSpaceBufferBytes { get; private set; }

        public StorageRecommendationSet Select(
            IReadOnlyList<RankingSnapshot> candidates,
            long currentFreeBytes,
            long freeSpaceBufferBytes,
            DateTimeOffset generatedAtUtc)
        {
            ReceivedCandidates = candidates;
            ReceivedCurrentFreeBytes = currentFreeBytes;
            ReceivedFreeSpaceBufferBytes = freeSpaceBufferBytes;

            return new()
            {
                GeneratedAtUtc = generatedAtUtc,
                CurrentFreeBytes = currentFreeBytes,
                FreeSpaceBufferBytes = freeSpaceBufferBytes,
                Items = [],
            };
        }
    }
}
