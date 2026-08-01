namespace Cleanarr.Domain.Eligibility;

/// <summary>
///     Evaluates the hard, structural eligibility rules that decide whether a movie may be considered for
///     cleanup at all: it must have a file to reclaim, and it must be confirmed released. Implementations
///     must be deterministic for the same inputs: no wall-clock reads, random values, or hidden state.
/// </summary>
public interface IEligibilityEvaluator
{
    /// <summary>
    ///     Evaluates eligibility for a single movie. <paramref name="asOfUtc" /> is the instant the
    ///     containing ranking run is pinned to, so every rule agrees on "now".
    /// </summary>
    EligibilityResult Evaluate(MovieScoringInput input, DateTimeOffset asOfUtc);
}

/// <summary>Deterministic, fixed-clock implementation of <see cref="IEligibilityEvaluator" />.</summary>
public sealed class EligibilityEvaluator : IEligibilityEvaluator
{
    public EligibilityResult Evaluate(MovieScoringInput input, DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);

        var findings = new List<EligibilityFinding>();

        if (!input.File.HasFile)
            findings.Add(new()
            {
                Reason = EligibilityReason.NoFile,
                Explanation = "The movie has no file in the library and so cannot free storage.",
            });

        var effectiveReleaseUtc = input.Release.EffectiveReleaseUtc;

        if (effectiveReleaseUtc is null)
            findings.Add(new()
            {
                Reason = EligibilityReason.Unreleased,
                Explanation =
                    "No digital, physical, or generic release date is known, so the movie cannot be confirmed released.",
            });
        else if (effectiveReleaseUtc.Value > asOfUtc)
            findings.Add(new()
            {
                Reason = EligibilityReason.Unreleased,
                Explanation =
                    $"The movie's release date ({effectiveReleaseUtc.Value:yyyy-MM-dd}) has not yet occurred as of {asOfUtc:yyyy-MM-dd}.",
            });

        return findings.Count == 0
            ? EligibilityResult.Eligible()
            : EligibilityResult.Ineligible([.. findings]);
    }
}
