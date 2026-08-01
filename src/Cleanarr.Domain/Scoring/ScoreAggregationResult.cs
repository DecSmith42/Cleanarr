namespace Cleanarr.Domain.Scoring;

/// <summary>
///     The outcome of aggregating every enabled scoring rule for a single movie: either a complete
///     <see cref="ScoreBreakdown" />, or an explicit list of reasons scoring could not be completed. A movie
///     is never partially scored — if any enabled rule cannot evaluate its required data, no breakdown is
///     produced at all, so a snapshot never silently implies a favorable (or unfavorable) score built from
///     incomplete inputs.
/// </summary>
public sealed record ScoreAggregationResult
{
    private ScoreAggregationResult() { }

    public ScoreBreakdown? Breakdown { get; private init; }

    public IReadOnlyList<string> InsufficientDataReasons { get; private init; } = [];

    /// <summary>Whether aggregation produced a usable score breakdown.</summary>
    public bool CanScore => Breakdown is not null;

    public static ScoreAggregationResult Scored(ScoreBreakdown breakdown)
    {
        ArgumentNullException.ThrowIfNull(breakdown);

        return new()
        {
            Breakdown = breakdown,
            InsufficientDataReasons = [],
        };
    }

    public static ScoreAggregationResult InsufficientData(params string[] reasons)
    {
        if (reasons.Length == 0)
            throw new ArgumentException("At least one reason is required to mark aggregation as unable to score.",
                nameof(reasons));

        return new()
        {
            Breakdown = null,
            InsufficientDataReasons = reasons,
        };
    }
}
