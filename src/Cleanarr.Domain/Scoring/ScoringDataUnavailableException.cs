namespace Cleanarr.Domain.Scoring;

/// <summary>
///     Thrown by an <see cref="IScoringRule" /> when the movie data it requires is missing or otherwise
///     unusable. Rules refuse to guess in this situation rather than silently produce a value that could
///     favor cleanup; callers (typically <see cref="ScoreAggregator" />) must treat this as "this movie
///     cannot be scored right now", not as a bug to surface as an unhandled error.
/// </summary>
public sealed class ScoringDataUnavailableException(string ruleId, string message) : Exception(message)
{
    /// <summary>The rule that could not be evaluated.</summary>
    public string RuleId { get; } = ruleId;
}
