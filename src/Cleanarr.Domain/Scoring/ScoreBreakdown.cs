namespace Cleanarr.Domain.Scoring;

/// <summary>
///     The full, explainable breakdown of a movie's cleanup score: every rule's contribution plus the
///     policy version and instant the score was calculated, so a snapshot can always be traced back to
///     the deterministic inputs that produced it.
/// </summary>
public sealed record ScoreBreakdown
{
    public required IReadOnlyList<ScoreContribution> Contributions { get; init; }

    public required int PolicyVersion
    {
        get;

        init =>
            field = value >= 1
                ? value
                : throw new ArgumentOutOfRangeException(nameof(PolicyVersion),
                    value,
                    "Policy version must be at least 1.");
    }

    public required DateTimeOffset CalculatedAtUtc { get; init; }

    /// <summary>The sum of every rule's weighted contribution. Higher means a stronger cleanup candidate.</summary>
    public double TotalScore => Contributions.Sum(c => c.WeightedContribution);
}
