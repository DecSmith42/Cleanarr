namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Scores time since a movie was added to the library: longer elapsed time increases cleanup
///     pressure, capped at <see cref="ScoringPolicyContext.MaxTimeSinceAddedForNormalization" />. Recently
///     added movies are protected outright by
///     <see cref="Protection.ProtectionReason.RecentlyAddedGracePeriod" />, so this rule's rising pressure
///     only matters once that grace period has elapsed. Requires <see cref="Movies.MovieFileState.AddedUtc" />
///     to be present; refuses to evaluate (throws <see cref="ScoringDataUnavailableException" />) otherwise
///     rather than guessing. This rule always returns <see cref="ScoreContribution.Weight" /> of 1; the
///     aggregator applies the policy-configured weight for this rule.
/// </summary>
public sealed class TimeSinceAddedScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.TimeSinceAdded;

    public string DisplayName => "Time since added";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        if (input.File.AddedUtc is null)
            throw new ScoringDataUnavailableException(RuleId,
                "The date the movie was added to the library is required but is unavailable.");

        var addedUtc = input.File.AddedUtc.Value;

        if (addedUtc > asOfUtc)
            throw new ScoringDataUnavailableException(RuleId,
                $"Added instant ({addedUtc:O}) is after the scoring instant ({asOfUtc:O}).");

        var age = asOfUtc - addedUtc;
        var normalized = Math.Min(1d, age / policy.MaxTimeSinceAddedForNormalization);

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = normalized,
            Weight = 1d,
            Explanation = $"Added {age.TotalDays:0} days ago (as of {asOfUtc:yyyy-MM-dd}), against a " +
                          $"{policy.MaxTimeSinceAddedForNormalization.TotalDays:0}-day normalization cap, " +
                          $"yields {normalized:P0} cleanup pressure.",
        };
    }
}
