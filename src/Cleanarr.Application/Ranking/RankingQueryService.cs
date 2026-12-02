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
    IRankingScheduler scheduler,
    ISeerrRequestHistoryProvider requests,
    ISeerrRequesterDirectory requesterDirectory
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

        // A per-volume outcome means the snapshots share one run whose fingerprint matches the layout, so its
        // allocations describe them.
        var allocations = recommendations.MeasurementStatus == StorageMeasurementStatus.PerVolume && snapshots.Count > 0
            ? await snapshotStore
                .GetAllocationsAsync(snapshots[0].RunId, cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<int, StorageAllocation>();

        var requesters = new Dictionary<int, SeerrRequestDisplay>();

        foreach (var snapshot in snapshots)
            if (requesterDirectory.Find(SeerrRequestLibrary.Movies, snapshot.RunId, snapshot.Movie.TmdbId) is { } entry)
                requesters[snapshot.Movie.TmdbId] = entry;

        return new()
        {
            LatestRun = latestRun,
            Snapshots = snapshots,
            Recommendations = recommendations,
            ShowSeerrRequests = requests.IsConfigured ||
                                snapshots.Any(snapshot => snapshot.Requests is not null) ||
                                RunTriedSeerr(latestRun, snapshots),
            Requesters = requesters,
            StorageAllocations = allocations,
        };
    }

    /// <summary>
    ///     Whether the run the snapshots came from recorded a Seerr failure, as it does when the request rule is on and
    ///     Seerr is unconfigured or down. Only the latest run's failures are loaded, so an older snapshot run counts
    ///     only through its snapshots.
    /// </summary>
    private static bool RunTriedSeerr(RankingRunRecord? latestRun, IReadOnlyList<RankingSnapshot> snapshots) =>
        latestRun is not null &&
        snapshots.Count > 0 &&
        snapshots[0].RunId == latestRun.RunId &&
        latestRun.Failures.Any(failure => failure.Source == SeerrRequestFailures.Source);

    public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
        scheduler.TriggerManualRunAsync(cancellationToken);
}
