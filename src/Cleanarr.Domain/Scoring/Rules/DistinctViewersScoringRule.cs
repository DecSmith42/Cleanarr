namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Scores distinct viewers in the configured watch lookback window: fewer distinct viewers increase
///     cleanup pressure, scaled to zero at <see cref="ScoringPolicyContext.DistinctViewersNormalizationCap" />
///     viewers. That cap is deliberately smaller than <see cref="ScoringPolicyContext.TotalPlaysNormalizationCap" />
///     by default, so each additional distinct viewer moves this rule's normalized value more sharply than
///     each additional repeat play by the same viewer moves <see cref="TotalPlaysScoringRule" /> — i.e.
///     breadth of audience is weighted more strongly than repetition by one person. Requires
///     <see cref="MovieScoringInput.Watch" /> to be present; refuses to evaluate (throws
///     <see cref="ScoringDataUnavailableException" />) otherwise rather than guessing. This rule always
///     returns <see cref="ScoreContribution.Weight" /> of 1; the aggregator applies the policy-configured
///     weight for this rule.
/// </summary>
public sealed class DistinctViewersScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.DistinctViewers;

    public string DisplayName => "Distinct viewers";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        if (input.Watch is null)
            throw new ScoringDataUnavailableException(RuleId,
                "Watch activity data is required to evaluate distinct viewers but is unavailable.");

        var viewers = input.Watch.DistinctViewersInLookback;
        var normalized = 1d - Math.Min(1d, (double)viewers / policy.DistinctViewersNormalizationCap);

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = normalized,
            Weight = 1d,
            Explanation = $"{viewers} distinct viewer(s) in the lookback window, against a normalization cap of " +
                          $"{policy.DistinctViewersNormalizationCap} (smaller than the total-plays cap so breadth of " +
                          $"audience counts for more than repeat plays), yields {normalized:P0} cleanup pressure.",
        };
    }
}
