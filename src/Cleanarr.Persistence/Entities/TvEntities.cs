namespace Cleanarr.Persistence.Entities;

public sealed class TvPolicyEntity
{
    public int Version { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public bool ProtectContinuingSeries { get; set; }

    public bool ProtectRecentlyRequestedSeries { get; set; }

    public long RecentlyRequestedGracePeriodTicks { get; set; } = TimeSpan.FromDays(90)
        .Ticks;

    /// <summary>The requester rule's minimum request age (design 09). Rows stored before it existed read 30 days.</summary>
    public long RequesterWatchMinimumRequestAgeTicks { get; set; } = TimeSpan.FromDays(30)
        .Ticks;

    /// <summary>Whether a confirmed deletion clears the Seerr media record (design 09). Rows stored before it read false.</summary>
    public bool ClearSeerrRecordAfterDeletion { get; set; }

    public long LatestAiringGracePeriodTicks { get; set; }

    public long RecentlyAddedGracePeriodTicks { get; set; }

    public long WatchLookbackWindowTicks { get; set; }

    public long DataFreshnessThresholdTicks { get; set; }

    public long StorageMeasurementFreshnessThresholdTicks { get; set; }

    public long FreeSpaceBufferBytes { get; set; }

    public int MinimumVoteCountForRatingConfidence { get; set; }

    public int EpisodePlaysNormalizationCap { get; set; }

    public int DistinctViewersNormalizationCap { get; set; }

    public double NoPlaysNormalizedValue { get; set; }

    public long MaxTimeSinceLastWatchedForNormalizationTicks { get; set; }

    public long MaxTimeSinceAddedForNormalizationTicks { get; set; }

    public long StorageImpactNormalizationCapBytes { get; set; }

    /// <summary>Whether TV runs rank individual seasons. Rows stored before season ranking existed read false.</summary>
    public bool EnableSeasonCandidates { get; set; }

    /// <summary>
    ///     Rows stored before season ranking existed read true. The non-zero season defaults are migration column
    ///     defaults, never model defaults, so a stored false or zero always reads back as written.
    /// </summary>
    public bool ProtectSpecialsFromSeasonCleanup { get; set; } = true;

    /// <summary>
    ///     Whether seasons of continuing or recently aired series can be candidates (design 06 D14). Rows stored before
    ///     the setting existed read false.
    /// </summary>
    public bool SeasonCandidatesInActiveSeries { get; set; }

    public int SeasonEpisodePlaysNormalizationCap { get; set; } = 10;

    public int SeasonDistinctViewersNormalizationCap { get; set; } = 5;

    public long SeasonStorageImpactNormalizationCapBytes { get; set; } = 20_000_000_000;

    public List<TvRuleWeightEntity> RuleWeights { get; set; } = [];

    /// <summary>
    ///     The stored season rule rows. A version stored before season ranking existed has none; the repository appends
    ///     each missing season rule disabled when it loads the version, and never writes it back.
    /// </summary>
    public List<TvSeasonRuleWeightEntity> SeasonRuleWeights { get; set; } = [];
}

public sealed class TvSeasonRuleWeightEntity
{
    public int PolicyVersion { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public int Position { get; set; }

    public double Weight { get; set; }

    public bool IsEnabled { get; set; }
}

public sealed class TvRuleWeightEntity
{
    public int PolicyVersion { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public int Position { get; set; }

    public double Weight { get; set; }

    public bool IsEnabled { get; set; }
}

public sealed class TvProtectionEntity
{
    public Guid Id { get; set; }

    public string Kind { get; set; } = string.Empty;

    public int ExternalId { get; set; }

    public string? Role { get; set; }

    /// <summary>The Sonarr season number of a Season rule; null for every other kind and every older row.</summary>
    public int? SeasonNumber { get; set; }

    public string DisplayLabel { get; set; } = string.Empty;

