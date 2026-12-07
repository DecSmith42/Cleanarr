using System.Data.Common;
using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public sealed class TvRankingSettingsService(
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ISeerrRequestHistoryProvider requests,
    ILogger<TvRankingSettingsService> logger
) : ITvRankingSettingsService
{
    /// <summary>How long a protection write may run before it is reported as failed; tests shorten it.</summary>
    internal TimeSpan ProtectionWriteTimeout { get; init; } = ProtectionRuleWrite.DefaultTimeout;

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
        RequesterWatchAgeLimits.Validate(policy.RequesterWatchMinimumRequestAge, nameof(policy));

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

        var trimmed = rule with
        {
            DisplayLabel = rule.DisplayLabel.Trim(),
        };

        return ProtectionRuleWrite.RunAsync(token => protections.SaveAsync(trimmed, token),
            new("TV",
                "save",
                rule.SeasonNumber is { } season
                    ? $"{rule.Kind} season {season}"
                    : rule.Kind.ToString(),
                rule.ExternalId.ToString(CultureInfo.InvariantCulture),
                rule.Id),
            ProtectionWriteTimeout,
            logger,
            cancellationToken);
    }

    public Task DeactivateProtectionRuleAsync(Guid id, CancellationToken cancellationToken = default) =>
        ProtectionRuleWrite.RunAsync(token => protections.DeactivateAsync(id, token),
            new("TV", "deactivation", "", "", id),
            ProtectionWriteTimeout,
            logger,
            cancellationToken);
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

    /// <summary>
    ///     Recommends seasons from <paramref name="seasons" />, whose series rows are <paramref name="snapshots" />, all
    ///     from one run (design 06 section 9). It is an alternative to the whole-series preview, never added to it, and is
    ///     withheld in volume mode. A season whose series row is not in <paramref name="snapshots" /> is never selected.
    /// </summary>
    Task<TvSeasonStorageRecommendation> RecommendSeasonsAsync(
        IReadOnlyList<TvSeasonRankingItem> seasons,
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Produces the TV storage previews. In volume mode (a non-legacy <see cref="StorageLayout" />) it applies the same
///     library-level checks as the single-path preview, then plans per volume group with
///     <see cref="MultiVolumeRecommendationPlanner" /> and <see cref="SeriesRecommendationSelector" />, each group against
///     its own deficit. No Sonarr mapping, a missing run context, or a run with no or another layout fingerprint withholds
///     every group. Both branches, and the season preview, exclude every series that a deletion attempt may have changed
///     since the ranking run started (design 06 D17), read from <see cref="IDeletionAuditHistory" /> here, so every caller
///     inherits it; a failed read withholds the preview. The season preview is withheld in volume mode with
///     <see cref="StorageVolumeMode.SeasonPreviewUnavailableReason" />.
/// </summary>
public sealed class TvStorageRecommendationWorkflow(
    ITvStorageMeasurementProvider storage,
    ITvProtectionStore protections,
    IDeletionAuditHistory deletions,
    IClock clock,
    StorageLayout storageLayout,
    IStorageVolumeMeasurementService volumeMeasurements
) : ITvStorageRecommendationWorkflow
{
    /// <summary>Why a preview is withheld when the deletion audit trail cannot be read.</summary>
    public const string DeletionHistoryUnavailableReason =
        "The deletion audit trail could not be read, so series changed by deletions cannot be excluded; try again.";

    /// <summary>Why the season preview is withheld when two candidate seasons list the same episode file.</summary>
    public const string SeasonOwnershipInconsistentReason =
        "Season file ownership is inconsistent; refresh TV ranking.";

    /// <summary>Why the season preview is unavailable when the ranking has no season rows.</summary>
    public const string NoSeasonRowsReason =
        "The latest TV ranking has no season rows; turn on season candidates in TV settings and refresh TV ranking.";

    /// <summary>A workflow for the legacy single-path layout.</summary>
    public TvStorageRecommendationWorkflow(
        ITvStorageMeasurementProvider storage,
        ITvProtectionStore protections,
        IDeletionAuditHistory deletions,
        IClock clock) : this(storage, protections, deletions, clock, StorageLayout.Empty) { }

    /// <summary>A workflow whose volume mode, if any, can never measure: every volume reads as failed.</summary>
    public TvStorageRecommendationWorkflow(
        ITvStorageMeasurementProvider storage,
        ITvProtectionStore protections,
        IDeletionAuditHistory deletions,
        IClock clock,
        StorageLayout storageLayout) : this(storage,
        protections,
        deletions,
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

        // Read after measuring, so an attempt that completed meanwhile is seen. Excluded, never withheld, and before
        // grouping, so an excluded series is in no group and never listed as unallocated (design 06 D17).
        if (await ReadChangesAsync(snapshots, cancellationToken)
                .ConfigureAwait(false) is not { } changed)
            return Unavailable(DeletionHistoryUnavailableReason);

        var candidates = snapshots
            .Where(s => !changed.Contains(s.SonarrId) && !HasCurrentProtection(s, rules))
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

        var excluded = Excluded(snapshots, changed);

        return PerVolume([
                .. plan.Groups.Select(group => (group.Set ??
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
                                                }) with
                {
                    ExcludedChangedCount = CountOn(excluded.Changed, group.Members, run.Allocations),
                    ExcludedPendingCount = CountOn(excluded.Pending, group.Members, run.Allocations),
                }),
            ],
            [.. plan.Unallocated.Select(item => new TvUnallocatedSeries(item.Item.SonarrId, item.Code))],
            excluded);
    }

    /// <summary>How many of the excluded series are allocated to one of the group's member volumes.</summary>
    private static int CountOn(
        IReadOnlySet<int> excluded,
        IReadOnlyList<StorageVolumeName> members,
        IReadOnlyDictionary<int, StorageAllocation> allocations) =>
        excluded.Count(id => allocations.GetValueOrDefault(id)?.Volume is { } volume && members.Contains(volume));

    /// <summary>
    ///     The series a deletion attempt may have changed since the snapshots' run started (design 06 D17), or null when
    ///     the audit trail cannot be read, which withholds the preview. The run start is the earliest snapshot
    ///     evaluation time, which precedes the run's Sonarr read.
    /// </summary>
    private async Task<DeletionChangedTargets?> ReadChangesAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        CancellationToken cancellationToken)
    {
        if (snapshots.Count == 0)
            return DeletionChangedTargets.None;

        try
        {
            return await deletions
                .GetSentSinceAsync(snapshots.Min(s => s.EvaluatedUtc),
                    DeletionAttemptResolution.KindsFor(AutomationLibrary.Television),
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

    /// <summary>The excluded series that are ranked in <paramref name="snapshots" />, completed and pending apart.</summary>
    private static (IReadOnlySet<int> Changed, IReadOnlySet<int> Pending) Excluded(
        IReadOnlyList<TvRankingItem> snapshots,
        DeletionChangedTargets changed)
    {
        var ranked = snapshots
            .Select(s => s.SonarrId)
            .ToHashSet();

        return (ranked
                .Where(changed.Completed.Contains)
                .ToHashSet(),
            ranked
                .Where(changed.Pending.Contains)
                .ToHashSet());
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
        IReadOnlyList<TvUnallocatedSeries> unallocated,
        (IReadOnlySet<int> Changed, IReadOnlySet<int> Pending) excluded = default) =>
        new()
        {
            IsAvailable = false,
            IsPerVolume = true,
            UnavailableReason = StorageVolumeMode.TvShownPerVolumeReason,
            Volumes = volumes,
            Unallocated = unallocated,
            ExcludedChangedSonarrIds = excluded.Changed ?? new HashSet<int>(),
            ExcludedPendingSonarrIds = excluded.Pending ?? new HashSet<int>(),
        };

    /// <summary>
    ///     The single-path TV measurement, or the reason it cannot be used: unconfigured, unmeasurable, stale,
    ///     future-dated, or reporting more free than total bytes.
    /// </summary>
    private async Task<(StorageMeasurement? Measurement, string? Reason)> MeasureLegacyAsync(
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
            return (null, "TV storage measurement is unavailable.");
        }

        if (measurement is null)
            return (null, "TV storage is not configured or is unavailable (Storage:TvPath).");

        var now = clock.UtcNow;

        if (measurement.AsOfUtc > now ||
            now - measurement.AsOfUtc > policy.StorageMeasurementFreshnessThreshold ||
            measurement.FreeBytes > measurement.TotalBytes)
            return (null, "TV storage measurement is stale or invalid.");

        return (measurement, null);
    }

    private async Task<TvStorageRecommendation> RecommendLegacyAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken)
    {
        var (measurement, measurementReason) = await MeasureLegacyAsync(policy, cancellationToken)
            .ConfigureAwait(false);

        if (measurement is null)
            return Unavailable(measurementReason!);

        var now = clock.UtcNow;

        if (snapshots.Any(s => s.PolicyVersion != policy.PolicyVersion))
            return Unavailable("TV policy changed; refresh TV ranking before previewing recommendations.");

        if (snapshots.Any(s => s.CanRecommend && !SourcesAreFresh(s, policy, now)))
            return Unavailable("TV ranking source data is stale or future-dated; refresh TV ranking.");

        var rules = await protections
            .GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);

        if (snapshots.Count > 0 && rules.Any(r => r.UpdatedUtc > snapshots.Min(s => s.EvaluatedUtc)))
            return Unavailable("TV protections changed; refresh TV ranking before previewing recommendations.");

        if (await ReadChangesAsync(snapshots, cancellationToken)
                .ConfigureAwait(false) is not { } changed)
            return Unavailable(DeletionHistoryUnavailableReason);

        var excluded = Excluded(snapshots, changed);
        var deficit = Math.Max(0, policy.FreeSpaceBufferBytes - measurement.FreeBytes);
        IReadOnlyList<TvRankingItem> selected;
        long reclaimed;

        try
        {
            var candidates = snapshots
                .Where(s => s.CanRecommend && !changed.Contains(s.SonarrId) && !HasCurrentProtection(s, rules))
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
            ExcludedChangedSonarrIds = excluded.Changed,
            ExcludedPendingSonarrIds = excluded.Pending,
        };
    }

    public async Task<TvSeasonStorageRecommendation> RecommendSeasonsAsync(
        IReadOnlyList<TvSeasonRankingItem> seasons,
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seasons);
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(policy);

        // Per-volume season allocation is not designed, so volume mode never measures or falls back to one path.
        if (!storageLayout.IsLegacy)
            return UnavailableSeasons(StorageVolumeMode.SeasonPreviewUnavailableReason);

        if (seasons.Count == 0)
            return UnavailableSeasons(NoSeasonRowsReason);

        var (measurement, measurementReason) = await MeasureLegacyAsync(policy, cancellationToken)
            .ConfigureAwait(false);

        if (measurement is null)
            return UnavailableSeasons(measurementReason!);

        var now = clock.UtcNow;

        // A season whose series row is not shown (deleted in this page session, say) is never a candidate.
        var series = snapshots
            .GroupBy(s => s.SonarrId)
            .ToDictionary(g => g.Key, g => g.First());

        var shown = seasons
            .Where(s => series.ContainsKey(s.SonarrId))
            .ToList();

        if (snapshots.Any(s => s.PolicyVersion != policy.PolicyVersion) ||
            shown.Any(s => s.PolicyVersion != policy.PolicyVersion))
            return UnavailableSeasons("TV policy changed; refresh TV ranking before previewing recommendations.");

        if (shown.Any(s => s.CanRecommend && !SeasonSourcesAreFresh(series[s.SonarrId], policy, now)))
            return UnavailableSeasons("TV ranking source data is stale or future-dated; refresh TV ranking.");

        var rules = await protections
            .GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);

        if (snapshots.Count > 0 &&
            rules.Any(r => r.UpdatedUtc > snapshots
                .Select(s => s.EvaluatedUtc)
                .Concat(shown.Select(s => s.EvaluatedUtc))
                .Min()))
            return UnavailableSeasons(
                "TV protections changed; refresh TV ranking before previewing recommendations.");

        if (await ReadChangesAsync(snapshots, cancellationToken)
                .ConfigureAwait(false) is not { } changed)
            return UnavailableSeasons(DeletionHistoryUnavailableReason);

        var excluded = Excluded(snapshots, changed);

        var candidates = shown
            .Where(s => s.CanRecommend &&
                        !changed.Contains(s.SonarrId) &&
                        !HasCurrentSeasonProtection(s, series[s.SonarrId], rules))
            .ToList();

        // Disjoint by construction (design 06 D2); reaching this is a defect signal, never a normal path.
        if (candidates
                .SelectMany(s => s.Files.Select(f => f.EpisodeFileId))
                .GroupBy(id => id)
                .Any(g => g.Count() > 1) ||
            candidates
                .GroupBy(s => (s.SonarrId, s.SeasonNumber))
                .Any(g => g.Count() > 1))
            return UnavailableSeasons(SeasonOwnershipInconsistentReason);

        var deficit = Math.Max(0, policy.FreeSpaceBufferBytes - measurement.FreeBytes);
        IReadOnlyList<TvSeasonRankingItem> selected;
        long reclaimed;

        try
        {
            selected = new SeasonRecommendationSelector()
                .Select(candidates
                        .Select(s => new SeasonRecommendationCandidate(s.SonarrId,
                            s.SeasonNumber,
                            s.TotalScore!.Value,
                            s.StoredBytes,
                            s.IsEligible,
                            s.IsProtected))
                        .ToArray(),
                    deficit)
                .Select(c => candidates.Single(s => s.SonarrId == c.SonarrId && s.SeasonNumber == c.SeasonNumber))
                .ToArray();

            reclaimed = selected.Aggregate(0L, (sum, s) => checked(sum + s.StoredBytes));
        }
        catch (OverflowException)
        {
            return UnavailableSeasons("TV reclaimable size exceeds the supported numeric range.");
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
            ExcludedChangedSonarrIds = excluded.Changed,
            ExcludedPendingSonarrIds = excluded.Pending,
        };
    }

    /// <summary>
    ///     Whether a current rule protects the season: any series-level rule that protects its series, or a Season rule
    ///     for exactly this season. A Season rule for another season of the series does not.
    /// </summary>
    private static bool HasCurrentSeasonProtection(
        TvSeasonRankingItem season,
        TvRankingItem series,
        IReadOnlyList<TvProtectionRule> rules) =>
        HasCurrentProtection(series,
            rules
                .Where(r => r.Kind != TvProtectionKind.Season)
                .ToList()) ||
        rules.Any(r => SeasonProtectionEvaluator.Matches(TvMapping.ToDomain(r),
            new SeasonKey(season.SonarrId, season.SeriesTvdbId, season.SeasonNumber)));

    /// <summary>
    ///     The series row's source timestamps, which season rows share; the watch timestamp matters only while a season
    ///     watch rule is enabled.
    /// </summary>
    private static bool SeasonSourcesAreFresh(TvRankingItem series, TvPolicySettings policy, DateTimeOffset now) =>
        CoreSourcesAreFresh(series, policy, now) &&
        (!policy.Season.RuleSettings.Any(r =>
             r.IsEnabled &&
             r.RuleId is SeasonRuleIds.EpisodePlays or SeasonRuleIds.DistinctViewers or SeasonRuleIds.WatchRecency) ||
         WatchIsFresh(series, policy, now));

    private static bool SourcesAreFresh(TvRankingItem item, TvPolicySettings policy, DateTimeOffset now) =>
        CoreSourcesAreFresh(item, policy, now) &&
        (!policy.RuleSettings.Any(r =>
             r.IsEnabled &&
             r.RuleId is SeriesRuleIds.EpisodePlays or SeriesRuleIds.DistinctViewers or SeriesRuleIds.WatchRecency) ||
         WatchIsFresh(item, policy, now));

    private static bool CoreSourcesAreFresh(TvRankingItem item, TvPolicySettings policy, DateTimeOffset now) =>
        item.EvaluatedUtc <= now &&
        now - item.EvaluatedUtc <= policy.DataFreshnessThreshold &&
        item.InventoryAsOfUtc <= now &&
        now - item.InventoryAsOfUtc <= policy.DataFreshnessThreshold &&
        item.MetadataAsOfUtc is not null &&
        item.MetadataAsOfUtc <= now &&
        now - item.MetadataAsOfUtc <= policy.DataFreshnessThreshold;

    private static bool WatchIsFresh(TvRankingItem item, TvPolicySettings policy, DateTimeOffset now) =>
        item.WatchAsOfUtc is not null &&
        item.WatchAsOfUtc <= now &&
        now - item.WatchAsOfUtc <= policy.DataFreshnessThreshold;

    private static TvSeasonStorageRecommendation UnavailableSeasons(string reason) =>
        new()
        {
            UnavailableReason = reason,
        };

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

        var seasonRows = completed is null
            ? []
            : await rankings
                .GetSeasonSnapshotsAsync(completed.RunId, cancellationToken)
                .ConfigureAwait(false);

        var (recommendation, allocations) = completed is null
            ? (new TvStorageRecommendation
                {
                    UnavailableReason = "No completed TV ranking is available.",
                },
                (IReadOnlyDictionary<int, StorageAllocation>)new Dictionary<int, StorageAllocation>())
            : await RecommendAsync(completed, snapshots, policy, cancellationToken)
                .ConfigureAwait(false);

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
            Seasons = TvSeasonGrouping.BySeries(seasonRows, snapshots),
            Recommendations = recommendation,
            StorageAllocations = recommendation.IsPerVolume
                ? allocations
                : new Dictionary<int, StorageAllocation>(),
            SeasonRecommendations = completed is null
                ? new()
                {
                    UnavailableReason = "No completed TV ranking is available.",
                }
                : await recommendations
                    .RecommendSeasonsAsync(seasonRows, snapshots, policy, cancellationToken)
                    .ConfigureAwait(false),
        };
    }

    // Volume mode reads the fingerprint and allocations of the run the snapshots belong to, never the latest run. The
    // allocations are returned too, so the page can show each series' volume; legacy mode returns none.
    private async Task<(TvStorageRecommendation Recommendation, IReadOnlyDictionary<int, StorageAllocation> Allocations)>
        RecommendAsync(
        RankingRunRecord completed,
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken)
    {
        if (storageLayout is null || storageLayout.IsLegacy)
            return (await recommendations
                    .RecommendAsync(snapshots, policy, cancellationToken)
                    .ConfigureAwait(false),
                new Dictionary<int, StorageAllocation>());

        var allocations = await rankings
            .GetAllocationsAsync(completed.RunId, cancellationToken)
            .ConfigureAwait(false);

        var recommendation = await recommendations
            .RecommendAsync(snapshots,
                policy,
                new TvStorageRunContext(completed.StorageLayoutFingerprint, allocations),
                null,
                cancellationToken)
            .ConfigureAwait(false);

        return (recommendation, allocations);
    }

    public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
        scheduler.TriggerManualRunAsync(RankingMediaKind.Television, cancellationToken);
}
