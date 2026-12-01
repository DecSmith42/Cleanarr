using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public sealed class TvRankingSettingsService(
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ISeerrRequestHistoryProvider requests
) : ITvRankingSettingsService
{
    public bool IsSeerrConfigured => requests.IsConfigured;

    public Task<TvPolicySettings> GetPolicyAsync(CancellationToken cancellationToken = default) =>
        policies.GetCurrentAsync(cancellationToken);

    public async Task<TvPolicySettings> SavePolicyAsync(
        TvPolicySettings policy,
        CancellationToken cancellationToken = default)
    {
        TvMapping
            .ToDomain(policy)
            .Validate();

        RecentlyRequestedWindowLimits.Validate(policy.RecentlyRequestedGracePeriod, nameof(policy));

        return await policies
            .SaveNewVersionAsync(policy, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TvProtectionRule>> GetActiveProtectionRulesAsync(
        CancellationToken cancellationToken = default) =>
        protections.GetActiveAsync(cancellationToken);

    public Task<TvProtectionRule> SaveProtectionRuleAsync(
        TvProtectionRule rule,
        CancellationToken cancellationToken = default)
    {
        if (rule.ExternalId <= 0 ||
            string.IsNullOrWhiteSpace(rule.DisplayLabel) ||
            !Enum.IsDefined(rule.Kind) ||
            (rule.Kind == TvProtectionKind.Person && (rule.Role is null || !Enum.IsDefined(rule.Role.Value))) ||
            (rule.Kind != TvProtectionKind.Person && rule.Role is not null))
            throw new ArgumentException("A positive TV identifier, label, and a valid person-only role are required.",
                nameof(rule));

        if ((rule.Kind == TvProtectionKind.Season && rule.SeasonNumber is not >= 0) ||
            (rule.Kind != TvProtectionKind.Season && rule.SeasonNumber is not null))
            throw new ArgumentException("A season number (0 or more) is required for a Season rule and only for one.",
                nameof(rule));

        return protections.SaveAsync(rule with
            {
                DisplayLabel = rule.DisplayLabel.Trim(),
            },
            cancellationToken);
    }

    public Task DeactivateProtectionRuleAsync(Guid id, CancellationToken cancellationToken = default) =>
        protections.DeactivateAsync(id, cancellationToken);
}

public sealed class TvRankingProgressTracker : ITvRankingProgressReporter
{
    private readonly Lock _sync = new();
    private TvRankingProgress? _current;

    public TvRankingProgress? Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public void Report(TvRankingProgressPhase phase, string phaseLabel, int currentItem = 0, int? totalItems = null)
    {
        if (!Enum.IsDefined(phase) || string.IsNullOrWhiteSpace(phaseLabel) || currentItem < 0 || totalItems is < 0)
            throw new ArgumentException("Progress requires a phase and nonnegative counts.");

        lock (_sync)
        {
            _current = new(phase, phaseLabel, currentItem, totalItems);
        }
    }

    public void Complete()
    {
        lock (_sync)
        {
            _current = null;
        }
    }
}

public sealed class NullTvStorageMeasurementProvider : ITvStorageMeasurementProvider
{
    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<StorageMeasurement?>(null);
}

public interface ITvStorageRecommendationWorkflow
{
    /// <summary>
    ///     Recommends from <paramref name="snapshots" />. In volume mode there is no run context here, so every preview is
    ///     withheld; callers that have the run use the other overload.
    /// </summary>
    Task<TvStorageRecommendation> RecommendAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Recommends from <paramref name="snapshots" />, which all belong to the run described by
    ///     <paramref name="run" />. Volume mode reads the run's fingerprint and allocations from it and plans per volume
    ///     against <paramref name="measurements" />, or a new measurement set when it is null. The legacy layout ignores
    ///     both and behaves as the other overload.
    /// </summary>
    Task<TvStorageRecommendation> RecommendAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        TvStorageRunContext run,
        StorageVolumeMeasurementSet? measurements,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Produces the TV storage preview. The legacy single-path branch is unchanged. In volume mode (a non-legacy
///     <see cref="StorageLayout" />) it applies the same library-level checks, then plans per volume group with
///     <see cref="MultiVolumeRecommendationPlanner" /> and <see cref="SeriesRecommendationSelector" />, each group against
///     its own deficit. No Sonarr mapping, a missing run context, or a run with no or another layout fingerprint withholds
///     every group. Design 06's changed-series exclusion (06-D17) and season preview do not exist yet: the PR that adds
///     them applies the exclusion before grouping and withholds the season preview with
///     <see cref="StorageVolumeMode.SeasonPreviewUnavailableReason" /> (design 06 section 9).
/// </summary>
public sealed class TvStorageRecommendationWorkflow(
    ITvStorageMeasurementProvider storage,
    ITvProtectionStore protections,
    IClock clock,
    StorageLayout storageLayout,
    IStorageVolumeMeasurementService volumeMeasurements
) : ITvStorageRecommendationWorkflow
{
    /// <summary>A workflow for the legacy single-path layout.</summary>
    public TvStorageRecommendationWorkflow(
        ITvStorageMeasurementProvider storage,
        ITvProtectionStore protections,
        IClock clock) : this(storage, protections, clock, StorageLayout.Empty) { }

    /// <summary>A workflow whose volume mode, if any, can never measure: every volume reads as failed.</summary>
    public TvStorageRecommendationWorkflow(
        ITvStorageMeasurementProvider storage,
        ITvProtectionStore protections,
        IClock clock,
        StorageLayout storageLayout) : this(storage,
        protections,
        clock,
        storageLayout,
        new UnconfiguredStorageVolumeMeasurementService(storageLayout)) { }

    public Task<TvStorageRecommendation> RecommendAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken = default) =>
        storageLayout.IsLegacy
            ? RecommendLegacyAsync(snapshots, policy, cancellationToken)
            : Task.FromResult(Unavailable(StorageVolumeMode.TvRunContextMissingReason));

    public Task<TvStorageRecommendation> RecommendAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        TvStorageRunContext run,
        StorageVolumeMeasurementSet? measurements,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        return storageLayout.IsLegacy
            ? RecommendLegacyAsync(snapshots, policy, cancellationToken)
            : RecommendPerVolumeAsync(snapshots, policy, run, measurements, cancellationToken);
    }

    /// <summary>The count and stored bytes of a group's selection that are allocated to one member volume.</summary>
    internal static (int Count, long Bytes) SelectedOn(
        TvVolumeGroupRecommendation group,
        StorageVolumeName volume,
        IReadOnlyDictionary<int, StorageAllocation> allocations)
    {
        var items = group
            .Items
            .Where(item => allocations.GetValueOrDefault(item.SonarrId)?.Volume == volume)
            .ToList();

        return (items.Count,
            items.Aggregate(0L, (sum, item) => StorageVolumeRunRecords.AddSaturating(sum, item.StoredBytes)));
    }

    /// <summary>The TV groups as plan entries, so the run records them the same way as movies.</summary>
    internal static IReadOnlyList<VolumeGroupPlan<TvVolumeGroupRecommendation>>? ToPlan(
        TvStorageRecommendation recommendation) =>
        recommendation.IsPerVolume
            ? [
                .. recommendation.Volumes.Select(group => new VolumeGroupPlan<TvVolumeGroupRecommendation>
                {
                    GroupName = group.GroupName,
                    Members = group.Members,
                    Status = group.Status,
                    FailureCategory = group.FailureCategory,
                    FreeBytes = group.CurrentFreeBytes,
                    TotalBytes = group.StorageTotalBytes,
                    AsOfUtc = group.StorageAsOfUtc,
                    Set = group.Status == StorageVolumeStatus.Available
                        ? group
                        : null,
                    IdenticalFiguresWarning = group.IdenticalFiguresWarning,
                }),
            ]
            : null;

    private async Task<TvStorageRecommendation> RecommendPerVolumeAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        TvStorageRunContext run,
        StorageVolumeMeasurementSet? measurements,
        CancellationToken cancellationToken)
    {
        var sonarrVolumes = storageLayout.VolumesFor(StorageSource.Sonarr);

        if (sonarrVolumes.Count == 0)
            return Unavailable(StorageVolumeMode.NoSonarrMappingsReason);

        if (run.StorageLayoutFingerprint is null)
            return Unavailable(StorageVolumeMode.RankingPredatesLayoutReason);

        if (!string.Equals(run.StorageLayoutFingerprint, storageLayout.Fingerprint, StringComparison.Ordinal))
            return Unavailable(StorageVolumeMode.LayoutChangedReason);

        if (snapshots.Count == 0)
            return PerVolume([], []);

        var rules = await protections
            .GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);

        // Checked before measuring, so an outdated ranking never waits for every volume, and again after it, because
        // the freshness thresholds move with the clock.
        if (GetLibraryReason(snapshots, policy, rules, clock.UtcNow) is { } earlyReason)
            return Unavailable(earlyReason);

        var set = measurements ??
                  await volumeMeasurements
                      .MeasureAsync(cancellationToken)
                      .ConfigureAwait(false);

        // Read after measuring, so a measurement taken during this call is never future-dated against it.
        var now = clock.UtcNow;

        // Reloaded after measuring, which can take a while, so a protection saved meanwhile is never missed.
        rules = await protections
            .GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);

        if (GetLibraryReason(snapshots, policy, rules, now) is { } reason)
            return Unavailable(reason);

        // Design 06's changed-series exclusion (06-D17) belongs here, before grouping: it only removes candidates.
        var candidates = snapshots
            .Where(s => !HasCurrentProtection(s, rules))
            .ToList();

        VolumePlan<TvRankingItem, TvVolumeGroupRecommendation> plan;

        try
        {
            plan = MultiVolumeRecommendationPlanner.Plan(set,
                sonarrVolumes,
                candidates,
                item => run.Allocations.GetValueOrDefault(item.SonarrId) ??
                        StorageAllocation.NotAllocated(StorageAllocationCode.PathMissing),
                item => item.CanRecommend,
                policy.StorageMeasurementFreshnessThreshold,
                now,
                (items, group) => SelectGroup(items, group, policy));
        }
        catch (OverflowException)
        {
            return Unavailable("TV reclaimable size exceeds the supported numeric range.");
        }

        return PerVolume([
                .. plan.Groups.Select(group => group.Set ??
                                               new TvVolumeGroupRecommendation
                                               {
                                                   GroupName = group.GroupName,
                                                   Members = group.Members,
                                                   Status = group.Status,
                                                   FailureCategory = group.FailureCategory,
                                                   CurrentFreeBytes = group.FreeBytes,
                                                   StorageTotalBytes = group.TotalBytes,
                                                   StorageAsOfUtc = group.AsOfUtc,
                                                   TargetFreeBytes = policy.FreeSpaceBufferBytes,
                                                   IdenticalFiguresWarning = group.IdenticalFiguresWarning,
                                               }),
            ],
            [.. plan.Unallocated.Select(item => new TvUnallocatedSeries(item.Item.SonarrId, item.Code))]);
    }

    /// <summary>The library-level checks of the volume branch, the same as the single-path preview's.</summary>
    private static string? GetLibraryReason(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        IReadOnlyList<TvProtectionRule> rules,
        DateTimeOffset now)
    {
        if (snapshots.Any(s => s.PolicyVersion != policy.PolicyVersion))
            return "TV policy changed; refresh TV ranking before previewing recommendations.";

        if (snapshots.Any(s => s.CanRecommend && !SourcesAreFresh(s, policy, now)))
            return "TV ranking source data is stale or future-dated; refresh TV ranking.";

        return rules.Any(r => r.UpdatedUtc > snapshots.Min(s => s.EvaluatedUtc))
            ? "TV protections changed; refresh TV ranking before previewing recommendations."
            : null;
    }

    private static TvVolumeGroupRecommendation SelectGroup(
        IReadOnlyList<TvRankingItem> items,
        StorageVolumeGroup group,
        TvPolicySettings policy)
    {
        var deficit = Math.Max(0, policy.FreeSpaceBufferBytes - group.FreeBytes);

        var selected = new SeriesRecommendationSelector()
            .Select(items
                    .Where(s => s.CanRecommend)
                    .Select(s => new SeriesRecommendationCandidate(s.SonarrId,
                        s.TotalScore!.Value,
                        s.StoredBytes,
                        s.IsEligible,
                        s.IsProtected))
                    .ToArray(),
                deficit)
            .Select(c => items.Single(s => s.SonarrId == c.SonarrId))
            .ToArray();

        var reclaimed = selected.Aggregate(0L, (sum, s) => checked(sum + s.StoredBytes));

        return new()
        {
            GroupName = group.Name,
            Members = group.Members,
            Status = StorageVolumeStatus.Available,
            CurrentFreeBytes = group.FreeBytes,
            StorageTotalBytes = group.TotalBytes,
            StorageAsOfUtc = group.AsOfUtc,
            TargetFreeBytes = policy.FreeSpaceBufferBytes,
            TotalReclaimedBytes = reclaimed,
            TargetSatisfied = reclaimed >= deficit,
            Items = selected,
            IdenticalFiguresWarning = group.IdenticalFiguresWarning,
        };
    }

    private static TvStorageRecommendation PerVolume(
        IReadOnlyList<TvVolumeGroupRecommendation> volumes,
        IReadOnlyList<TvUnallocatedSeries> unallocated) =>
        new()
        {
            IsAvailable = false,
            IsPerVolume = true,
            UnavailableReason = StorageVolumeMode.TvShownPerVolumeReason,
            Volumes = volumes,
            Unallocated = unallocated,
        };

    private async Task<TvStorageRecommendation> RecommendLegacyAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken)
    {
        StorageMeasurement? measurement;

        try
        {
            measurement = await storage
                .GetCurrentAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (StorageMeasurementFailure.IsMeasurementFailure(ex))
        {
            return Unavailable("TV storage measurement is unavailable.");
        }

        if (measurement is null)
            return Unavailable("TV storage is not configured or is unavailable (Storage:TvPath).");

        var now = clock.UtcNow;

        if (measurement.AsOfUtc > now ||
            now - measurement.AsOfUtc > policy.StorageMeasurementFreshnessThreshold ||
            measurement.FreeBytes > measurement.TotalBytes)
            return Unavailable("TV storage measurement is stale or invalid.");

        if (snapshots.Any(s => s.PolicyVersion != policy.PolicyVersion))
            return Unavailable("TV policy changed; refresh TV ranking before previewing recommendations.");

        if (snapshots.Any(s => s.CanRecommend && !SourcesAreFresh(s, policy, now)))
            return Unavailable("TV ranking source data is stale or future-dated; refresh TV ranking.");

        var rules = await protections
            .GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);

        if (snapshots.Count > 0 && rules.Any(r => r.UpdatedUtc > snapshots.Min(s => s.EvaluatedUtc)))
            return Unavailable("TV protections changed; refresh TV ranking before previewing recommendations.");

        var deficit = Math.Max(0, policy.FreeSpaceBufferBytes - measurement.FreeBytes);
        IReadOnlyList<TvRankingItem> selected;
        long reclaimed;

        try
        {
            var candidates = snapshots
                .Where(s => s.CanRecommend && !HasCurrentProtection(s, rules))
                .Select(s => new SeriesRecommendationCandidate(s.SonarrId,
                    s.TotalScore!.Value,
                    s.StoredBytes,
                    s.IsEligible,
                    s.IsProtected))
                .ToArray();

            var result = new SeriesRecommendationSelector().Select(candidates, deficit);

            selected = result
                .Select(c => snapshots.Single(s => s.SonarrId == c.SonarrId))
                .ToArray();

            reclaimed = selected.Sum(s => s.StoredBytes);
        }
        catch (OverflowException)
        {
            return Unavailable("TV reclaimable size exceeds the supported numeric range.");
        }

        return new()
        {
            IsAvailable = true,
            CurrentFreeBytes = measurement.FreeBytes,
            StorageTotalBytes = measurement.TotalBytes,
            StorageAsOfUtc = measurement.AsOfUtc,
            TargetFreeBytes = policy.FreeSpaceBufferBytes,
            TotalReclaimedBytes = reclaimed,
            TargetSatisfied = reclaimed >= deficit,
            Items = selected,
        };
    }

    private static bool SourcesAreFresh(TvRankingItem item, TvPolicySettings policy, DateTimeOffset now) =>
        item.EvaluatedUtc <= now &&
        now - item.EvaluatedUtc <= policy.DataFreshnessThreshold &&
        item.InventoryAsOfUtc <= now &&
        now - item.InventoryAsOfUtc <= policy.DataFreshnessThreshold &&
        item.MetadataAsOfUtc is not null &&
        item.MetadataAsOfUtc <= now &&
        now - item.MetadataAsOfUtc <= policy.DataFreshnessThreshold &&
        (!policy.RuleSettings.Any(r =>
             r.IsEnabled &&
             r.RuleId is SeriesRuleIds.EpisodePlays or SeriesRuleIds.DistinctViewers or SeriesRuleIds.WatchRecency) ||
         (item.WatchAsOfUtc is not null &&
          item.WatchAsOfUtc <= now &&
          now - item.WatchAsOfUtc <= policy.DataFreshnessThreshold));

    private static bool HasCurrentProtection(TvRankingItem item, IReadOnlyList<TvProtectionRule> rules) =>
        rules.Any(rule => rule.Kind switch
        {
            TvProtectionKind.Manual => item.SonarrId == rule.ExternalId,
            TvProtectionKind.Series => item.TvdbId == rule.ExternalId,
            TvProtectionKind.Person => item.Credits.Any(c => c.PersonId == rule.ExternalId && c.Role == rule.Role),
            TvProtectionKind.Company or TvProtectionKind.SonarrTag => rule.UpdatedUtc >= item.EvaluatedUtc,
            // Any protected season blocks the whole series, which would delete it.
            TvProtectionKind.Season => item.TvdbId is > 0 && item.TvdbId == rule.ExternalId,
            _ => false,
        });

    private static TvStorageRecommendation Unavailable(string reason) =>
        new()
        {
            UnavailableReason = reason,
        };
}

