namespace Cleanarr.Persistence.Entities;

/// <summary>
///     EF Core entity for one deletion attempt's audit record. Enums are stored as member names for readability and
///     migration stability. The ranking run is referenced by value, not a foreign key, so audit rows never depend on
///     ranking history being retained. Rows are append-only: only a pending row's outcome (with a season attempt's
///     post-check counts) is ever updated, once, and a season attempt's <see cref="DeleteRequestSent" /> may change
///     once from false to true with its first file step.
/// </summary>
public sealed class DeletionAuditEntity
{
    public long Sequence { get; set; }

    public Guid Id { get; set; }

    public string MediaKind { get; set; } = string.Empty;

    public int ManagerId { get; set; }

    public int? TmdbId { get; set; }

    public int? TvdbId { get; set; }

    public string? Title { get; set; }

    public string Trigger { get; set; } = string.Empty;

    public DateTimeOffset AttemptedUtc { get; set; }

    public DateTimeOffset? CompletedUtc { get; set; }

    public Guid? RankingRunId { get; set; }

    public int? RankingPolicyVersion { get; set; }

    public double? RankingTotalScore { get; set; }

    public int? RevalidationPolicyVersion { get; set; }

    /// <summary>Set only for an automated attempt; null on every row written before automation existed.</summary>
    public Guid? AutomationRunId { get; set; }

    /// <summary>Set only for an automated attempt.</summary>
    public int? AutomationPolicyVersion { get; set; }

    public string Outcome { get; set; } = string.Empty;

    public bool DeleteRequestSent { get; set; }

    public string? FailureCategory { get; set; }

    /// <summary>The Sonarr season number of a season attempt; null for every other row.</summary>
    public int? SeasonNumber { get; set; }

    /// <summary>A <c>DeletionMonitoringChoice</c> member name, for a season attempt.</summary>
    public string? MonitoringChoice { get; set; }

    public bool? SonarrAutoUnmonitor { get; set; }

    public bool? RecycleBinConfigured { get; set; }

    public int? PostCheckRemainingFileCount { get; set; }

    public int? PostCheckNewFileCount { get; set; }

    public List<DeletionAuditReasonEntity> RefusalReasons { get; set; } = [];

    public List<DeletionAuditContributionEntity> Contributions { get; set; } = [];

    public List<DeletionAuditStepEntity> Steps { get; set; } = [];
}

/// <summary>
///     One step of a season attempt: a Sonarr file ID and size, or an episode count, and the step's state. Never a path,
///     a title, or episode IDs. A step only moves forward, by conditional update.
/// </summary>
public sealed class DeletionAuditStepEntity
{
    public Guid AuditId { get; set; }

    public int Position { get; set; }

    public string Kind { get; set; } = string.Empty;

    public int? EpisodeFileId { get; set; }

    public int? EpisodeCount { get; set; }

    public long? SizeBytes { get; set; }

    public string State { get; set; } = string.Empty;

    public string? FailureCategory { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}

public sealed class DeletionAuditReasonEntity
{
    public Guid AuditId { get; set; }

    public int Position { get; set; }

    public string Reason { get; set; } = string.Empty;
}

public sealed class DeletionAuditContributionEntity
{
    public Guid AuditId { get; set; }

    public int Position { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public double NormalizedValue { get; set; }

    public double Weight { get; set; }

    public double WeightedValue { get; set; }
}

/// <summary>
///     One follow-up step after a Deleted movie or series entry (design 09 section 9.3): today only the Seerr clear. Its
///     kind, state, reason and failure category are stored codes fixed by <c>DeletionFollowUpCodes</c>, none of them 0.
///     It holds Seerr's internal media ID and the policy version only: never a title, requester, request ID, URL or
///     exception text. A row only moves forward, by conditional update, and never changes its audit entry.
/// </summary>
public sealed class DeletionAuditFollowUpEntity
{
    public Guid AuditEntryId { get; set; }

    public int Kind { get; set; }

    public int State { get; set; }

    public int? Reason { get; set; }

    public int? FailureCategory { get; set; }

    /// <summary>Set when the row reaches Sent.</summary>
    public int? SeerrMediaId { get; set; }

    public int PolicyVersion { get; set; }

    public DateTimeOffset PlannedUtc { get; set; }

    public DateTimeOffset? SentUtc { get; set; }

    public DateTimeOffset? CompletedUtc { get; set; }
}
