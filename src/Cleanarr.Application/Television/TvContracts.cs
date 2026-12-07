using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public sealed record TvRuleSetting(string RuleId, string DisplayName, double Weight = 1, bool IsEnabled = true);

public sealed record TvPolicySettings
{
    public int PolicyVersion { get; init; } = 1;

    public bool ProtectContinuingSeries { get; init; } = true;

    /// <summary>Whether a recent counted Seerr request is a hard veto for the series. Off by default.</summary>
    public bool ProtectRecentlyRequestedSeries { get; init; }

    /// <summary>How long after the latest counted Seerr request a series stays protected. 90 days by default.</summary>
    public TimeSpan RecentlyRequestedGracePeriod { get; init; } = TimeSpan.FromDays(90);

    /// <summary>
    ///     How old a requester's latest counted Seerr request must be before the requester rule counts it. From 0 to 3650
    ///     days; 30 days by default, and for every version stored before the field existed.
    /// </summary>
    public TimeSpan RequesterWatchMinimumRequestAge { get; init; } = RequesterWatchLimits.DefaultMinimumRequestAge;

    /// <summary>
    ///     Whether a confirmed whole-series deletion is followed by clearing the series' Seerr media record (design 09
    ///     D11). Off by default, and for every version stored before the field existed. Season deletions never clear.
    /// </summary>
    public bool ClearSeerrRecordAfterDeletion { get; init; }

    public TimeSpan LatestAiringGracePeriod { get; init; } = TimeSpan.FromDays(30);

    public TimeSpan RecentlyAddedGracePeriod { get; init; } = TimeSpan.FromDays(30);

    public TimeSpan WatchLookbackWindow { get; init; } = TimeSpan.FromDays(365);

    public TimeSpan DataFreshnessThreshold { get; init; } = TimeSpan.FromDays(7);

    public TimeSpan StorageMeasurementFreshnessThreshold { get; init; } = TimeSpan.FromHours(1);

    public long FreeSpaceBufferBytes { get; init; }

    public int MinimumVoteCountForRatingConfidence { get; init; } = 100;

    public int EpisodePlaysNormalizationCap { get; init; } = 20;

    public int DistinctViewersNormalizationCap { get; init; } = 5;

    public double NoPlaysNormalizedValue { get; init; } = 1;

    public TimeSpan MaxTimeSinceLastWatchedForNormalization { get; init; } = TimeSpan.FromDays(365);

    public TimeSpan MaxTimeSinceAddedForNormalization { get; init; } = TimeSpan.FromDays(730);

    public long StorageImpactNormalizationCapBytes { get; init; } = 50_000_000_000;

    /// <summary>
    ///     Every series rule, in <see cref="SeriesRuleIds.All" /> order: enabled with weight 1, except the requester rule,
    ///     which a new policy creates disabled (design 09 D5).
    /// </summary>
    public IReadOnlyList<TvRuleSetting> RuleSettings { get; init; } = SeriesRuleIds
        .All
        .Select(id => new TvRuleSetting(id, DefaultDisplayNames[id], 1, !SeriesRuleIds.DisabledByDefault.Contains(id)))
        .ToArray();

    /// <summary>The default display name of each series rule, in <see cref="SeriesRuleIds.All" /> order.</summary>
    public static IReadOnlyDictionary<string, string> DefaultDisplayNames { get; } = new Dictionary<string, string>
    {
        [SeriesRuleIds.AudienceRating] = "Audience rating",
        [SeriesRuleIds.EpisodePlays] = "Episode plays",
        [SeriesRuleIds.DistinctViewers] = "Distinct viewers",
        [SeriesRuleIds.WatchRecency] = "Watch recency",
        [SeriesRuleIds.TimeSinceAdded] = "Time since latest addition",
        [SeriesRuleIds.StorageImpact] = "Whole-series storage impact",
        [SeriesRuleIds.RequesterUnwatched] = "Requester has not watched",
    };

    /// <summary>Season-candidate settings; off by default.</summary>
    public TvSeasonPolicySettings Season { get; init; } = new();
}

