namespace Cleanarr.Domain.Eligibility;

/// <summary>
///     A hard structural reason a movie cannot be considered for cleanup at all (as opposed to a
///     protection veto, which excludes an otherwise-eligible movie for policy reasons).
/// </summary>
public enum EligibilityReason
{
    /// <summary>The movie has no file in the library and so cannot free storage.</summary>
    NoFile,

    /// <summary>The movie has not been released yet.</summary>
    Unreleased,
}

/// <summary>A single eligibility finding paired with a human-readable explanation.</summary>
public sealed record EligibilityFinding
{
    public required EligibilityReason Reason { get; init; }

    public required string Explanation { get; init; }
}
