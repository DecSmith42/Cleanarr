namespace Cleanarr.Application.Ranking;

/// <summary>
///     The query surface the UI uses to read ranking results and to request a manual refresh. Reading is
///     separated from the run orchestration itself: this service only composes already-persisted state and
///     the current recommendation outcome, and delegates a manual trigger to <see cref="IRankingScheduler" />
///     so no-overlap with scheduled runs is preserved.
/// </summary>
public interface IRankingQueryService
{
    Task<RankingOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Like <see cref="GetOverviewAsync(CancellationToken)" />, but leaves out movies the caller has deleted since
    ///     the latest run, so recommendations are recalculated without them.
    /// </summary>
    Task<RankingOverview> GetOverviewAsync(
        IReadOnlySet<int> excludedTmdbIds,
        CancellationToken cancellationToken = default);

    Task TriggerManualRunAsync(CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="IRankingQueryService" /> composing the run store, snapshot store, and recommendation
///     workflow.
/// </summary>
public sealed class RankingQueryService(
    IRankingRunStore runStore,
    IRankingSnapshotStore snapshotStore,
    IStorageRecommendationWorkflow recommendationWorkflow,
    IRankingScheduler scheduler
) : IRankingQueryService
{
    public Task<RankingOverview> GetOverviewAsync(CancellationToken cancellationToken = default) =>
        GetOverviewAsync(new HashSet<int>(), cancellationToken);

    public async Task<RankingOverview> GetOverviewAsync(
        IReadOnlySet<int> excludedTmdbIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(excludedTmdbIds);

        var latestRun = await runStore
            .GetLatestAsync(cancellationToken)
            .ConfigureAwait(false);

        var snapshots = await snapshotStore
            .GetLatestAsync(cancellationToken)
            .ConfigureAwait(false);

        if (excludedTmdbIds.Count > 0)
            snapshots = snapshots
                .Where(snapshot => !excludedTmdbIds.Contains(snapshot.Movie.TmdbId))
                .ToList();

        var recommendations = await recommendationWorkflow
            .RecommendAsync(snapshots, cancellationToken)
            .ConfigureAwait(false);

        return new()
        {
            LatestRun = latestRun,
            Snapshots = snapshots,
            Recommendations = recommendations,
        };
    }

    public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
        scheduler.TriggerManualRunAsync(cancellationToken);
}
