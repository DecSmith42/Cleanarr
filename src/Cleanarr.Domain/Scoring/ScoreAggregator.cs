namespace Cleanarr.Domain.Scoring;

/// <summary>
///     Combines every currently enabled <see cref="IScoringRule" />'s contribution for a single movie into
///     one deterministic <see cref="ScoreBreakdown" />, or reports that scoring could not be completed
///     because required movie data was unavailable. Implementations must be deterministic for the same
///     inputs: no wall-clock reads, random values, or hidden state.
/// </summary>
public interface IScoreAggregator
{
    /// <summary>
    ///     Aggregates every rule named in <paramref name="enabledRuleWeights" /> for a single movie.
    ///     <paramref name="asOfUtc" /> is the instant the containing ranking run is pinned to, so every rule
    ///     agrees on "now".
    /// </summary>
    ScoreAggregationResult Aggregate(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        IReadOnlyList<ScoringRuleWeight> enabledRuleWeights,
        DateTimeOffset asOfUtc);
}

/// <summary>
///     Deterministic implementation of <see cref="IScoreAggregator" />. Constructed with the full set of
///     known <see cref="IScoringRule" /> implementations (typically supplied via dependency injection);
///     <see cref="Aggregate" /> then evaluates only the subset named in the caller-supplied, already
///     enabled-filtered <see cref="ScoringRuleWeight" /> list. A rule with no corresponding entry in that
///     list is simply never evaluated — disabling a rule can only ever lower the resulting score, never
///     raise it, so it is always safe.
/// </summary>
public sealed class ScoreAggregator : IScoreAggregator
{
    private readonly IReadOnlyDictionary<string, IScoringRule> _rulesById;

    public ScoreAggregator(IEnumerable<IScoringRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var rulesById = new Dictionary<string, IScoringRule>();

        foreach (var rule in rules)
            if (!rulesById.TryAdd(rule.RuleId, rule))
                throw new ArgumentException($"Duplicate rule ID '{rule.RuleId}' registered with the aggregator.",
                    nameof(rules));

        _rulesById = rulesById;
    }

    public ScoreAggregationResult Aggregate(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        IReadOnlyList<ScoringRuleWeight> enabledRuleWeights,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(enabledRuleWeights);

        var seenRuleIds = new HashSet<string>();

        foreach (var ruleWeight in enabledRuleWeights)
        {
            if (!seenRuleIds.Add(ruleWeight.RuleId))
                throw new ArgumentException($"Duplicate configured weight for rule ID '{ruleWeight.RuleId}'.",
                    nameof(enabledRuleWeights));

            if (!_rulesById.ContainsKey(ruleWeight.RuleId))
                throw new ArgumentException($"Configured weight refers to unknown rule ID '{ruleWeight.RuleId}'.",
                    nameof(enabledRuleWeights));
        }

        var contributions = new List<ScoreContribution>(enabledRuleWeights.Count);
        var insufficientDataReasons = new List<string>();

        foreach (var ruleWeight in enabledRuleWeights)
        {
            var rule = _rulesById[ruleWeight.RuleId];

            try
            {
                var contribution = rule.Evaluate(input, policy, asOfUtc);

                contributions.Add(contribution with
                {
                    Weight = ruleWeight.Weight,
                });
            }
            catch (ScoringDataUnavailableException ex)
            {
                insufficientDataReasons.Add($"{rule.DisplayName} ({rule.RuleId}): {ex.Message}");
            }
        }

        if (insufficientDataReasons.Count > 0)
            return ScoreAggregationResult.InsufficientData([.. insufficientDataReasons]);

        var breakdown = new ScoreBreakdown
        {
            Contributions = contributions,
            PolicyVersion = policy.PolicyVersion,
            CalculatedAtUtc = asOfUtc,
        };

        return ScoreAggregationResult.Scored(breakdown);
    }
}
