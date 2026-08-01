namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Scores total plays in the configured watch lookback window: fewer plays increase cleanup pressure,
///     scaled to zero at <see cref="ScoringPolicyContext.TotalPlaysNormalizationCap" /> plays. Requires
///     <see cref="MovieScoringInput.Watch" /> to be present; refuses to evaluate (throws
///     <see cref="ScoringDataUnavailableException" />) otherwise rather than guessing. This rule always
///     returns <see cref="ScoreContribution.Weight" /> of 1; the aggregator applies the policy-configured
///     weight for this rule.
/// </summary>
public sealed class TotalPlaysScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.TotalPlays;

    public string DisplayName => "Total plays";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        if (input.Watch is null)
            throw new ScoringDataUnavailableException(RuleId,
                "Watch activity data is required to evaluate total plays but is unavailable.");

        var plays = input.Watch.TotalPlaysInLookback;
        var normalized = 1d - Math.Min(1d, (double)plays / policy.TotalPlaysNormalizationCap);

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = normalized,
            Weight = 1d,
            Explanation = $"{plays} play(s) in the lookback window, against a normalization cap of " +
                          $"{policy.TotalPlaysNormalizationCap}, yields {normalized:P0} cleanup pressure.",
        };
    }
}
