namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Scores time since a movie was last watched: longer elapsed time increases cleanup pressure, capped
///     at <see cref="ScoringPolicyContext.MaxTimeSinceLastWatchedForNormalization" />. No plays in the
///     lookback window is a distinct, explicitly configured state
///     (<see cref="ScoringPolicyContext.NeverWatchedNormalizedValue" />) rather than a value silently derived
///     from treating an unset last-watched instant as infinitely old. It does not mean the movie was never
///     watched, only that it had no plays inside the window.
///     Requires <see cref="MovieScoringInput.Watch" /> to be present; refuses to evaluate (throws
///     <see cref="ScoringDataUnavailableException" />) otherwise rather than guessing. This rule always
///     returns <see cref="ScoreContribution.Weight" /> of 1; the aggregator applies the policy-configured
///     weight for this rule.
/// </summary>
public sealed class TimeSinceLastWatchedScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.TimeSinceLastWatched;

    public string DisplayName => "Time since last watched";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        if (input.Watch is null)
            throw new ScoringDataUnavailableException(RuleId,
                "Watch activity data is required to evaluate time since last watched but is unavailable.");

        if (!input.Watch.HasEverWatched)
            return new()
            {
                RuleId = RuleId,
                DisplayName = DisplayName,
                NormalizedValue = policy.NeverWatchedNormalizedValue,
                Weight = 1d,
                Explanation =
                    $"No plays in the lookback window since {input.Watch.LookbackWindowStartUtc:yyyy-MM-dd}: an " +
                    "explicit, configured cleanup pressure of " +
                    $"{policy.NeverWatchedNormalizedValue:P0} is used rather than treating this as an arbitrarily " +
                    "old watch.",
            };

        var lastWatchedUtc = input.Watch.LastWatchedUtc!.Value;

        if (lastWatchedUtc > asOfUtc)
            throw new ScoringDataUnavailableException(RuleId,
                $"Last watched instant ({lastWatchedUtc:O}) is after the scoring instant ({asOfUtc:O}).");

        var age = asOfUtc - lastWatchedUtc;
        var normalized = Math.Min(1d, age / policy.MaxTimeSinceLastWatchedForNormalization);

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = normalized,
            Weight = 1d,
            Explanation = $"Last watched {age.TotalDays:0} days ago (as of {asOfUtc:yyyy-MM-dd}), against a " +
                          $"{policy.MaxTimeSinceLastWatchedForNormalization.TotalDays:0}-day normalization cap, " +
                          $"yields {normalized:P0} cleanup pressure.",
        };
    }
}
