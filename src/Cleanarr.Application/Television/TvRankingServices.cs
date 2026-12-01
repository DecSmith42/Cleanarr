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
    Task<TvStorageRecommendation> RecommendAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken = default);
}

public sealed class TvStorageRecommendationWorkflow(
    ITvStorageMeasurementProvider storage,
    ITvProtectionStore protections,
    IClock clock,
    StorageLayout storageLayout
) : ITvStorageRecommendationWorkflow
{
    /// <summary>A workflow for the legacy single-path layout.</summary>
    public TvStorageRecommendationWorkflow(
        ITvStorageMeasurementProvider storage,
        ITvProtectionStore protections,
        IClock clock) : this(storage, protections, clock, StorageLayout.Empty) { }

    public async Task<TvStorageRecommendation> RecommendAsync(
        IReadOnlyList<TvRankingItem> snapshots,
        TvPolicySettings policy,
        CancellationToken cancellationToken = default)
    {
        // Fail closed: volume mode has no single figure to recommend against until per-volume recommendations exist.
        if (!storageLayout.IsLegacy)
            return Unavailable(StorageVolumeMode.RecommendationsUnavailableReason);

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
    ISeerrRequesterDirectory requesterDirectory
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
                : await recommendations
                    .RecommendAsync(snapshots, policy, cancellationToken)
                    .ConfigureAwait(false),
        };
    }

    public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
        scheduler.TriggerManualRunAsync(RankingMediaKind.Television, cancellationToken);
}
