namespace Cleanarr.Domain.Scoring;

/// <summary>
///     A single named rule's contribution to a movie's cleanup score, carrying enough context to render
///     a full score-breakdown explanation in the UI.
/// </summary>
public sealed record ScoreContribution
{
    public required string RuleId { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>The rule's raw input normalized to a 0..1 range, before weighting.</summary>
    public required double NormalizedValue
    {
        get;

        init =>
            field = value is >= 0d and <= 1d
                ? value
                : throw new ArgumentOutOfRangeException(nameof(NormalizedValue),
                    value,
                    "Normalized value must be between 0 and 1.");
    }

    public required double Weight
    {
        get;

        init =>
            field = value >= 0d
                ? value
                : throw new ArgumentOutOfRangeException(nameof(Weight), value, "Weight cannot be negative.");
    }

    public required string Explanation { get; init; }

    /// <summary>This rule's contribution to the total cleanup score.</summary>
    public double WeightedContribution => NormalizedValue * Weight;
}
