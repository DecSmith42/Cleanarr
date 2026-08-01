namespace Cleanarr.Persistence.Entities;

/// <summary>EF Core entity for a single eligibility finding attached to a ranking snapshot.</summary>
public sealed class EligibilityFindingEntity
{
    public Guid Id { get; set; }

    public Guid SnapshotId { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string Explanation { get; set; } = string.Empty;

    public RankingSnapshotEntity Snapshot { get; set; } = null!;
}