public enum TvProtectionKind
{
    Series,
    Manual,
    Person,
    Company,
    SonarrTag,

    /// <summary>
    ///     One season, by series TVDb ID and Sonarr season number. It vetoes that season and the whole-series deletion
    ///     of its series. Appended last in both this enum and <see cref="SeriesProtectionKind" />, which
    ///     <see cref="TvMapping" /> casts by ordinal.
    /// </summary>
    Season,
}

public enum TvCreditRole
{
    Creator,
    Cast,
    Director,
    Writer,
    OtherCrew,
}

public sealed record TvProtectionRule
{
    public Guid Id { get; init; }

    public TvProtectionKind Kind { get; init; }

    /// <summary>
    ///     TVDb ID for Series and Season (the series TVDb ID), Sonarr ID for Manual, TMDb ID for Person/Company, or
    ///     Sonarr tag ID.
    /// </summary>
    public int ExternalId { get; init; }

    public TvCreditRole? Role { get; init; }

    /// <summary>The Sonarr season number of a Season rule (0 or more); null for every other kind.</summary>
    public int? SeasonNumber { get; init; }

    public string DisplayLabel { get; init; } = string.Empty;

    public bool IsActive { get; init; } = true;

    public DateTimeOffset CreatedUtc { get; init; }

    public DateTimeOffset UpdatedUtc { get; init; }
}

public sealed record TvFinding(string Code, string Message);

public sealed record TvPersonCredit(int PersonId, string Name, TvCreditRole Role);

public sealed record TvScoreContribution(
    string RuleId,
    string DisplayName,
    double NormalizedValue,
    double Weight,
    double WeightedValue,
    string Explanation
);

public sealed record TvRankingItem
{
    public required int SonarrId { get; init; }

    public int? TvdbId { get; init; }

    public int? TmdbId { get; init; }

    public string? ImdbId { get; init; }

    public required string Title { get; init; }

    public int Year { get; init; }

    public string Lifecycle { get; init; } = "Unknown";

    public bool InventoryComplete { get; init; } = true;

    public int StoredFileCount { get; init; }

    public int StoredEpisodeCount { get; init; }

    public long StoredBytes { get; init; }

    public DateTimeOffset? LatestAiredUtc { get; init; }

    public DateTimeOffset? LatestAddedUtc { get; init; }

    public int? EpisodePlays { get; init; }

    public int? DistinctViewers { get; init; }

    public DateTimeOffset? LastWatchedUtc { get; init; }

    public double? AudienceRating { get; init; }

    public int? AudienceVotes { get; init; }

    public int PolicyVersion { get; init; }

    public DateTimeOffset EvaluatedUtc { get; init; }

    public DateTimeOffset InventoryAsOfUtc { get; init; }

    public DateTimeOffset? MetadataAsOfUtc { get; init; }

    public DateTimeOffset? WatchAsOfUtc { get; init; }

    public DateTimeOffset? WatchWindowStartUtc { get; init; }

    /// <summary>Counted Seerr requests for the series. Null when request history was unavailable.</summary>
    public int? SeerrRequestCount { get; init; }

    /// <summary>The latest counted Seerr request's time. Null when there is none or history was unavailable.</summary>
    public DateTimeOffset? SeerrLatestRequestedUtc { get; init; }

    /// <summary>When Seerr was read for this item; stored as the <c>"Seerr"</c> source timestamp.</summary>
    public DateTimeOffset? SeerrAsOfUtc { get; init; }

    /// <summary>
    ///     The Seerr user ID of the latest counted request's requester. It is user activity data: never put it in a
    ///     finding, refusal reason, failure message, log, or telemetry.
    /// </summary>
    public int? SeerrLatestRequesterId { get; init; }

    public bool IsEligible { get; init; }

    public bool IsProtected { get; init; }

    public double? TotalScore { get; init; }

    public IReadOnlyList<TvFinding> EligibilityFindings { get; init; } = [];

    public IReadOnlyList<TvFinding> ProtectionFindings { get; init; } = [];

    public IReadOnlyList<TvFinding> ScoringFindings { get; init; } = [];

    public IReadOnlyList<TvScoreContribution> Contributions { get; init; } = [];

