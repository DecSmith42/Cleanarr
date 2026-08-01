namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Scores a movie's TMDb audience rating: a lower rating increases cleanup pressure, scaled down by
///     vote-count confidence so a rating backed by only a handful of votes cannot dominate the way a
///     rating backed by thousands of votes can. A missing rating, or a rating with no (or zero) vote
///     count, is treated as explicitly neutral (zero contribution) per <see cref="MovieRatings" />. This
///     rule always returns <see cref="ScoreContribution.Weight" /> of 1; the aggregator applies the
///     policy-configured weight for this rule.
/// </summary>
public sealed class AudienceRatingScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.AudienceRating;

    public string DisplayName => "Audience rating";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        var audience = input.Ratings?.Audience;

        if (audience is null || audience.VoteCount is null or 0)
            return new()
            {
                RuleId = RuleId,
                DisplayName = DisplayName,
                NormalizedValue = 0d,
                Weight = 1d,
                Explanation = "No TMDb audience rating with a usable vote count is available; this rule " +
                              "contributes no cleanup pressure.",
            };

        var confidence = Math.Min(1d, (double)audience.VoteCount.Value / policy.MinimumVoteCountForRatingConfidence);
        var ratingPressure = 1d - audience.NormalizedScore;
        var normalized = ratingPressure * confidence;

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = normalized,
            Weight = 1d,
            Explanation =
                $"Audience score {audience.Score:0.#} ({audience.Scale}) from {audience.VoteCount} votes is " +
                $"{audience.NormalizedScore:P0} favorable (raw pressure {ratingPressure:P0}), scaled by " +
                $"{confidence:P0} confidence (vote-count threshold {policy.MinimumVoteCountForRatingConfidence}) " +
                $"to {normalized:P0}.",
        };
    }
}
