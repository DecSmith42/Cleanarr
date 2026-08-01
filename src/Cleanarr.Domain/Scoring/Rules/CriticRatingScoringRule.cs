namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Scores a movie's critic rating: a lower rating increases cleanup pressure. A missing critic rating
///     is treated as explicitly neutral (zero contribution), never as a favorable or unfavorable signal,
///     per <see cref="MovieRatings" />. This rule always returns <see cref="ScoreContribution.Weight" /> of
///     1; the aggregator applies the policy-configured weight for this rule.
/// </summary>
public sealed class CriticRatingScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.CriticRating;

    public string DisplayName => "Critic rating";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        var critic = input.Ratings?.Critic;

        if (critic is null)
            return new()
            {
                RuleId = RuleId,
                DisplayName = DisplayName,
                NormalizedValue = 0d,
                Weight = 1d,
                Explanation = "No critic rating is available; this rule contributes no cleanup pressure " +
                              "(absence is treated as neutral, not favorable).",
            };

        var normalized = 1d - critic.NormalizedScore;

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = normalized,
            Weight = 1d,
            Explanation =
                $"Critic score {critic.Score:0.#} ({critic.Scale}) is {critic.NormalizedScore:P0} favorable, " +
                $"so cleanup pressure from this rule is {normalized:P0}.",
        };
    }
}