    public IReadOnlyList<TvPersonCredit> Credits { get; init; } = [];

    public bool CanRecommend =>
        InventoryComplete && IsEligible && !IsProtected && TotalScore.HasValue && StoredBytes > 0;
}

/// <summary>
///     The single TV preview, or, in volume mode, the per-volume previews. In volume mode <see cref="IsAvailable" /> is
///     always false and <see cref="Items" /> empty, so anything that needs the single preview refuses; the previews are in
///     <see cref="Volumes" />.
/// </summary>
public sealed record TvStorageRecommendation
{
    public bool IsAvailable { get; init; }

    /// <summary>True when the previews are per volume group, in <see cref="Volumes" /> and <see cref="Unallocated" />.</summary>
    public bool IsPerVolume { get; init; }

    /// <summary>The per-volume previews and withheld volumes, ordered by group name; empty unless per volume.</summary>
    public IReadOnlyList<TvVolumeGroupRecommendation> Volumes { get; init; } = [];

    /// <summary>The recommendable series that no volume group counts; empty unless per volume.</summary>
    public IReadOnlyList<TvUnallocatedSeries> Unallocated { get; init; } = [];

    public string? UnavailableReason { get; init; }

    public long? CurrentFreeBytes { get; init; }

    public long? StorageTotalBytes { get; init; }

    public DateTimeOffset? StorageAsOfUtc { get; init; }

    public long TargetFreeBytes { get; init; }

    public long TotalReclaimedBytes { get; init; }

    public bool TargetSatisfied { get; init; }

    public IReadOnlyList<TvRankingItem> Items { get; init; } = [];

    /// <summary>
    ///     Ranked series left out because a deletion attempt that sent a DELETE completed since the ranking run started
    ///     (design 06 D17): their sizes are out of date. Filled once the preview reached the exclusion step, in both
    ///     modes; empty otherwise.
    /// </summary>
    public IReadOnlySet<int> ExcludedChangedSonarrIds { get; init; } = new HashSet<int>();

    /// <summary>
    ///     Ranked series left out because a deletion attempt on them has no recorded outcome (design 06 D17). Disjoint
    ///     from <see cref="ExcludedChangedSonarrIds" />.
    /// </summary>
    public IReadOnlySet<int> ExcludedPendingSonarrIds { get; init; } = new HashSet<int>();
}

/// <summary>
///     The season storage preview (design 06 section 9): an alternative to the whole-series preview, never added to it.
///     Withheld in volume mode. Seasons are disjoint by construction; if any two candidates share an episode file, the
///     preview is unavailable.
/// </summary>
public sealed record TvSeasonStorageRecommendation
{
    public bool IsAvailable { get; init; }

    public string? UnavailableReason { get; init; }

    public long? CurrentFreeBytes { get; init; }

    public long? StorageTotalBytes { get; init; }

    public DateTimeOffset? StorageAsOfUtc { get; init; }

    public long TargetFreeBytes { get; init; }

    public long TotalReclaimedBytes { get; init; }

    public bool TargetSatisfied { get; init; }

    /// <summary>The selected seasons, in selection order: score descending, then Sonarr ID and season number.</summary>
    public IReadOnlyList<TvSeasonRankingItem> Items { get; init; } = [];

    /// <inheritdoc cref="TvStorageRecommendation.ExcludedChangedSonarrIds" />
    public IReadOnlySet<int> ExcludedChangedSonarrIds { get; init; } = new HashSet<int>();

    /// <inheritdoc cref="TvStorageRecommendation.ExcludedPendingSonarrIds" />
    public IReadOnlySet<int> ExcludedPendingSonarrIds { get; init; } = new HashSet<int>();
}

/// <summary>
///     One volume group's TV preview, or one withheld group or volume, with the same figures as the single preview.
/// </summary>
public sealed record TvVolumeGroupRecommendation
{
    /// <summary>The group name, or the volume name for a volume that formed no group.</summary>
    public required string GroupName { get; init; }

    /// <summary>The member volumes, ordered by name.</summary>
    public required IReadOnlyList<StorageVolumeName> Members { get; init; }

