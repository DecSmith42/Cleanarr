namespace Cleanarr.Application.Protection;

/// <summary>
///     Composes cross-service identity correlation with <see cref="IProtectionEvaluator" /> to produce the
///     complete protection result for a single movie: an unresolved identity is always protected outright, a
///     low-confidence fallback match is protected in addition to any domain-level findings, and a confirmed
///     identity carries only the domain-level findings.
/// </summary>
public interface IMovieProtectionEvaluator
{
    /// <summary>
    ///     Evaluates protection for a single source movie reference. <paramref name="input" /> must be
    ///     supplied whenever <paramref name="correlation" /> resolved to an identity (i.e. its confidence is
    ///     not <see cref="CorrelationConfidence.Unresolved" />); it is ignored when unresolved, since no
    ///     identity exists to build scoring input from.
    /// </summary>
    ProtectionResult Evaluate(
        MovieIdentityCorrelation correlation,
        MovieScoringInput? input,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        DateTimeOffset asOfUtc);
}

/// <summary>Deterministic implementation of <see cref="IMovieProtectionEvaluator" />.</summary>
public sealed class MovieProtectionEvaluator(IProtectionEvaluator domainEvaluator) : IMovieProtectionEvaluator
{
    private readonly IProtectionEvaluator _domainEvaluator =
        domainEvaluator ?? throw new ArgumentNullException(nameof(domainEvaluator));

    public ProtectionResult Evaluate(
        MovieIdentityCorrelation correlation,
        MovieScoringInput? input,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(correlation);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(protectionPolicy);

        if (correlation.Confidence == CorrelationConfidence.Unresolved)
            return ProtectionResult.Protect(new ProtectionFinding
            {
                Reason = ProtectionReason.UnresolvedIdentity,
                Explanation = $"No stable cross-service identity could be resolved for {correlation.Source.Source} " +
                              $"reference '{correlation.Source.SourceId}'.",
            });

        if (input is null)
            throw new ArgumentException("A scoring input is required once identity correlation has resolved.",
                nameof(input));

        var findings = new List<ProtectionFinding>();

        if (correlation.Confidence == CorrelationConfidence.LowConfidenceFallback)
            findings.Add(new()
            {
                Reason = ProtectionReason.AmbiguousCorrelation,
                Explanation =
                    $"Identity for {correlation.Source.Source} reference '{correlation.Source.SourceId}' was " +
                    "resolved only through a low-confidence title/year fallback match.",
            });

        var domainResult = _domainEvaluator.Evaluate(input, policy, protectionPolicy, asOfUtc);
        findings.AddRange(domainResult.Findings);

        return findings.Count == 0
            ? ProtectionResult.NotProtected()
            : ProtectionResult.Protect([.. findings]);
    }
}
