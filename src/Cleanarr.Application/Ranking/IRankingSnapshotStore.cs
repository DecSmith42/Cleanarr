namespace Cleanarr.Application.Ranking;

/// <summary>
///     Persists and retrieves ranking snapshots. Implemented by infrastructure (EF Core/SQLite); a
///     single run's snapshots must be saved atomically so a failed run never leaves a partial result
///     visible as the latest snapshot set.
/// </summary>
public interface IRankingSnapshotStore
{
    Task SaveAsync(Guid runId, IReadOnlyList<RankingSnapshot> snapshots, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the snapshot for <paramref name="tmdbId" /> from the latest completed run, or null when that run
    ///     has no snapshot for the movie (or no run has completed).
    /// </summary>
    Task<RankingSnapshot?> GetLatestForMovieAsync(int tmdbId, CancellationToken cancellationToken = default);
}