    public required StorageVolumeStatus Status { get; init; }

    /// <summary>Why the group is withheld; null exactly when <see cref="Status" /> is available.</summary>
    public StorageVolumeFailureCategory? FailureCategory { get; init; }

    public long? CurrentFreeBytes { get; init; }

    public long? StorageTotalBytes { get; init; }

    public DateTimeOffset? StorageAsOfUtc { get; init; }

    public long TargetFreeBytes { get; init; }

    public long TotalReclaimedBytes { get; init; }

    public bool TargetSatisfied { get; init; }

    /// <summary>The group's selected series; empty unless <see cref="Status" /> is available.</summary>
    public IReadOnlyList<TvRankingItem> Items { get; init; } = [];

    /// <summary>True when another group reports exactly the same free and total bytes.</summary>
    public bool IdenticalFiguresWarning { get; init; }

    /// <summary>
    ///     Series allocated to this group's volumes that the design 06 D17 exclusion left out because a completed
    ///     deletion attempt changed them since the ranking.
    /// </summary>
    public int ExcludedChangedCount { get; init; }

    /// <summary>Series allocated to this group's volumes left out because a deletion attempt has no outcome.</summary>
    public int ExcludedPendingCount { get; init; }
}

/// <summary>A recommendable series that no volume group counts.</summary>
/// <param name="SonarrId">The series' Sonarr ID.</param>
/// <param name="Code">
///     Its allocation code. <see cref="StorageAllocationCode.Allocated" /> means it is on a volume that is withheld.
/// </param>
public sealed record TvUnallocatedSeries(int SonarrId, StorageAllocationCode Code);

/// <summary>
///     What volume mode needs from the run the snapshots belong to: its layout fingerprint and its storage allocations,
///     keyed by Sonarr ID. A run being completed passes what it computed; the query passes what was stored.
/// </summary>
public sealed record TvStorageRunContext(
    string? StorageLayoutFingerprint,
    IReadOnlyDictionary<int, StorageAllocation> Allocations);

public sealed record TvRankingOverview
{
    public RankingRunRecord? LatestRun { get; init; }

    public RankingRunRecord? SnapshotRun { get; init; }

    public IReadOnlyList<TvRankingItem> Snapshots { get; init; } = [];

    public TvStorageRecommendation Recommendations { get; init; } = new()
    {
        UnavailableReason = "TV storage has not been measured.",
    };

    /// <summary>
    ///     Whether the details show the "Seerr requests" block: Seerr is configured, or the snapshot run read or tried
    ///     to read it. False when Seerr is unconfigured and the run never needed it.
    /// </summary>
    public bool ShowSeerrRequests { get; init; }

    /// <summary>
    ///     The in-memory requester entries for the snapshot run, keyed by Sonarr series ID. Empty after a restart until
    ///     the next run completes. Requester names are user activity data and are never persisted or logged.
    /// </summary>
    public IReadOnlyDictionary<int, SeerrRequestDisplay> Requesters { get; init; } =
        new Dictionary<int, SeerrRequestDisplay>();

    /// <summary>
    ///     The snapshot run's season rows, keyed by Sonarr series ID, each list in season-number order. Empty when the
    ///     run ranked no seasons. Each season is deleted on its own, through <see cref="ISonarrSeasonManagementService" />,
    ///     and previewed in <see cref="SeasonRecommendations" />.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<TvSeasonRankingItem>> Seasons { get; init; } =
        new Dictionary<int, IReadOnlyList<TvSeasonRankingItem>>();

    /// <summary>
    ///     The season preview, an alternative to <see cref="Recommendations" />: the page shows one at a time and never
    ///     adds them together.
    /// </summary>
    public TvSeasonStorageRecommendation SeasonRecommendations { get; init; } = new()
    {
        UnavailableReason = "No completed TV ranking is available.",
    };

