namespace Cleanarr.Application.Ranking;

/// <summary>
///     Persists and retrieves the lifecycle of ranking runs (started/completed timestamps, status,
///     independent source failures, policy version, and storage/recommendation totals) independently of
///     the per-movie snapshots recorded through <see cref="IRankingSnapshotStore" />. Implemented by
///     infrastructure (EF Core/SQLite).
/// </summary>
public interface IRankingRunStore
{
    /// <summary>Records a new legacy-mode run as started, with no storage layout fingerprint, and returns its ID.</summary>
    Task<Guid> StartRunAsync(
        int policyVersion,
        DateTimeOffset startedUtc,
        CancellationToken cancellationToken = default) =>
        StartRunAsync(policyVersion, startedUtc, null, cancellationToken);

    /// <summary>
    ///     Records a new run as started with the storage layout fingerprint it ranks under (null in legacy mode) and
    ///     returns its assigned run ID.
    /// </summary>
    Task<Guid> StartRunAsync(
        int policyVersion,
        DateTimeOffset startedUtc,
        string? storageLayoutFingerprint,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the storage layout fingerprint recorded on <paramref name="runId" />, or null for a legacy-mode run, a
    ///     run made before fingerprints existed, or an unknown run. Callers pass the run ID of the snapshots they use.
    /// </summary>
    Task<string?> GetStorageLayoutFingerprintAsync(Guid runId, CancellationToken cancellationToken = default);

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

    /// <summary>
    ///     Completes a volume-mode run: the single storage and recommendation columns stay null, and one record per
    ///     configured volume is saved with the failures in one save. The default implementation supports only an empty
    ///     list, so a store that cannot save volume records never drops them silently.
    /// </summary>
    Task CompleteVolumeRunAsync(
        Guid runId,
        DateTimeOffset completedUtc,
        IReadOnlyList<RankingRunSourceFailure> failures,
        IReadOnlyList<RunVolumeMeasurement> volumeMeasurements,
        CancellationToken cancellationToken = default) =>
        volumeMeasurements.Count == 0
            ? CompleteRunAsync(runId, completedUtc, null, null, null, null, null, failures, cancellationToken)
            : throw new NotSupportedException("This run store cannot save volume measurements.");

    Task FailRunAsync(
        Guid runId,
        DateTimeOffset completedUtc,
        IReadOnlyList<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken = default);

    Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     The latest completed run, with its failures, or null. The default reads only the latest run of any status,
    ///     so a store that does not override it reports no completed run whenever a newer run failed or is running,
    ///     which fails closed.
    /// </summary>
    async Task<RankingRunRecord?> GetLatestCompletedAsync(CancellationToken cancellationToken = default) =>
        await GetLatestAsync(cancellationToken)
            .ConfigureAwait(false) is { Status: RankingRunStatus.Completed } latest
            ? latest
            : null;
}
