using Cleanarr.Domain.Storage;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Tests.Storage;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Ranking;

public sealed class RankingQueryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetOverviewAsync_WithExcludedMovies_RecalculatesRecommendationsWithoutThem()
    {
        var service = CreateService([Snapshot(1, 0.9, 600), Snapshot(2, 0.5, 500)]);

        var all = await service.GetOverviewAsync();
        var withoutFirst = await service.GetOverviewAsync(new HashSet<int> { 1 });

        Assert.Equal([1], all.Recommendations.Recommendations!.Items.Select(item => item.Movie.TmdbId));
        Assert.Equal([2], withoutFirst.Snapshots.Select(snapshot => snapshot.Movie.TmdbId));

        var replacement = Assert.Single(withoutFirst.Recommendations.Recommendations!.Items);
        Assert.Equal(2, replacement.Movie.TmdbId);
        Assert.Equal(500, replacement.CumulativeReclaimedBytes);

        // Legacy mode never reads allocations: the fake snapshot store would throw.
        Assert.Empty(all.StorageAllocations);
    }

    [Fact]
    public async Task GetOverviewAsync_SeerrUnconfiguredAndNeverRead_HidesRequestBlock()
    {
        var overview = await CreateService([Snapshot(1, 0.9, 600)]).GetOverviewAsync();

        Assert.False(overview.ShowSeerrRequests);
        Assert.Empty(overview.Requesters);
    }

    [Fact]
    public async Task GetOverviewAsync_SeerrConfigured_ShowsRequestBlock()
    {
        var overview = await CreateService([Snapshot(1, 0.9, 600)],
                FakeSeerrRequestHistoryProvider.Healthy())
            .GetOverviewAsync();

        Assert.True(overview.ShowSeerrRequests);
    }

    [Fact]
    public async Task GetOverviewAsync_SnapshotCarriesRequestSummary_ShowsRequestBlockWhileUnconfigured()
    {
        var snapshot = Snapshot(1, 0.9, 600) with
        {
            Requests = new(0, null, Now),
        };

        var overview = await CreateService([snapshot]).GetOverviewAsync();

        Assert.True(overview.ShowSeerrRequests);
    }

    [Fact]
    public async Task GetOverviewAsync_SnapshotRunRecordedSeerrFailure_ShowsRequestBlockWhileUnconfigured()
    {
        var run = Run(Guid.Empty, SeerrRequestFailures.NotConfigured(Now));

        var overview = await CreateService([Snapshot(1, 0.9, 600)], latestRun: run).GetOverviewAsync();

        Assert.True(overview.ShowSeerrRequests);
    }

    [Fact]
    public async Task GetOverviewAsync_NewerRunRecordedSeerrFailure_DoesNotCountForOlderSnapshots()
    {
        var run = Run(Guid.NewGuid(), SeerrRequestFailures.NotConfigured(Now));

        var overview = await CreateService([Snapshot(1, 0.9, 600)], latestRun: run).GetOverviewAsync();

        Assert.False(overview.ShowSeerrRequests);
    }

    [Fact]
    public async Task GetOverviewAsync_DirectoryHoldsSnapshotRun_ReturnsRequesterByTmdbId()
    {
        var directory = new SeerrRequesterDirectory();
        directory.Replace(SeerrRequestLibrary.Movies,
            Guid.Empty,
            [new(SeerrRequestLibrary.Movies, 1, Now.AddDays(-10), 2, "Synthetic Requester A", 7)]);

        var overview = await CreateService([Snapshot(1, 0.9, 600), Snapshot(2, 0.5, 500)],
                FakeSeerrRequestHistoryProvider.Healthy(),
                directory)
            .GetOverviewAsync();

        var entry = Assert.Single(overview.Requesters);
        Assert.Equal(1, entry.Key);
        Assert.Equal("Synthetic Requester A", entry.Value.RequesterDisplayName);
    }

    [Fact]
    public async Task GetOverviewAsync_DirectoryHoldsAnotherRun_ReturnsNoRequester()
    {
        var directory = new SeerrRequesterDirectory();
        directory.Replace(SeerrRequestLibrary.Movies,
            Guid.NewGuid(),
            [new(SeerrRequestLibrary.Movies, 1, Now.AddDays(-10), 2, "Synthetic Requester A", 7)]);

        var overview = await CreateService([Snapshot(1, 0.9, 600)],
                FakeSeerrRequestHistoryProvider.Healthy(),
                directory)
            .GetOverviewAsync();

        Assert.Empty(overview.Requesters);
    }

    private static RankingQueryService CreateService(
        IReadOnlyList<RankingSnapshot> snapshots,
        FakeSeerrRequestHistoryProvider? requests = null,
        ISeerrRequesterDirectory? directory = null,
        RankingRunRecord? latestRun = null) =>
        new(new FakeRunStore(latestRun),
            new FakeSnapshotStore(snapshots),
            new StorageRecommendationWorkflow(new FakeMeasurementProvider(),
                new FakeSnapshotStore(snapshots),
                new FakePolicyProvider(),
                new FakeProtectionRuleStore(),
                new StorageRecommendationSelector(),
                new FrozenClock(Now),
                new FakeDeletionHistory()),
            new FakeScheduler(),
            requests ?? new FakeSeerrRequestHistoryProvider(),
            directory ?? new SeerrRequesterDirectory());

    private static RankingRunRecord Run(Guid runId, params RankingRunSourceFailure[] failures) =>
        new()
        {
            RunId = runId,
            StartedUtc = Now,
            CompletedUtc = Now,
            Status = RankingRunStatus.Completed,
            PolicyVersion = 1,
            Failures = failures,
        };

    private static RankingSnapshot Snapshot(int tmdbId, double score, long bytes) =>
        new()
        {
            RunId = Guid.Empty,
            Movie = new()
            {
                TmdbId = tmdbId,
                RadarrId = tmdbId,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = new()
            {
                Contributions =
                [
                    new()
                    {
                        RuleId = "synthetic",
                        DisplayName = "Synthetic",
                        NormalizedValue = score,
                        Weight = 1,
                        Explanation = "Synthetic score.",
                    },
                ],
                PolicyVersion = 1,
                CalculatedAtUtc = Now,
            },
            ReclaimableBytes = bytes,
            DistinctViewersInLookback = 0,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = Now,
        };

    private sealed class FakeRunStore(RankingRunRecord? latest) : IRankingRunStore
    {
        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            string? storageLayoutFingerprint,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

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
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task FailRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            IReadOnlyList<RankingRunSourceFailure> failures,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(latest);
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

    private sealed class FakeMeasurementProvider : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<StorageMeasurement?>(new()
            {
                FreeBytes = 0,
                TotalBytes = 10_000,
                AsOfUtc = Now,
            });
    }

    private sealed class FakePolicyProvider : IScoringPolicyProvider
    {
        public Task<ScoringPolicyContext> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScoringPolicyContext
            {
                PolicyVersion = 1,
                PostReleaseGracePeriod = TimeSpan.FromDays(30),
                WatchLookbackWindow = TimeSpan.FromDays(365),
                DataFreshnessThreshold = TimeSpan.FromDays(7),
                RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
                FreeSpaceBufferBytes = 400,
            });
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

    private sealed class FakeScheduler : IRankingScheduler
    {
        public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