    /// <summary>
    ///     The storage allocations of <see cref="SnapshotRun" />, keyed by Sonarr series ID, read only when
    ///     <see cref="Recommendations" /> is per volume, so they belong to a run ranked under the current storage layout;
    ///     empty otherwise. A series missing from them is <c>storage-path-missing</c>, never allocated.
    /// </summary>
    public IReadOnlyDictionary<int, StorageAllocation> StorageAllocations { get; init; } =
        new Dictionary<int, StorageAllocation>();
}

public interface ITvRankingQueryService
{
    Task<TvRankingOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Like <see cref="GetOverviewAsync(CancellationToken)" />, but leaves out series the caller has deleted since
    ///     the latest completed run, keyed by Sonarr series ID, so recommendations are recalculated without them.
    /// </summary>
    Task<TvRankingOverview> GetOverviewAsync(
        IReadOnlySet<int> excludedSonarrIds,
        CancellationToken cancellationToken = default);

    Task TriggerManualRunAsync(CancellationToken cancellationToken = default);
}

public interface ITvRankingSettingsService
{
    /// <summary>
    ///     Whether the host configured Seerr. The request rule may be enabled without it, and every deletion is then
    ///     refused, so the settings page warns.
    /// </summary>
    bool IsSeerrConfigured { get; }

    Task<TvPolicySettings> GetPolicyAsync(CancellationToken cancellationToken = default);
    Task<TvPolicySettings> SavePolicyAsync(TvPolicySettings policy, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TvProtectionRule>> GetActiveProtectionRulesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Saves a TV protection rule. Once the rule is valid the write is never cancelled by
    ///     <paramref name="cancellationToken" />: a protection the admin started saving completes even if the page that
    ///     started it closes, bounded by its own timeout. A failure is logged and rethrown; a timeout surfaces as
    ///     <see cref="TimeoutException" />.
    /// </summary>
    Task<TvProtectionRule> SaveProtectionRuleAsync(
        TvProtectionRule rule,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Deactivates a TV protection rule. As with <see cref="SaveProtectionRuleAsync" />, the write is never cancelled
    ///     by <paramref name="cancellationToken" />, only by its own timeout, and a failure is logged and rethrown.
    /// </summary>
    Task DeactivateProtectionRuleAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface ITvStorageMeasurementProvider : IStorageMeasurementProvider { }

public enum TvRankingProgressPhase
{
    LoadingPolicy = 1,
    LoadingProtectionRules = 2,
    GatheringInventory = 3,
    GatheringWatchActivity = 4,
    EnrichingMetadata = 5,
    EvaluatingAndScoring = 6,
    // The numbers are the order the workflow reports phases in; progress is in memory only, so they can be renumbered.
    EvaluatingSeasons = 7,
    SavingResults = 8,
}

public sealed record TvRankingProgress(
    TvRankingProgressPhase Phase,
    string PhaseLabel,
    int CurrentItem = 0,
    int? TotalItems = null
)
{
    public int TotalPhases =>
        Enum.GetValues<TvRankingProgressPhase>()
            .Length;
}

public interface ITvRankingProgressReporter
{
    TvRankingProgress? Current { get; }

    void Report(TvRankingProgressPhase phase, string phaseLabel, int currentItem = 0, int? totalItems = null);
    void Complete();
}

public interface ITvPolicyStore
{
    Task<TvPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default);
    Task<TvPolicySettings> SaveNewVersionAsync(TvPolicySettings policy, CancellationToken cancellationToken = default);
}

public interface ITvProtectionStore
{
    Task<IReadOnlyList<TvProtectionRule>> GetActiveAsync(CancellationToken cancellationToken = default);
    Task<TvProtectionRule> SaveAsync(TvProtectionRule rule, CancellationToken cancellationToken = default);
    Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default);
}

public interface ITvRankingStore
{
    /// <summary>Records a new run as started, including its storage layout fingerprint (null in legacy mode).</summary>
    Task StartRunAsync(RankingRunRecord run, CancellationToken cancellationToken = default);

    /// <summary>Completes a legacy-mode run with its snapshots and no storage allocations.</summary>
    Task CompleteRunAsync(
        RankingRunRecord run,
        IReadOnlyList<TvRankingItem> snapshots,
        CancellationToken cancellationToken = default) =>
        CompleteRunAsync(run, snapshots, null, cancellationToken);

