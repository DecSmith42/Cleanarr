using System.Data.Common;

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
///     when the rule was added after the ranking run.
///     <para>
///         Movies a deletion attempt may have changed since the snapshots' run started are excluded, never withheld,
///         in both modes, by the same rule as TV (design 06 D17, <see cref="DeletionChanges.Classify" />): an
///         unreviewed Pending Movie entry of any age, or one that sent a DELETE and completed (or was reviewed) at or
///         after the run start, the earliest snapshot <see cref="RankingSnapshot.CalculatedAtUtc" />. Snapshots match
///         entries by Radarr movie ID. When the audit trail cannot be read the preview is withheld with
///         <see cref="DeletionHistoryUnavailableReason" />.
///     </para>
///     <para>
///         In volume mode (a non-legacy <see cref="StorageLayout" />) the outcome is
///         <see cref="StorageMeasurementStatus.PerVolume" />, built by <see cref="MultiVolumeRecommendationPlanner" />
///         from one measurement set and the allocations stored with the snapshots. The layout fingerprint and the
///         allocations are read from the run the snapshots belong to, never from the latest run. Every library-level
///         check withholds every group: no Radarr mapping, a run with no or another fingerprint, and each of the
///         outdated-ranking checks above. The legacy branch is unchanged.
///     </para>
/// </summary>
public sealed class StorageRecommendationWorkflow(
    IStorageMeasurementProvider measurementProvider,
    IRankingSnapshotStore snapshotStore,
    IScoringPolicyProvider policyProvider,
    IProtectionRuleStore protectionRuleStore,
    IStorageRecommendationSelector selector,
    IClock clock,
    StorageLayout storageLayout,
    IRankingRunStore runStore,
    IStorageVolumeMeasurementService volumeMeasurements,
    IDeletionAuditHistory deletions
) : IStorageRecommendationWorkflow
{
    /// <summary>Why the movie preview is withheld when the deletion audit trail cannot be read.</summary>
    public const string DeletionHistoryUnavailableReason =
        "The deletion audit trail could not be read, so movies changed by deletions cannot be excluded; try again.";

    /// <summary>A workflow for the legacy single-path layout, which never reads a run store or measures volumes.</summary>
    public StorageRecommendationWorkflow(
        IStorageMeasurementProvider measurementProvider,
        IRankingSnapshotStore snapshotStore,
        IScoringPolicyProvider policyProvider,
        IProtectionRuleStore protectionRuleStore,
        IStorageRecommendationSelector selector,
        IClock clock,
        IDeletionAuditHistory deletions) : this(measurementProvider,
        snapshotStore,
        policyProvider,
        protectionRuleStore,
        selector,
        clock,
        StorageLayout.Empty,
        LegacyOnlyRunStore.Instance,
        new UnconfiguredStorageVolumeMeasurementService(StorageLayout.Empty),
        deletions) { }

    public Task<StorageRecommendationOutcome> RecommendAsync(CancellationToken cancellationToken = default) =>
        RecommendCoreAsync(snapshotStore.GetLatestAsync, null, cancellationToken);

    public Task<StorageRecommendationOutcome> RecommendAsync(
        IReadOnlyList<RankingSnapshot> snapshots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        return RecommendCoreAsync(_ => Task.FromResult(snapshots), null, cancellationToken);
    }

    public Task<StorageRecommendationOutcome> RecommendAsync(
        IReadOnlyList<RankingSnapshot> snapshots,
        StorageVolumeMeasurementSet measurements,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(measurements);

        return RecommendCoreAsync(_ => Task.FromResult(snapshots), measurements, cancellationToken);
    }

    /// <summary>
    ///     Plans per-volume movie recommendations: each available group selects with
    ///     <paramref name="recommendationSelector" /> over the candidates allocated to its members. A candidate with no
    ///     allocation is <see cref="StorageAllocationCode.PathMissing" />.
    /// </summary>
    internal static VolumePlan<RankingSnapshot, StorageRecommendationSet> PlanMovies(
        StorageLayout layout,
        StorageVolumeMeasurementSet measurements,
        IReadOnlyList<RankingSnapshot> candidates,
        IReadOnlyDictionary<int, StorageAllocation> allocations,
        ScoringPolicyContext policy,
        IStorageRecommendationSelector recommendationSelector,
        DateTimeOffset now) =>
        MultiVolumeRecommendationPlanner.Plan(measurements,
            layout.VolumesFor(StorageSource.Radarr),
            candidates,
            snapshot => allocations.GetValueOrDefault(snapshot.Movie.TmdbId) ?? MissingAllocation,
            snapshot => snapshot.IsRankable,
            policy.StorageMeasurementFreshnessThreshold,
            now,
            (items, group) => recommendationSelector.Select(items, group.FreeBytes, policy.FreeSpaceBufferBytes, now));

    /// <summary>The count and reclaimable bytes of a group's selection that are allocated to one member volume.</summary>
    internal static (int Count, long Bytes) SelectedOn(
        StorageRecommendationSet set,
        StorageVolumeName volume,
        IReadOnlyDictionary<int, StorageAllocation> allocations)
    {
        var items = set
            .Items
            .Where(item => allocations.GetValueOrDefault(item.Movie.TmdbId)?.Volume == volume)
            .ToList();

        return (items.Count,
            items.Aggregate(0L, (sum, item) => StorageVolumeRunRecords.AddSaturating(sum, item.ReclaimableBytes)));
    }

    private static StorageAllocation MissingAllocation =>
        StorageAllocation.NotAllocated(StorageAllocationCode.PathMissing);

    private async Task<StorageRecommendationOutcome> RecommendCoreAsync(
        Func<CancellationToken, Task<IReadOnlyList<RankingSnapshot>>> getSnapshots,
        StorageVolumeMeasurementSet? measurements,
        CancellationToken cancellationToken)
    {
        if (!storageLayout.IsLegacy)
            return await RecommendPerVolumeAsync(getSnapshots, measurements, cancellationToken)
                .ConfigureAwait(false);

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

        // Read last, immediately before selection, so an attempt that completed meanwhile is not missed.
        if (await ReadChangesAsync(snapshots, cancellationToken)
                .ConfigureAwait(false) is not { } changed)
            return StorageRecommendationOutcome.Unavailable(DeletionHistoryUnavailableReason);

        var protectionPolicy = ProtectionPolicyFactory.FromRules(rules);

        var candidates = snapshots
            .Where(snapshot => !IsChanged(snapshot, changed) && !IsProtectedByCurrentRules(snapshot, protectionPolicy))
            .ToList();

        var excluded = Excluded(snapshots, changed);

        var recommendations = selector.Select(candidates, measurement.FreeBytes, policy.FreeSpaceBufferBytes, now);

        // Automation checks the preview's own measurement against its own (design 08 section 8.2 step 8).
        return StorageRecommendationOutcome.Available(recommendations with
            {
                StorageTotalBytes = measurement.TotalBytes,
                StorageAsOfUtc = measurement.AsOfUtc,
            },
            excluded.Changed,
            excluded.Pending);
    }

    private async Task<StorageRecommendationOutcome> RecommendPerVolumeAsync(
        Func<CancellationToken, Task<IReadOnlyList<RankingSnapshot>>> getSnapshots,
        StorageVolumeMeasurementSet? measurements,
        CancellationToken cancellationToken)
    {
        if (storageLayout.VolumesFor(StorageSource.Radarr).Count == 0)
            return StorageRecommendationOutcome.Unavailable(StorageVolumeMode.NoRadarrMappingsReason);

        var snapshots = await getSnapshots(cancellationToken)
            .ConfigureAwait(false);

        if (snapshots.Count == 0)
            return StorageRecommendationOutcome.PerVolume([], []);

        var runIds = snapshots
            .Select(snapshot => snapshot.RunId)
            .Distinct()
            .ToList();

        if (runIds.Count != 1)
            return StorageRecommendationOutcome.RankingOutdated(StorageVolumeMode.MixedRunsReason);

        var runId = runIds[0];

        var fingerprint = await runStore
            .GetStorageLayoutFingerprintAsync(runId, cancellationToken)
            .ConfigureAwait(false);

        if (fingerprint is null)
            return StorageRecommendationOutcome.RankingOutdated(StorageVolumeMode.RankingPredatesLayoutReason);

        if (!string.Equals(fingerprint, storageLayout.Fingerprint, StringComparison.Ordinal))
            return StorageRecommendationOutcome.RankingOutdated(StorageVolumeMode.LayoutChangedReason);

        var policy = await policyProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var rules = await protectionRuleStore
            .GetActiveRulesAsync(cancellationToken)
            .ConfigureAwait(false);

        // Checked before measuring, so an outdated ranking never waits for every volume, and again after it, because
        // the freshness threshold moves with the clock.
        if (GetOutdatedRankingReason(snapshots, policy, rules, clock.UtcNow) is { } earlyReason)
            return StorageRecommendationOutcome.RankingOutdated(earlyReason);

        var allocations = await snapshotStore
            .GetAllocationsAsync(runId, cancellationToken)
            .ConfigureAwait(false);

        var set = measurements ??
                  await volumeMeasurements
                      .MeasureAsync(cancellationToken)
                      .ConfigureAwait(false);

        // Read after measuring, so a measurement taken during this call is never future-dated against it.
        var now = clock.UtcNow;

        // Reloaded after measuring, which can take a while, so a policy or rule saved meanwhile is never missed.
        policy = await policyProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        rules = await protectionRuleStore
            .GetActiveRulesAsync(cancellationToken)
            .ConfigureAwait(false);

        if (GetOutdatedRankingReason(snapshots, policy, rules, now) is { } reason)
            return StorageRecommendationOutcome.RankingOutdated(reason);

        // Read after measuring, immediately before planning, so an attempt that completed meanwhile is not missed.
        if (await ReadChangesAsync(snapshots, cancellationToken)
                .ConfigureAwait(false) is not { } changed)
            return StorageRecommendationOutcome.Unavailable(DeletionHistoryUnavailableReason);

        var protectionPolicy = ProtectionPolicyFactory.FromRules(rules);

        // An excluded movie is in no group and never listed as unallocated.
        var candidates = snapshots
            .Where(snapshot => !IsChanged(snapshot, changed) && !IsProtectedByCurrentRules(snapshot, protectionPolicy))
            .ToList();

        var excluded = Excluded(snapshots, changed);

        var plan = PlanMovies(storageLayout, set, candidates, allocations, policy, selector, now);

        return StorageRecommendationOutcome.PerVolume([
                .. plan.Groups.Select(group => new VolumeGroupRecommendation
                {
                    GroupName = group.GroupName,
                    Members = group.Members,
                    Status = group.Status,
                    FailureCategory = group.FailureCategory,
                    FreeBytes = group.FreeBytes,
                    TotalBytes = group.TotalBytes,
                    AsOfUtc = group.AsOfUtc,
                    Set = group.Set,
                    IdenticalFiguresWarning = group.IdenticalFiguresWarning,
                    ExcludedChangedCount = CountOn(excluded.Changed, group.Members, allocations),
                    ExcludedPendingCount = CountOn(excluded.Pending, group.Members, allocations),
                }),
            ],
            [.. plan.Unallocated.Select(item => new UnallocatedItem(item.Item.Movie.TmdbId, item.Code))],
            excluded.Changed,
            excluded.Pending);
    }

    /// <summary>
    ///     The changes a deletion attempt may have made since the snapshots' run started (design 06 D17, applied to
    ///     movies), or null when the audit trail cannot be read, which withholds the preview. The run start is the
    ///     earliest snapshot calculation time, which precedes the run's Radarr read.
    /// </summary>
    private async Task<DeletionChangedTargets?> ReadChangesAsync(
        IReadOnlyList<RankingSnapshot> snapshots,
        CancellationToken cancellationToken)
    {
        if (snapshots.Count == 0)
            return DeletionChangedTargets.None;

        try
        {
            return await deletions
                .GetSentSinceAsync(snapshots.Min(snapshot => snapshot.CalculatedAtUtc),
                    DeletionAttemptResolution.KindsFor(AutomationLibrary.Movies),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Whether a deletion attempt names the snapshot's Radarr movie. Audit entries are keyed by Radarr ID, and the only
    ///     movie delete path takes it from the snapshot, so a snapshot with no Radarr ID has no attempt to match.
    /// </summary>
    private static bool IsChanged(RankingSnapshot snapshot, DeletionChangedTargets changed) =>
        snapshot.Movie.RadarrId is { } radarrId && changed.Contains(radarrId);

    /// <summary>
    ///     The TMDb IDs of the excluded rankable snapshots, completed and pending apart. A snapshot that was never a
    ///     candidate is not reported, because excluding it changes nothing.
    /// </summary>
    private static (IReadOnlySet<int> Changed, IReadOnlySet<int> Pending) Excluded(
        IReadOnlyList<RankingSnapshot> snapshots,
        DeletionChangedTargets changed)
    {
        HashSet<int> completed = [];
        HashSet<int> pending = [];

        foreach (var snapshot in snapshots)
        {
            if (!snapshot.IsRankable || snapshot.Movie.RadarrId is not { } radarrId)
                continue;

            if (changed.Pending.Contains(radarrId))
                pending.Add(snapshot.Movie.TmdbId);
            else if (changed.Completed.Contains(radarrId))
                completed.Add(snapshot.Movie.TmdbId);
        }

        return (completed, pending);
    }

    /// <summary>How many of the excluded movies are allocated to one of the group's member volumes.</summary>
    private static int CountOn(
        IReadOnlySet<int> excludedTmdbIds,
        IReadOnlyList<StorageVolumeName> members,
        IReadOnlyDictionary<int, StorageAllocation> allocations) =>
        excludedTmdbIds.Count(id => allocations.GetValueOrDefault(id)?.Volume is { } volume && members.Contains(volume));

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

    /// <summary>
    ///     The run store of the legacy constructor. The legacy branch never reads a run, so every call throws rather than
    ///     inventing a run.
    /// </summary>
    private sealed class LegacyOnlyRunStore : IRankingRunStore
    {
        public static readonly LegacyOnlyRunStore Instance = new();

        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            string? storageLayoutFingerprint,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> GetStorageLayoutFingerprintAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CompleteRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            long? storageFreeBytes,
            long? storageTotalBytes,
            DateTimeOffset? storageAsOfUtc,
            int? recommendationItemCount,
            long? recommendationTotalReclaimedBytes,
            IReadOnlyList<RankingRunSourceFailure>? failures = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task FailRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            IReadOnlyList<RankingRunSourceFailure> failures,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
