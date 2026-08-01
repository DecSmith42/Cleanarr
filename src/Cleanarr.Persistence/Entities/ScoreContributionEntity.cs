namespace Cleanarr.Persistence.Entities;

/// <summary>EF Core entity for a single scoring rule's contribution to a ranking snapshot's score breakdown.</summary>
public sealed class ScoreContributionEntity
{
    public Guid Id { get; set; }

    public Guid SnapshotId { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public double NormalizedValue { get; set; }

    public double Weight { get; set; }

    public string Explanation { get; set; } = string.Empty;

    public RankingSnapshotEntity Snapshot { get; set; } = null!;
}