    public bool IsActive { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

public sealed class TvRunEntity
{
    public long Sequence { get; set; }

    public Guid Id { get; set; }

    public DateTimeOffset StartedUtc { get; set; }

    public DateTimeOffset? CompletedUtc { get; set; }

    public string Status { get; set; } = string.Empty;

    public int PolicyVersion { get; set; }

    public long? StorageFreeBytes { get; set; }

    public long? StorageTotalBytes { get; set; }

    public DateTimeOffset? StorageAsOfUtc { get; set; }

    public int? RecommendationItemCount { get; set; }

    public long? RecommendationTotalReclaimedBytes { get; set; }

    /// <summary>
    ///     The storage layout fingerprint the run ranked under, written when it starts. Null for legacy-mode runs and
    ///     for runs made before fingerprints existed. A hash of configuration, never a path.
    /// </summary>
    public string? StorageLayoutFingerprint { get; set; }

    /// <summary>
    ///     Season diagnostic counts (design 06 section 14): aggregate counts and bytes only. All four are null when the
    ///     run ranked no seasons.
    /// </summary>
    public int? DiagSeasonsNumberingOnly { get; set; }

    public int? DiagSeasonsSharedFileOnly { get; set; }

    public long? DiagBytesSingleSeasonOrDaily { get; set; }

    public int? DiagSeasonsPlaysInOneEpisode { get; set; }

    public List<TvRunFailureEntity> Failures { get; set; } = [];

    public List<TvSnapshotEntity> Snapshots { get; set; } = [];
}

public sealed class TvRunFailureEntity
{
    public Guid RunId { get; set; }

    public int Position { get; set; }

    public string Source { get; set; } = string.Empty;

    public string ErrorMessage { get; set; } = string.Empty;

    public DateTimeOffset OccurredUtc { get; set; }

    /// <summary>The X3 severity name. Rows written before it existed were migrated as <c>Blocking</c>.</summary>
    public string Severity { get; set; } = "Blocking";
}

/// <summary>
///     One whole series in a TV run. Like a movie snapshot, it carries no individual user activity beyond one opaque
///     Seerr user ID for the latest request and, while the requester rule is on, that rule's contribution with a fixed
///     explanation (owner decision O1, design 09 §8.2). No requester name or email, Plex account ID or Tautulli user ID
///     is stored.
/// </summary>
public sealed class TvSnapshotEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int Position { get; set; }

    public int? TvdbId { get; set; }

    public int? TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public string Title { get; set; } = string.Empty;

    public int Year { get; set; }

    public string Lifecycle { get; set; } = string.Empty;

    public bool InventoryComplete { get; set; } = true;

    public int StoredFileCount { get; set; }

    public int StoredEpisodeCount { get; set; }

    public long StoredBytes { get; set; }

    public DateTimeOffset? LatestAiredUtc { get; set; }

    public DateTimeOffset? LatestAddedUtc { get; set; }

    public int? EpisodePlays { get; set; }

    public int? DistinctViewers { get; set; }

    public DateTimeOffset? LastWatchedUtc { get; set; }

    public double? AudienceRating { get; set; }

    public int? AudienceVotes { get; set; }

    public int PolicyVersion { get; set; }

    public DateTimeOffset EvaluatedUtc { get; set; }

    public DateTimeOffset? WatchWindowStartUtc { get; set; }

    /// <summary>Counted Seerr requests. Null when request history was unavailable or not gathered.</summary>
    public int? SeerrRequestCount { get; set; }

    public DateTimeOffset? SeerrLatestRequestedUtc { get; set; }

    /// <summary>The latest requester's opaque Seerr user ID. User activity data; never logged or put in text.</summary>
    public int? SeerrLatestRequesterId { get; set; }

    public bool IsEligible { get; set; }

    public bool IsProtected { get; set; }

    public double? TotalScore { get; set; }

    public List<TvSnapshotFindingEntity> Findings { get; set; } = [];

    public List<TvSnapshotContributionEntity> Contributions { get; set; } = [];

    public List<TvSnapshotCreditEntity> Credits { get; set; } = [];

    public List<TvSnapshotTimestampEntity> SourceTimestamps { get; set; } = [];
}

public sealed class TvSnapshotFindingEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public string Stage { get; set; } = string.Empty;

