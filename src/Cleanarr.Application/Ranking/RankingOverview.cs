namespace Cleanarr.Application.Ranking;

/// <summary>
///     A read model for the ranking UI: the latest run's lifecycle record (status, timestamps, policy
///     version, storage measurement, recommendation totals, and independent source failures), the latest
///     per-movie snapshots, and the current storage-recommendation outcome. Any element may be absent when
///     no run has completed yet or when storage measurements are unavailable/stale.
/// </summary>
public sealed record RankingOverview
{
    public RankingRunRecord? LatestRun { get; init; }

    public required IReadOnlyList<RankingSnapshot> Snapshots { get; init; }

    public required StorageRecommendationOutcome Recommendations { get; init; }

    /// <summary>
    ///     Whether the details show the "Seerr requests" block: Seerr is configured, or the snapshots' run read or
    ///     tried to read it. False when Seerr is unconfigured and the run never needed it.
    /// </summary>
    public bool ShowSeerrRequests { get; init; }

    /// <summary>
    ///     The in-memory requester entries for the snapshots' run, keyed by TMDb movie ID. Empty after a restart until
    ///     the next run completes. Requester names are user activity data and are never persisted or logged.
    /// </summary>
    public IReadOnlyDictionary<int, SeerrRequestDisplay> Requesters { get; init; } =
        new Dictionary<int, SeerrRequestDisplay>();

    /// <summary>
    ///     The storage allocations of the snapshots' run, keyed by TMDb ID, read only when <see cref="Recommendations" />
    ///     is <see cref="StorageMeasurementStatus.PerVolume" />, so they always belong to a run ranked under the current
    ///     storage layout; empty otherwise. A snapshot missing from them is <c>storage-path-missing</c>, never allocated.
    /// </summary>
    public IReadOnlyDictionary<int, StorageAllocation> StorageAllocations { get; init; } =
        new Dictionary<int, StorageAllocation>();
}
