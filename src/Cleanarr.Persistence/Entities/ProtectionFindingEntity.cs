namespace Cleanarr.Persistence.Entities;

/// <summary>EF Core entity for a single protection finding attached to a ranking snapshot.</summary>
public sealed class ProtectionFindingEntity
{
    public Guid Id { get; set; }

    public Guid SnapshotId { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string Explanation { get; set; } = string.Empty;

    public RankingSnapshotEntity Snapshot { get; set; } = null!;
}
