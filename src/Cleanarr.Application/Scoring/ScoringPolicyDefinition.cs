namespace Cleanarr.Application.Scoring;

/// <summary>A single scoring rule's persisted, configurable weight and enablement.</summary>
public sealed record ScoringRuleSetting
{
    public required string RuleId
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Rule ID must not be empty or whitespace.", nameof(RuleId));
    } = string.Empty;

    public required double Weight
    {
        get;

        init =>
            field = value >= 0d
                ? value
                : throw new ArgumentOutOfRangeException(nameof(Weight), value, "Weight cannot be negative.");
    }

    public required bool IsEnabled { get; init; }
}

/// <summary>
///     The full, persisted scoring configuration: the versioned <see cref="ScoringPolicyContext" /> plus
///     every configurable rule's weight and enablement.
/// </summary>
public sealed record ScoringPolicyDefinition
{
    public required ScoringPolicyContext Policy { get; init; }

    public required IReadOnlyList<ScoringRuleSetting> RuleSettings { get; init; }

    /// <summary>
    ///     The load-time and save-time check of a movie policy's rule rows (design 09 §7.2), as
    ///     <c>SeriesPolicy.Validate</c> does for TV: every rule ID, enabled or not, must be one in
    ///     <see cref="ScoringRuleIds.All" />, and none may repeat. A version stored by a newer Cleanarr with a rule this
    ///     one does not know therefore fails closed rather than scoring without it.
    /// </summary>
    /// <exception cref="InvalidDataException">An unknown or repeated rule ID.</exception>
    public static void ValidateRuleSettings(IEnumerable<ScoringRuleSetting> ruleSettings)
    {
        ArgumentNullException.ThrowIfNull(ruleSettings);

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var setting in ruleSettings)
        {
            if (!ScoringRuleIds.All.Contains(setting.RuleId, StringComparer.Ordinal))
                throw new InvalidDataException("The movie scoring policy names a scoring rule this version does not know.");

            if (!seen.Add(setting.RuleId))
                throw new InvalidDataException("The movie scoring policy names a scoring rule more than once.");
        }
    }
}
