using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Storage;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Movies;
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

    private static RankingSnapshot CreateSnapshot(int tmdbId = 1) =>
        new()
        {
            RunId = Guid.NewGuid(),
            Movie = new()
            {
                TmdbId = tmdbId,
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
            new FakeProtectionRuleStore([]),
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
            new FakeProtectionRuleStore([]),
            new RecordingSelector(),
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Stale, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task RecommendAsync_WhenMeasurementFails_ReturnsFailedWithoutSelecting(Type exceptionType)
    {
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(
            new ThrowingMeasurementProvider((Exception)Activator.CreateInstance(exceptionType, "Volume not ready.")!),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            selector,
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Failed, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
        Assert.Null(selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsCancelled_PropagatesTheCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var workflow = new StorageRecommendationWorkflow(
            new ThrowingMeasurementProvider(new OperationCanceledException(cancellation.Token)),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            new RecordingSelector(),
            new FrozenClock(Now));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workflow.RecommendAsync(cancellation.Token));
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
            new FakeProtectionRuleStore([]),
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
            new FakeProtectionRuleStore([]),
            selector,
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
        Assert.Equal(snapshots, selector.ReceivedCandidates);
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
            new FakeProtectionRuleStore([]),
            selector,
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync(snapshots);

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.Equal(snapshots, selector.ReceivedCandidates);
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
            new FakeProtectionRuleStore([]),
            new StorageRecommendationSelector(),
            new FrozenClock(Now));

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
        Assert.Empty(outcome.Recommendations!.Items);
        Assert.False(outcome.Recommendations.MeetsBuffer);
    }

    [Theory]
    [InlineData(ProtectionReason.AllowlistedMovie)]
    [InlineData(ProtectionReason.Manual)]
    public async Task RecommendAsync_ExcludesMoviesProtectedAfterTheRankingRun(ProtectionReason reason)
    {
        var protectedMovie = CreateSnapshot(603);
        var otherMovie = CreateSnapshot(604);
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore([protectedMovie, otherMovie]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([Rule(reason, "603")]),
            selector,
            new FrozenClock(Now));

        await workflow.RecommendAsync();

        Assert.Equal([otherMovie], selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_ExcludesMoviesCreditingAProtectedPersonInThatRole()
    {
        var directedByProtectedPerson = WithCredits(CreateSnapshot(603), Credit(31, CreditRole.Director));
        var castOnly = WithCredits(CreateSnapshot(604), Credit(31, CreditRole.Cast));
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore([directedByProtectedPerson, castOnly]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Director))]),
            selector,
            new FrozenClock(Now));

        await workflow.RecommendAsync();

        Assert.Equal([castOnly], selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_WhenAPersonRuleExistsAndSnapshotCreditsAreUnknown_ExcludesTheMovie()
    {
        var unknownCredits = CreateSnapshot(603) with
        {
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Tmdb"] = null,
            },
        };

        var knownCredits = WithCredits(CreateSnapshot(604));
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore([unknownCredits, knownCredits]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Cast))]),
            selector,
            new FrozenClock(Now));

        await workflow.RecommendAsync();

        Assert.Equal([knownCredits], selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_LeavesCompanyAndTagRulesToExecutionTimeRevalidation()
    {
        var snapshots = new[] { WithCredits(CreateSnapshot(603)) };
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore(snapshots),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([
                Rule(ProtectionReason.AllowlistedCompany, "9"),
                Rule(ProtectionReason.RadarrTag, "4"),
            ]),
            selector,
            new FrozenClock(Now));

        await workflow.RecommendAsync();

        Assert.Equal(snapshots, selector.ReceivedCandidates);
    }

    private static StorageMeasurement FreshMeasurement() =>
        new()
        {
            FreeBytes = 250,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

    private static RankingSnapshot WithCredits(RankingSnapshot snapshot, params MoviePersonCredit[] people) =>
        snapshot with
        {
            People = people,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Tmdb"] = Now,
            },
        };

    private static MoviePersonCredit Credit(int personId, CreditRole role) =>
        new()
        {
            TmdbPersonId = personId,
            DisplayName = $"Person {personId}",
            Role = role,
        };

    private static ProtectionRuleDefinition Rule(ProtectionReason reason, string externalId, string? role = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Reason = reason,
            ExternalId = externalId,
            DisplayLabel = $"{reason} {externalId}",
            Role = role,
            IsActive = true,
            CreatedUtc = Now,
            UpdatedUtc = Now,
        };

    private sealed class FakeProtectionRuleStore(IReadOnlyList<ProtectionRuleDefinition> rules) : IProtectionRuleStore
    {
        public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(rules);

        public Task<ProtectionRuleDefinition> AddOrUpdateAsync(
            ProtectionRuleDefinition rule,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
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

    private sealed class FakeSnapshotStore(IReadOnlyList<RankingSnapshot> snapshots) : IRankingSnapshotStore
    {
        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots2,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots);

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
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

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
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
