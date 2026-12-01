namespace Cleanarr.Persistence.Entities;

/// <summary>
///     One immutable automation policy version. Movies and TV use the same shape in separate tables with separate
///     version sequences. Insert only.
/// </summary>
public abstract class AutomationPolicyEntity
{
    public int Version { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public string Mode { get; set; } = string.Empty;

    public int MaxItemsPerRun { get; set; }

    /// <summary>Null only while the mode is Off: the byte limit has no default.</summary>
    public long? MaxBytesPerRun { get; set; }

    public long? TargetFreeBytes { get; set; }

    public long MinimumGapTicks { get; set; }

    public int ApprovedRankingPolicyVersion { get; set; }
}

public sealed class MovieAutomationPolicyEntity : AutomationPolicyEntity;

/// <summary>A TV automation policy version; <see cref="AutomationPolicyEntity.ApprovedRankingPolicyVersion" /> is a TV policy version.</summary>
public sealed class TvAutomationPolicyEntity : AutomationPolicyEntity;

/// <summary>One kill-switch event. Insert only; the latest row is the current state.</summary>
public sealed class AutomationControlEventEntity
{
    public long Sequence { get; set; }

    public bool Paused { get; set; }

    public DateTimeOffset ChangedUtc { get; set; }
}

/// <summary>
///     One automation run. Its only update is Running to a final status, once, plus the startup Interrupted sweep. The
///     ranking run is referenced by value, so runs never depend on ranking history being retained.
/// </summary>
public sealed class AutomationRunEntity
{
    public long Sequence { get; set; }

    public Guid Id { get; set; }

    public string Library { get; set; } = string.Empty;

    public string Mode { get; set; } = string.Empty;

    public string Trigger { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string? StopReason { get; set; }

    public string? SkipReason { get; set; }

    /// <summary>A code-authored withheld reason, never source text.</summary>
    public string? SkipDetail { get; set; }

    public string Warnings { get; set; } = string.Empty;

    public int AutomationPolicyVersion { get; set; }

    public Guid? RankingRunId { get; set; }

    public int? RankingPolicyVersion { get; set; }

    public int MaxItemsPerRun { get; set; }

    public long? MaxBytesPerRun { get; set; }

    public long? TargetFreeBytes { get; set; }

    public DateTimeOffset StartedUtc { get; set; }

    public DateTimeOffset? CompletedUtc { get; set; }

    public long? StartFreeBytes { get; set; }

    public long? StartTotalBytes { get; set; }

    public DateTimeOffset? StartMeasuredUtc { get; set; }

    public long? EndFreeBytes { get; set; }

    public int ItemsPlanned { get; set; }

    public int ItemsDeleted { get; set; }

    public long ExpectedBytesDeleted { get; set; }
}

/// <summary>One planned item of a run. Insert only. The deletion audit entry is referenced by value.</summary>
public sealed class AutomationRunItemEntity
{
    public Guid RunId { get; set; }

    public int Position { get; set; }

    public string MediaKind { get; set; } = string.Empty;

    public int ManagerId { get; set; }

    public int? TmdbId { get; set; }

    public int? TvdbId { get; set; }

    public string? Title { get; set; }

    public long ExpectedBytes { get; set; }

    public long CumulativeExpectedBytes { get; set; }

    public double RankingScore { get; set; }

    public string Outcome { get; set; } = string.Empty;

    public Guid? DeletionAuditId { get; set; }

    public long? FreeBytesAfter { get; set; }

    public long? ProjectedFreeBytesAfter { get; set; }

    public DateTimeOffset RecordedUtc { get; set; }

    public List<AutomationRunItemReasonEntity> Reasons { get; set; } = [];
}

/// <summary>A dry-run item's refusal reason. Insert only.</summary>
public sealed class AutomationRunItemReasonEntity
{
    public Guid RunId { get; set; }

    public int Position { get; set; }

    public int Index { get; set; }

    public string Reason { get; set; } = string.Empty;
}

/// <summary>An admin's acknowledgement of an interrupted or latched run. Insert only, one per run.</summary>
public sealed class AutomationRunReviewEntity
{
    public Guid RunId { get; set; }

    public DateTimeOffset AcknowledgedUtc { get; set; }
}

/// <summary>
///     An admin's review of one unresolved deletion attempt. Insert only, at most one per audit entry, referenced by
///     value. It has no free-text column.
/// </summary>
public sealed class DeletionAuditReviewEntity
{
    public Guid AuditId { get; set; }

    public DateTimeOffset ReviewedUtc { get; set; }

    public string Resolution { get; set; } = string.Empty;
}
