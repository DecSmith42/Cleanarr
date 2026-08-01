namespace Cleanarr.Application.Ranking;

/// <summary>
///     Persists and retrieves the lifecycle of ranking runs (started/completed timestamps, status,
///     independent source failures, policy version, and storage/recommendation totals) independently of
///     the per-movie snapshots recorded through <see cref="IRankingSnapshotStore" />. Implemented by
///     infrastructure (EF Core/SQLite).
/// </summary>
public interface IRankingRunStore
{
    /// <summary>Records a new run as started and returns its assigned run ID.</summary>
    Task<Guid> StartRunAsync(
        int policyVersion,
        DateTimeOffset startedUtc,
        CancellationToken cancellationToken = default);

    Task CompleteRunAsync(
        Guid runId,
        DateTimeOffset completedUtc,
        long? storageFreeBytes,
        long? storageTotalBytes,
        DateTimeOffset? storageAsOfUtc,
        int? recommendationItemCount,
        long? recommendationTotalReclaimedBytes,
        IReadOnlyList<RankingRunSourceFailure>? failures = null,
        CancellationToken cancellationToken = default);

    Task FailRunAsync(
        Guid runId,
        DateTimeOffset completedUtc,
        IReadOnlyList<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken = default);

    Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default);
}
