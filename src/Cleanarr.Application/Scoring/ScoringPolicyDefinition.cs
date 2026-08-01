namespace Cleanarr.Application.Scoring;

/// <summary>A single scoring rule's persisted, configurable weight and enablement.</summary>
public sealed record ScoringRuleSetting
{
    public required string RuleId
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Rule ID must not be empty or whitespace.", nameof(RuleId));
    } = string.Empty;

    public required double Weight
    {
        get;

        init =>
            field = value >= 0d
                ? value
                : throw new ArgumentOutOfRangeException(nameof(Weight), value, "Weight cannot be negative.");
    }

    public required bool IsEnabled { get; init; }
}

/// <summary>
///     The full, persisted scoring configuration: the versioned <see cref="ScoringPolicyContext" /> plus
///     every configurable rule's weight and enablement.
/// </summary>
public sealed record ScoringPolicyDefinition
{
    public required ScoringPolicyContext Policy { get; init; }

    public required IReadOnlyList<ScoringRuleSetting> RuleSettings { get; init; }
}
