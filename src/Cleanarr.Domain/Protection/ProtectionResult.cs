namespace Cleanarr.Domain.Protection;

/// <summary>
///     The outcome of evaluating hard protection rules for a movie. An unprotected result always has no
///     findings; a protected result always carries at least one finding explaining why, so the reason is
///     visible wherever the result is shown.
/// </summary>
public sealed record ProtectionResult
{
    private ProtectionResult() { }

    public bool IsProtected { get; private init; }

    public IReadOnlyList<ProtectionFinding> Findings { get; private init; } = [];

    public static ProtectionResult NotProtected() =>
        new()
        {
            IsProtected = false,
            Findings = [],
        };

    public static ProtectionResult Protect(params ProtectionFinding[] findings)
    {
        if (findings.Length == 0)
            throw new ArgumentException("At least one finding is required to mark a movie protected.",
                nameof(findings));

        return new()
        {
            IsProtected = true,
            Findings = findings,
        };
    }
}
