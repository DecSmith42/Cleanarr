namespace Cleanarr.Application.Storage;

/// <summary>
///     Orchestrates producing a <see cref="StorageRecommendationOutcome" /> from the latest ranking
///     snapshots and current storage measurement. Measurement availability/freshness is decided here, and a
///     volume that cannot be measured withholds recommendations rather than failing the caller;
///     which movies to pick and where to stop is delegated entirely to
///     <see cref="IStorageRecommendationSelector" />, which is never invoked unless the measurement is
///     both present and fresh. Snapshots now covered by an active movie, manual, or person protection rule are
///     withheld from selection even when the rule was added after the ranking run; company and Radarr-tag rules
///     need data snapshots do not store, so they are enforced by execution-time deletion revalidation.
/// </summary>
public sealed class StorageRecommendationWorkflow(
    IStorageMeasurementProvider measurementProvider,
    IRankingSnapshotStore snapshotStore,
    IScoringPolicyProvider policyProvider,
    IProtectionRuleStore protectionRuleStore,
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
        StorageMeasurement? measurement;

        try
        {
            measurement = await measurementProvider
                .GetCurrentAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (StorageMeasurementFailure.IsMeasurementFailure(ex))
        {
            return StorageRecommendationOutcome.Failed();
        }

        if (measurement is null)
            return StorageRecommendationOutcome.Unavailable();

        var policy = await policyProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var now = clock.UtcNow;
        var age = now - measurement.AsOfUtc;

        if (age > policy.StorageMeasurementFreshnessThreshold)
            return StorageRecommendationOutcome.Stale();

        var snapshots = await getSnapshots(cancellationToken)
            .ConfigureAwait(false);

        var protectionPolicy = ProtectionPolicyFactory.FromRules(await protectionRuleStore
            .GetActiveRulesAsync(cancellationToken)
            .ConfigureAwait(false));

        var candidates = snapshots
            .Where(snapshot => !IsProtectedByCurrentRules(snapshot, protectionPolicy))
            .ToList();

        var recommendations = selector.Select(candidates, measurement.FreeBytes, policy.FreeSpaceBufferBytes, now);

        return StorageRecommendationOutcome.Available(recommendations);
    }

    private static bool IsProtectedByCurrentRules(RankingSnapshot snapshot, ProtectionPolicy protectionPolicy)
    {
        var tmdbId = snapshot.Movie.TmdbId;

        if (protectionPolicy.AllowlistedMovieTmdbIds.Contains(tmdbId) ||
            protectionPolicy.ManuallyProtectedMovieTmdbIds.Contains(tmdbId))
            return true;

        if (protectionPolicy.AllowlistedPeople.Count == 0)
            return false;

        // Without the TMDb credits the snapshot was ranked from, a person rule cannot be ruled out.
        var creditsKnown = snapshot.SourceDataTimestamps.TryGetValue(RankingInputGatherer.SourceNames.Tmdb,
                               out var creditsAsOfUtc) &&
                           creditsAsOfUtc is not null;

        return !creditsKnown ||
               snapshot.People.Any(credit => protectionPolicy.AllowlistedPeople.Any(person =>
                   person.TmdbPersonId == credit.TmdbPersonId && person.Role == credit.Role));
    }
}