    public int Position { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

public sealed class TvSnapshotContributionEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int Position { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public double NormalizedValue { get; set; }

    public double Weight { get; set; }

    public double WeightedValue { get; set; }

    public string Explanation { get; set; } = string.Empty;
}

public sealed class TvSnapshotCreditEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int Position { get; set; }

    public int PersonId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;
}

public sealed class TvSnapshotTimestampEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public string Source { get; set; } = string.Empty;

    public DateTimeOffset AsOfUtc { get; set; }
}

/// <summary>
///     One season row of a TV run, keyed by run, Sonarr series ID and season number, and owned by its series snapshot.
///     No path, relative path or title is stored. Source timestamps are those of the series snapshot.
/// </summary>
public sealed class TvSeasonSnapshotEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int SeasonNumber { get; set; }

    /// <summary>The series TVDb ID; null when the series has none.</summary>
    public int? SeriesTvdbId { get; set; }

    public int Position { get; set; }

    public int StoredFileCount { get; set; }

    public int StoredEpisodeCount { get; set; }

    public long StoredBytes { get; set; }

    public DateTimeOffset? LatestAiredUtc { get; set; }

    public DateTimeOffset? LatestAddedUtc { get; set; }

    public int? EpisodePlays { get; set; }

    public int? DistinctViewers { get; set; }

    public DateTimeOffset? LastWatchedUtc { get; set; }

    public DateTimeOffset? WatchWindowStartUtc { get; set; }

    public int PolicyVersion { get; set; }

    public DateTimeOffset EvaluatedUtc { get; set; }

    public bool IsEligible { get; set; }

    public bool IsProtected { get; set; }

    public double? TotalScore { get; set; }

    public List<TvSeasonSnapshotFindingEntity> Findings { get; set; } = [];

    public List<TvSeasonSnapshotContributionEntity> Contributions { get; set; } = [];

    public List<TvSeasonSnapshotFileEntity> Files { get; set; } = [];

    public List<TvSeasonSnapshotEpisodeEntity> Episodes { get; set; } = [];
}

public sealed class TvSeasonSnapshotFindingEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int SeasonNumber { get; set; }

    public string Stage { get; set; } = string.Empty;

    public int Position { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;
}

public sealed class TvSeasonSnapshotContributionEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int SeasonNumber { get; set; }

    public int Position { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public double NormalizedValue { get; set; }

    public double Weight { get; set; }

    public double WeightedValue { get; set; }

    public string Explanation { get; set; } = string.Empty;
}

/// <summary>One episode file a season owns. No path is stored.</summary>
public sealed class TvSeasonSnapshotFileEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int SeasonNumber { get; set; }

    public int EpisodeFileId { get; set; }

    public long SizeBytes { get; set; }
}

/// <summary>One episode of a season, with its file when it has one. No title is stored.</summary>
public sealed class TvSeasonSnapshotEpisodeEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    public int SeasonNumber { get; set; }

    public int EpisodeId { get; set; }

    public int? EpisodeFileId { get; set; }
}

public sealed class TvIdentityMappingEntity
{
    public string SourceInstance { get; set; } = string.Empty;

    public string SourceKey { get; set; } = string.Empty;

    public int SonarrId { get; set; }

    public int? TvdbId { get; set; }

    public int TmdbId { get; set; }

    public DateTimeOffset ValidatedUtc { get; set; }
}

public sealed class TvMetadataEntity
{
    public int TmdbId { get; set; }

    public int? TvdbId { get; set; }

    public string? ImdbId { get; set; }

    public double? AudienceRating { get; set; }

    public int? AudienceVotes { get; set; }

    public DateTimeOffset FetchedUtc { get; set; }

    public List<TvMetadataCreditEntity> Credits { get; set; } = [];

    public List<TvMetadataCompanyEntity> Companies { get; set; } = [];
}

public sealed class TvMetadataCreditEntity
{
    public int TmdbId { get; set; }

    public int Position { get; set; }

    public int PersonId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;
}

public sealed class TvMetadataCompanyEntity
{
    public int TmdbId { get; set; }

    public int Position { get; set; }

    public int CompanyId { get; set; }

    public string Name { get; set; } = string.Empty;
}
