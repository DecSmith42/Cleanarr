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

    private static RankingCandidate Candidate(int tmdbId, RequestHistorySummary? requests, SeerrRequester? requester)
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
                    HasFile = false,
                },
                Requests = requests,
            },
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            LatestRequester = requester,
        };
    }

    private static RankingWorkflow CreateWorkflow(
        IStorageMeasurementProvider measurementProvider,
        IRankingSnapshotStore snapshotStore,
        IRankingRunStore runStore,
        IRankingInputGatherer? gatherer = null,
        ISeerrRequesterDirectory? directory = null) =>
        new(new FrozenClock(Now),
            new FakePolicyStore(),
            new FakeProtectionRuleStore(),
            gatherer ?? new FakeInputGatherer(),
            new EligibilityEvaluator(),
            new MovieProtectionEvaluator(new ProtectionEvaluator()),
            new ScoreAggregator([]),
            measurementProvider,
            new StorageRecommendationSelector(),
            snapshotStore,
            runStore,
            new RankingProgressTracker(),
            directory ?? new SeerrRequesterDirectory());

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

    private sealed class ThrowingMeasurementProvider(Exception exception) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<StorageMeasurement?>(exception);
    }

    private sealed class RecordingSnapshotStore : IRankingSnapshotStore
    {
        public bool Saved { get; private set; }

        public IReadOnlyList<RankingSnapshot> Snapshots { get; private set; } = [];

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            CancellationToken cancellationToken = default)
        {
            Saved = true;
            Snapshots = snapshots;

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

        public bool ThrowOnComplete { get; init; }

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
