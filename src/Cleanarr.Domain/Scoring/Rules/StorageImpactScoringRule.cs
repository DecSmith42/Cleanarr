namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     Scores a movie's file size: larger files increase cleanup pressure, but the contribution is capped
///     at <see cref="ScoringPolicyContext.StorageImpactNormalizationCapBytes" /> so storage impact remains
///     bounded in the base cleanup score and does not unfairly dominate the ranking of large but otherwise
///     well-liked movies. Full storage-size-driven selection belongs to recommendation selection, not this
///     rule. Requires a file with a known size; refuses to evaluate (throws
///     <see cref="ScoringDataUnavailableException" />) otherwise rather than guessing. This rule always
///     returns <see cref="ScoreContribution.Weight" /> of 1; the aggregator applies the policy-configured
///     weight for this rule.
/// </summary>
public sealed class StorageImpactScoringRule : IScoringRule
{
    public string RuleId => ScoringRuleIds.StorageImpact;

    public string DisplayName => "Storage impact";

    public ScoreContribution Evaluate(MovieScoringInput input, ScoringPolicyContext policy, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);

        if (!input.File.HasFile || input.File.FileSizeBytes is null)
            throw new ScoringDataUnavailableException(RuleId,
                "A known file size is required to evaluate storage impact but is unavailable.");

        var bytes = input.File.FileSizeBytes.Value;
        var normalized = Math.Min(1d, (double)bytes / policy.StorageImpactNormalizationCapBytes);

        return new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = normalized,
            Weight = 1d,
            Explanation =
                $"File size {bytes:N0} bytes, capped at {policy.StorageImpactNormalizationCapBytes:N0} bytes, " +
                $"yields {normalized:P0} cleanup pressure (bounded so large files are not unfairly penalized).",
        };
    }
}
