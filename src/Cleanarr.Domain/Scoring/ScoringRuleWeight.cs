namespace Cleanarr.Domain.Scoring;

/// <summary>
///     A single scoring rule's configured weight, as applied by <see cref="ScoreAggregator" />. Only rules
///     that are currently enabled should be represented here at all: enablement is a filtering concern for
///     the caller supplying this list (typically mapped from persisted, application-owned settings), not a
///     flag carried alongside the weight, so a disabled rule can never accidentally be evaluated by
///     forgetting to check a flag.
/// </summary>
public sealed record ScoringRuleWeight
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
}
