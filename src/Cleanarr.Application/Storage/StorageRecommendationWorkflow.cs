namespace Cleanarr.Application.Storage;

/// <summary>
///     Orchestrates producing a <see cref="StorageRecommendationOutcome" /> from the latest ranking
///     snapshots and current storage measurement. Measurement availability/freshness is decided here;
///     which movies to pick and where to stop is delegated entirely to
///     <see cref="IStorageRecommendationSelector" />, which is never invoked unless the measurement is
///     both present and fresh.
/// </summary>
public sealed class StorageRecommendationWorkflow(
    IStorageMeasurementProvider measurementProvider,
    IRankingSnapshotStore snapshotStore,
    IScoringPolicyProvider policyProvider,
    IStorageRecommendationSelector selector,
    IClock clock
) : IStorageRecommendationWorkflow
{
    public Task<StorageRecommendationOutcome> RecommendAsync(CancellationToken cancellationToken = default) =>
        RecommendCoreAsync(snapshotStore.GetLatestAsync, cancellationToken);

    public Task<StorageRecommendationOutcome> RecommendAsync(
        IReadOnlyList<RankingSnapshot> snapshots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        return RecommendCoreAsync(_ => Task.FromResult(snapshots), cancellationToken);
    }

    private async Task<StorageRecommendationOutcome> RecommendCoreAsync(
        Func<CancellationToken, Task<IReadOnlyList<RankingSnapshot>>> getSnapshots,
        CancellationToken cancellationToken)
    {
        var measurement = await measurementProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        if (measurement is null)
            return StorageRecommendationOutcome.Unavailable();

        var policy = await policyProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var now = clock.UtcNow;
        var age = now - measurement.AsOfUtc;

        if (age > policy.StorageMeasurementFreshnessThreshold)
            return StorageRecommendationOutcome.Stale();

        var candidates = await getSnapshots(cancellationToken)
            .ConfigureAwait(false);

        var recommendations = selector.Select(candidates, measurement.FreeBytes, policy.FreeSpaceBufferBytes, now);

        return StorageRecommendationOutcome.Available(recommendations);
    }
}