public sealed class TvRankingQueryService(
    ITvRankingStore rankings,
    ITvPolicyStore policies,
    ITvStorageRecommendationWorkflow recommendations,
    IRankingScheduler scheduler,
    ISeerrRequestHistoryProvider requests,
    ISeerrRequesterDirectory requesterDirectory,
    StorageLayout? storageLayout = null
) : ITvRankingQueryService
{
    public Task<TvRankingOverview> GetOverviewAsync(CancellationToken cancellationToken = default) =>
        GetOverviewAsync(new HashSet<int>(), cancellationToken);

    public async Task<TvRankingOverview> GetOverviewAsync(
        IReadOnlySet<int> excludedSonarrIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(excludedSonarrIds);

        var latest = await rankings
            .GetLatestRunAsync(cancellationToken)
            .ConfigureAwait(false);

        var completed = await rankings
            .GetLatestCompletedRunAsync(cancellationToken)
            .ConfigureAwait(false);

        var snapshots = completed is null
            ? []
            : await rankings
                .GetSnapshotsAsync(completed.RunId, cancellationToken)
                .ConfigureAwait(false);

        if (excludedSonarrIds.Count > 0)
            snapshots = snapshots
                .Where(snapshot => !excludedSonarrIds.Contains(snapshot.SonarrId))
                .ToList();

        var policy = await policies
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var requesters = new Dictionary<int, SeerrRequestDisplay>();

        if (completed is not null)
            foreach (var snapshot in snapshots)
                if (requesterDirectory.Find(SeerrRequestLibrary.Tv, completed.RunId, snapshot.SonarrId) is { } entry)
                    requesters[snapshot.SonarrId] = entry;

        return new()
        {
            LatestRun = latest,
            SnapshotRun = completed,
            Snapshots = snapshots,
            ShowSeerrRequests = requests.IsConfigured ||
                                snapshots.Any(snapshot => snapshot.SeerrRequestCount is not null) ||
                                completed?.Failures.Any(failure => failure.Source == SeerrRequestFailures.Source) ==
                                true,
            Requesters = requesters,
            Seasons = completed is null
                ? new Dictionary<int, IReadOnlyList<TvSeasonRankingItem>>()
                : TvSeasonGrouping.BySeries(await rankings
                        .GetSeasonSnapshotsAsync(completed.RunId, cancellationToken)
                        .ConfigureAwait(false),
                    snapshots),
            Recommendations = completed is null
                ? new()
                {
                    UnavailableReason = "No completed TV ranking is available.",
                }
                : await RecommendAsync(completed, snapshots, policy, cancellationToken)
                    .ConfigureAwait(false),
        };
    }

    // Volume mode reads the fingerprint and allocations of the run the snapshots belong to, never the latest run.
    private async Task<TvStorageRecommendation> RecommendAsync(
        RankingRunRecord completed,
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken)
    {
        if (storageLayout is null || storageLayout.IsLegacy)
            return await recommendations
                .RecommendAsync(snapshots, policy, cancellationToken)
                .ConfigureAwait(false);

        var allocations = await rankings
            .GetAllocationsAsync(completed.RunId, cancellationToken)
            .ConfigureAwait(false);

        return await recommendations
            .RecommendAsync(snapshots,
                policy,
                new TvStorageRunContext(completed.StorageLayoutFingerprint, allocations),
                null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
        scheduler.TriggerManualRunAsync(RankingMediaKind.Television, cancellationToken);
}
