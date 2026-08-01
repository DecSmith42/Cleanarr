namespace Cleanarr.Domain.Scoring;

/// <summary>
///     A single, independently configurable and testable scoring rule. Implementations must be
///     deterministic for the same inputs and policy: no wall-clock reads, random values, or hidden
///     state. This is a contract only; concrete rules (critic rating, watch recency, etc.) are
///     implemented separately.
/// </summary>
public interface IScoringRule
{
    /// <summary>A stable identifier for this rule, used to correlate persisted contributions.</summary>
    string RuleId { get; }

    /// <summary>A human-readable name for this rule, shown in score-breakdown explanations.</summary>
    string DisplayName { get; }

    /// <summary>
    ///     Evaluates this rule for a single movie. <paramref name="asOfUtc" /> is the instant the
    ///     containing ranking run is pinned to, so every rule in the run agrees on "now".
    /// </summary>
    ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc);
}
