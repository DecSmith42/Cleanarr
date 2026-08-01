namespace Cleanarr.Persistence.Entities;

/// <summary>
///     EF Core entity for a single movie's ranking snapshot within a run: its eligibility/protection
///     state and score-breakdown metadata. Findings, source-data timestamps, and score contributions are
///     stored in their own child tables. Carries no individual user activity: only aggregate identity and
///     scoring inputs/outputs.
/// </summary>
public sealed class RankingSnapshotEntity
{
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public int TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public string? MovieTitle { get; set; }

    public int? ReleaseYear { get; set; }

    public int? RadarrId { get; set; }

    public string? PlexRatingKey { get; set; }

    public bool IsEligible { get; set; }

    public bool IsProtected { get; set; }

    public int? ScorePolicyVersion { get; set; }

    public DateTimeOffset? ScoreCalculatedAtUtc { get; set; }

    public long? ReclaimableBytes { get; set; }

    public DateTimeOffset? LastWatchedUtc { get; set; }

    public int? DistinctViewersInLookback { get; set; }

    public int PolicyVersion { get; set; }

    public DateTimeOffset CalculatedAtUtc { get; set; }

    public List<EligibilityFindingEntity> EligibilityFindings { get; set; } = [];

    public List<ProtectionFindingEntity> ProtectionFindings { get; set; } = [];

    public List<SnapshotPersonCreditEntity> PersonCredits { get; set; } = [];

    public List<SnapshotSourceTimestampEntity> SourceDataTimestamps { get; set; } = [];

    public List<ScoreContributionEntity> ScoreContributions { get; set; } = [];
}
