namespace Cleanarr.Persistence.Entities;

/// <summary>EF Core entity for a single scoring rule's configured weight and enablement within one policy version.</summary>
public sealed class ScoringRuleWeightEntity
{
    public int PolicyVersion { get; set; }

    public string RuleId { get; set; } = string.Empty;

    public double Weight { get; set; }

    public bool IsEnabled { get; set; }

    public ScoringPolicyEntity Policy { get; set; } = null!;
}
