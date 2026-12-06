namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Adds cleanup pressure when the people who requested a movie in Seerr have not played it (design 09 §5). The
///     value is the share of requesters in the <c>NotWatched</c> bucket of <see cref="MovieScoringInput.RequesterWatch" />;
///     a movie nobody requested scores 0. Throws <see cref="ScoringDataUnavailableException" /> when the summary is null
///     or its counts do not add up, so the movie is <c>InsufficientData</c>. The explanation is one of the fixed texts
///     in <see cref="RequesterWatchText" />. Off by default; the aggregator applies the policy weight.
/// </summary>
public sealed class RequesterUnwatchedScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.RequesterUnwatched;

    public string DisplayName => "Requester has not watched";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        if (input.RequesterWatch is not { IsConsistent: true } summary)
            throw new ScoringDataUnavailableException(RuleId, RequesterWatchText.Unavailable);

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = summary.NormalizedValue,
            Weight = 1d,
            Explanation = RequesterWatchText.For(summary),
        };
    }
}
