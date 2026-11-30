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
using Cleanarr.Domain.Time;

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
                Assert.Equal(RankingInputGatherer.SourceNames.Storage, failure.Source);
                Assert.Equal("The volume is not ready.", failure.ErrorMessage);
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
                Assert.Equal(RankingInputGatherer.SourceNames.Storage, failure.Source);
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

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workflow.RunAsync());

        Assert.True(runStore.FailRunCalled);
        Assert.False(runStore.CompleteRunCalled);
    }

    private static RankingWorkflow CreateWorkflow(
        IStorageMeasurementProvider measurementProvider,
        IRankingSnapshotStore snapshotStore,
        IRankingRunStore runStore) =>
        new(new FrozenClock(Now),
            new FakePolicyStore(),
            new FakeProtectionRuleStore(),
            new FakeInputGatherer(),
            new EligibilityEvaluator(),
            new MovieProtectionEvaluator(new ProtectionEvaluator()),
            new ScoreAggregator([]),
            measurementProvider,
            new StorageRecommendationSelector(),
            snapshotStore,
            runStore,
            new RankingProgressTracker(),
            new SeerrRequesterDirectory());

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

    private sealed class FakeInputGatherer : IRankingInputGatherer
    {
        public Task<RankingInputGatheringResult> GatherAsync(
            ScoringPolicyContext policy,
            DateTimeOffset asOfUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new RankingInputGatheringResult
            {
                InventoryAvailable = true,
                Candidates = [],
                Failures = [TautulliFailure],
            });
    }

    private sealed class FakeMeasurementProvider(StorageMeasurement? measurement) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(measurement);
    }

    private sealed class ThrowingMeasurementProvider(Exception exception) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<StorageMeasurement?>(exception);
    }

    private sealed class RecordingSnapshotStore : IRankingSnapshotStore
    {
        public bool Saved { get; private set; }

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            CancellationToken cancellationToken = default)
        {
            Saved = true;

            return Task.CompletedTask;
        }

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

        public bool FailRunCalled { get; private set; }

        public long? StorageFreeBytes { get; private set; }

        public long? StorageTotalBytes { get; private set; }

        public int? RecommendationItemCount { get; private set; }

        public long? RecommendationTotalReclaimedBytes { get; private set; }

        public IReadOnlyList<RankingRunSourceFailure> Failures { get; private set; } = [];

        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Guid.NewGuid());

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
            CompleteRunCalled = true;
            StorageFreeBytes = storageFreeBytes;
            StorageTotalBytes = storageTotalBytes;
            RecommendationItemCount = recommendationItemCount;
            RecommendationTotalReclaimedBytes = recommendationTotalReclaimedBytes;
            Failures = failures ?? [];

            return Task.CompletedTask;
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
