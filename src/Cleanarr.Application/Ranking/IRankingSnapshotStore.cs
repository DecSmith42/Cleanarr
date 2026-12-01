namespace Cleanarr.Application.Ranking;

/// <summary>
///     Persists and retrieves ranking snapshots. Implemented by infrastructure (EF Core/SQLite); a
///     single run's snapshots must be saved atomically so a failed run never leaves a partial result
///     visible as the latest snapshot set.
/// </summary>
public interface IRankingSnapshotStore
{
    Task SaveAsync(Guid runId, IReadOnlyList<RankingSnapshot> snapshots, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Saves a volume-mode run's snapshots and their storage allocations in one transaction. The allocations are
    ///     keyed by TMDb ID and must name exactly the saved snapshots, one each.
    /// </summary>
    Task SaveAsync(
        Guid runId,
        IReadOnlyList<RankingSnapshot> snapshots,
        IReadOnlyDictionary<int, StorageAllocation> allocations,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the storage allocations of a completed run's snapshots, keyed by TMDb ID; empty for a run saved in
    ///     legacy mode or before allocations existed, or a run that is not completed. Callers pass the run ID of the
    ///     snapshots they use, never "the latest run". A stored row that cannot be read back exactly is returned as
    ///     unallocated, and a snapshot missing from the result must be treated as <c>storage-path-missing</c>, never as
    ///     allocated.
    /// </summary>
    Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
        Guid runId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the snapshot for <paramref name="tmdbId" /> from the latest completed run, or null when that run
    ///     has no snapshot for the movie (or no run has completed).
    /// </summary>
    Task<RankingSnapshot?> GetLatestForMovieAsync(int tmdbId, CancellationToken cancellationToken = default);
}
