using Cleanarr.Application.Ranking;

namespace Cleanarr.Application.Tests.Ranking;

/// <summary>
///     The default <see cref="IRankingRunStore.GetLatestCompletedAsync" /> reads only the latest run of any status, so
///     a store that does not override it fails closed while a newer run failed or is running.
/// </summary>
public sealed class RankingRunStoreDefaultsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task DefaultLatestCompleted_ReturnsTheLatestRunWhenItCompleted()
    {
        var run = Run(RankingRunStatus.Completed);
        IRankingRunStore store = new LatestOnlyStore(run);

        Assert.Same(run, await store.GetLatestCompletedAsync());
    }

    [Theory]
    [InlineData(RankingRunStatus.Running)]
    [InlineData(RankingRunStatus.Failed)]
    public async Task DefaultLatestCompleted_IsNullWhenTheLatestRunDidNotComplete(RankingRunStatus status)
    {
        IRankingRunStore store = new LatestOnlyStore(Run(status));

        Assert.Null(await store.GetLatestCompletedAsync());
    }

    [Fact]
    public async Task DefaultLatestCompleted_IsNullWithNoRun()
    {
        IRankingRunStore store = new LatestOnlyStore(null);

        Assert.Null(await store.GetLatestCompletedAsync());
    }

    private static RankingRunRecord Run(RankingRunStatus status) =>
        new()
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now,
            Status = status,
            PolicyVersion = 1,
            Failures = [],
        };

    private sealed class LatestOnlyStore(RankingRunRecord? latest) : IRankingRunStore
    {
        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            string? storageLayoutFingerprint,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> GetStorageLayoutFingerprintAsync(Guid runId, CancellationToken cancellationToken = default) =>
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
}
