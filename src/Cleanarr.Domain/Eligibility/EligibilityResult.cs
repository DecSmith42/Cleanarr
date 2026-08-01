namespace Cleanarr.Domain.Eligibility;

/// <summary>
///     The outcome of evaluating whether a movie may be considered for cleanup at all. An eligible
///     result always has no findings; an ineligible result always carries at least one finding
///     explaining why, so the reason is visible wherever the result is shown.
/// </summary>
public sealed record EligibilityResult
{
    private EligibilityResult() { }

    public bool IsEligible { get; private init; }

    public IReadOnlyList<EligibilityFinding> Findings { get; private init; } = [];

    public static EligibilityResult Eligible() =>
        new()
        {
            IsEligible = true,
            Findings = [],
        };

    public static EligibilityResult Ineligible(params EligibilityFinding[] findings)
    {
        if (findings.Length == 0)
            throw new ArgumentException("At least one finding is required to mark a movie ineligible.",
                nameof(findings));

        return new()
        {
            IsEligible = false,
            Findings = findings,
        };
    }
}
