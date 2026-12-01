namespace Cleanarr.Persistence.Entities;

/// <summary>
///     The storage allocation of one movie snapshot from a volume-mode run: a stored code and, when allocated, the volume
///     name. One row per snapshot of such a run, none for legacy or pre-feature runs. Holds no path: the folder that
///     decided the allocation is never persisted. The bytes counted on the volume are the snapshot's
///     <see cref="RankingSnapshotEntity.ReclaimableBytes" />, because an item has one volume.
/// </summary>
public sealed class RankingSnapshotStorageAllocationEntity
{
    public Guid SnapshotId { get; set; }

    /// <summary>The stored allocation code, read back through <c>StorageAllocationCodes</c>. Never zero.</summary>
    public int Code { get; set; }

    /// <summary>The volume name, present only for an allocated snapshot.</summary>
    public string? VolumeName { get; set; }
}

/// <summary>The TV equivalent of <see cref="RankingSnapshotStorageAllocationEntity" />, keyed like a TV snapshot.</summary>
public sealed class TvSnapshotStorageAllocationEntity
{
    public Guid RunId { get; set; }

    public int SonarrId { get; set; }

    /// <summary>The stored allocation code, read back through <c>StorageAllocationCodes</c>. Never zero.</summary>
    public int Code { get; set; }

    /// <summary>The volume name, present only for an allocated series.</summary>
    public string? VolumeName { get; set; }
}

/// <summary>
///     One configured volume's measurement recorded on a movie run in volume mode: its label, group, stored status and
///     failure category (through <c>StorageVolumeCodes</c>), figures, and the count and bytes of the run's selection
///     allocated to it. Holds the volume label and figures only, never a path.
/// </summary>
public sealed class RankingRunVolumeMeasurementEntity
{
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public string VolumeName { get; set; } = string.Empty;

    /// <summary>The volume group's name, or null when the volume formed no group.</summary>
    public string? GroupName { get; set; }

    public int Status { get; set; }

    public int? FailureCategory { get; set; }

    public long? FreeBytes { get; set; }

    public long? TotalBytes { get; set; }

    public DateTimeOffset? AsOfUtc { get; set; }

    public int? RecommendationItemCount { get; set; }

    public long? RecommendationReclaimedBytes { get; set; }
}

/// <summary>The TV equivalent of <see cref="RankingRunVolumeMeasurementEntity" />. TV never reuses a movie table.</summary>
public sealed class TvRunVolumeMeasurementEntity
{
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public string VolumeName { get; set; } = string.Empty;

    /// <summary>The volume group's name, or null when the volume formed no group.</summary>
    public string? GroupName { get; set; }

    public int Status { get; set; }

    public int? FailureCategory { get; set; }

    public long? FreeBytes { get; set; }

    public long? TotalBytes { get; set; }

    public DateTimeOffset? AsOfUtc { get; set; }

    public int? RecommendationItemCount { get; set; }

    public long? RecommendationReclaimedBytes { get; set; }
}
