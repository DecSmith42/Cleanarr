namespace Cleanarr.Persistence.Entities;

/// <summary>
///     EF Core entity for a single ranking run's lifecycle: timestamps, status, policy version, storage
///     measurement, and recommendation totals. Linked to <see cref="RankingSnapshotEntity" /> rows only by
///     the shared <c>RunId</c> value, not a database foreign key, so the two stores remain independently
///     usable and testable.
/// </summary>
public sealed class RankingRunEntity
{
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

    public List<RankingRunSourceFailureEntity> Failures { get; set; } = [];
}
