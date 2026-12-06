namespace Cleanarr.Persistence.Entities;

/// <summary>
///     EF Core entity for a single movie's ranking snapshot within a run: its eligibility/protection
///     state and score-breakdown metadata. Findings, source-data timestamps, and score contributions are
///     stored in their own child tables. Carries no individual user activity beyond one opaque Seerr user ID for the
///     latest request, and, while the requester rule is on, that rule's contribution (owner decision O1, design 09
///     §8.2): with one requester, its stored value beside the stored requester ID says whether that Seerr user played
///     the movie in the lookback window. The contribution's explanation is one of a fixed set of texts with no counts,
///     dates, IDs or names. Nothing else is user activity: no requester name or email, Plex account ID, Tautulli user ID,
///     or per-requester watch state is stored.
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

    /// <summary>Counted Seerr requests. Null when request history was unavailable or not gathered.</summary>
    public int? SeerrRequestCount { get; set; }

    public DateTimeOffset? SeerrLatestRequestedUtc { get; set; }

    /// <summary>The latest requester's opaque Seerr user ID. User activity data; never logged or put in text.</summary>
    public int? SeerrLatestRequesterId { get; set; }

    public int PolicyVersion { get; set; }

    public DateTimeOffset CalculatedAtUtc { get; set; }

    public List<EligibilityFindingEntity> EligibilityFindings { get; set; } = [];

    public List<ProtectionFindingEntity> ProtectionFindings { get; set; } = [];

    public List<SnapshotPersonCreditEntity> PersonCredits { get; set; } = [];

    public List<SnapshotSourceTimestampEntity> SourceDataTimestamps { get; set; } = [];

    public List<ScoreContributionEntity> ScoreContributions { get; set; } = [];
}