    /// <summary>
    ///     Completes a run with its snapshots and, in volume mode, their storage allocations keyed by Sonarr ID, in one
    ///     transaction. Non-null allocations must name exactly the saved snapshots, one each.
    /// </summary>
    Task CompleteRunAsync(
        RankingRunRecord run,
        IReadOnlyList<TvRankingItem> snapshots,
        IReadOnlyDictionary<int, StorageAllocation>? allocations,
        CancellationToken cancellationToken = default) =>
        CompleteRunAsync(run, snapshots, allocations, [], cancellationToken);

    /// <summary>
    ///     Completes a run with its series snapshots, their storage allocations (volume mode), and its season rows, in
    ///     one transaction. Every season row needs a series snapshot in the same run and the run's policy version, and
    ///     each (Sonarr ID, season number) occurs once, with a non-negative season number and no episode file or episode
    ///     listed twice. The run's <see cref="RankingRunRecord.SeasonDiagnostics" /> are
    ///     stored with it.
    /// </summary>
    Task CompleteRunAsync(
        RankingRunRecord run,
        IReadOnlyList<TvRankingItem> snapshots,
        IReadOnlyDictionary<int, StorageAllocation>? allocations,
        IReadOnlyList<TvSeasonRankingItem> seasons,
        CancellationToken cancellationToken = default);

    /// <summary>Returns a completed run's season rows in stored order; empty for any other run.</summary>
    Task<IReadOnlyList<TvSeasonRankingItem>> GetSeasonSnapshotsAsync(
        Guid runId,
        CancellationToken cancellationToken = default);

    /// <summary>Returns one season row of a completed run, or null when the run has no such season.</summary>
    Task<TvSeasonRankingItem?> GetSeasonSnapshotAsync(
        Guid runId,
        int sonarrId,
        int seasonNumber,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Returns the storage allocations of a completed run's snapshots, keyed by Sonarr ID; empty for a legacy-mode
    ///     or pre-feature run, or a run that is not completed. A row that cannot be read back exactly is unallocated, and a
    ///     snapshot missing from the result must be treated as <c>storage-path-missing</c>, never as allocated.
    /// </summary>
    Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
        Guid runId,
        CancellationToken cancellationToken = default);

    Task FailRunAsync(RankingRunRecord run, CancellationToken cancellationToken = default);
    Task<RankingRunRecord?> GetLatestRunAsync(CancellationToken cancellationToken = default);
    Task<RankingRunRecord?> GetLatestCompletedRunAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TvRankingItem>> GetSnapshotsAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Returns one series' snapshot from a completed run, or null when the run has no such series.</summary>
    Task<TvRankingItem?> GetSnapshotAsync(Guid runId, int sonarrId, CancellationToken cancellationToken = default);
}

public sealed record CachedTvMetadata
{
    public int TmdbId { get; init; }

    public int? TvdbId { get; init; }

    public string? ImdbId { get; init; }

    public double? AudienceRating { get; init; }

    public int? AudienceVotes { get; init; }

    public DateTimeOffset FetchedUtc { get; init; }

    public IReadOnlyList<SeriesPersonCredit> Credits { get; init; } = [];

    public IReadOnlyList<SeriesCompany> Companies { get; init; } = [];
}

public sealed record TvIdentityMapping(
    string SourceInstance,
    string SourceKey,
    int SonarrId,
    int? TvdbId,
    int TmdbId,
    DateTimeOffset ValidatedUtc
);

public interface ITvMetadataCache
{
    Task<CachedTvMetadata?> GetAsync(int tmdbId, CancellationToken cancellationToken = default);
    Task SaveAsync(CachedTvMetadata metadata, CancellationToken cancellationToken = default);
}

public interface ITvIdentityMappingCache
{
    Task<TvIdentityMapping?> GetAsync(
        string sourceInstance,
        string sourceKey,
        CancellationToken cancellationToken = default);

    Task SaveAsync(TvIdentityMapping mapping, CancellationToken cancellationToken = default);
}

public interface ITvRankingWorkflow
{
    Task RunAsync(CancellationToken cancellationToken = default);
}
