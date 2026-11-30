namespace Cleanarr.Application.Storage;

/// <summary>
///     Orchestrates producing a <see cref="StorageRecommendationOutcome" /> from the latest ranking
///     snapshots and current storage measurement. Measurement availability/freshness is decided here, and a
///     volume that cannot be measured withholds recommendations rather than failing the caller;
///     which movies to pick and where to stop is delegated entirely to
///     <see cref="IStorageRecommendationSelector" />, which is never invoked unless the measurement is
///     both present and fresh. Recommendations are also withheld when the ranking used another policy version, is
///     stale or future-dated, or predates a company or Radarr-tag rule, which snapshots hold no data to re-check.
///     Snapshots now covered by an active movie, manual, or person protection rule are left out of selection even
///     when the rule was added after the ranking run. In volume mode (a non-legacy <see cref="StorageLayout" />) every
///     outcome is <see cref="StorageMeasurementStatus.Unavailable" /> with
///     <see cref="StorageVolumeMode.RecommendationsUnavailableReason" />, because per-volume recommendations are not
///     implemented yet; nothing is measured or selected.
/// </summary>
public sealed class StorageRecommendationWorkflow(
    IStorageMeasurementProvider measurementProvider,
    IRankingSnapshotStore snapshotStore,
    IScoringPolicyProvider policyProvider,
    IProtectionRuleStore protectionRuleStore,
    IStorageRecommendationSelector selector,
    IClock clock,
    StorageLayout storageLayout
) : IStorageRecommendationWorkflow
{
    /// <summary>A workflow for the legacy single-path layout.</summary>
    public StorageRecommendationWorkflow(
        IStorageMeasurementProvider measurementProvider,
        IRankingSnapshotStore snapshotStore,
        IScoringPolicyProvider policyProvider,
        IProtectionRuleStore protectionRuleStore,
        IStorageRecommendationSelector selector,
        IClock clock) : this(measurementProvider,
        snapshotStore,
        policyProvider,
        protectionRuleStore,
        selector,
        clock,
        StorageLayout.Empty) { }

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
        // Fail closed: volume mode has no single figure to recommend against until per-volume recommendations exist.
        if (!storageLayout.IsLegacy)
            return StorageRecommendationOutcome.Unavailable(StorageVolumeMode.RecommendationsUnavailableReason);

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

        var rules = await protectionRuleStore
            .GetActiveRulesAsync(cancellationToken)
            .ConfigureAwait(false);

        if (GetOutdatedRankingReason(snapshots, policy, rules, now) is { } reason)
            return StorageRecommendationOutcome.RankingOutdated(reason);

        var protectionPolicy = ProtectionPolicyFactory.FromRules(rules);

        var candidates = snapshots
            .Where(snapshot => !IsProtectedByCurrentRules(snapshot, protectionPolicy))
            .ToList();

        var recommendations = selector.Select(candidates, measurement.FreeBytes, policy.FreeSpaceBufferBytes, now);

        return StorageRecommendationOutcome.Available(recommendations);
    }

    private static string? GetOutdatedRankingReason(
        IReadOnlyList<RankingSnapshot> snapshots,
        ScoringPolicyContext policy,
        IReadOnlyList<ProtectionRuleDefinition> rules,
        DateTimeOffset now)
    {
        if (snapshots.Any(snapshot => snapshot.PolicyVersion != policy.PolicyVersion))
            return "The movie scoring policy changed after the latest ranking.";

        if (snapshots.Any(snapshot => snapshot.IsRankable &&
                                      (snapshot.CalculatedAtUtc > now ||
                                       now - snapshot.CalculatedAtUtc > policy.DataFreshnessThreshold)))
            return "The latest ranking is stale or future-dated.";

        return rules.Any(rule => rule.Reason is ProtectionReason.AllowlistedCompany or ProtectionReason.RadarrTag &&
                                 snapshots.Any(snapshot => rule.UpdatedUtc >= snapshot.CalculatedAtUtc))
            ? "A company or Radarr-tag protection rule was added or updated after the latest ranking."
            : null;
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
