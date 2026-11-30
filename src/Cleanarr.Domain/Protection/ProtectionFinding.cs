namespace Cleanarr.Domain.Protection;

/// <summary>
///     A hard protection veto that excludes an otherwise-eligible movie from cleanup. Protections are
///     vetoes, not negative score contributions: a protected movie is never ranked for cleanup
///     regardless of its computed score.
/// </summary>
public enum ProtectionReason
{
    /// <summary>The movie is within the configurable post-release grace period.</summary>
    PostReleaseGracePeriod,

    /// <summary>The movie is within the configurable recently-added grace period.</summary>
    RecentlyAddedGracePeriod,

    /// <summary>The movie's TMDb ID is explicitly allowlisted.</summary>
    AllowlistedMovie,

    /// <summary>The movie matches an allowlisted TMDb person (cast, director, writer, or crew).</summary>
    AllowlistedPerson,

    /// <summary>The movie matches an allowlisted TMDb production company.</summary>
    AllowlistedCompany,

    /// <summary>The movie carries a configured local protection tag in Radarr.</summary>
    RadarrTag,

    /// <summary>The movie is present on one or more enabled Radarr import lists.</summary>
    RadarrList,

    /// <summary>Required metadata for scoring is missing or stale.</summary>
    MissingRequiredData,

    /// <summary>The movie's cross-service identity could not be resolved.</summary>
    UnresolvedIdentity,

    /// <summary>The movie's cross-service identity was resolved only through an ambiguous, low-confidence match.</summary>
    AmbiguousCorrelation,

    /// <summary>An operator manually protected the movie outside of a configured rule.</summary>
    Manual,

    /// <summary>
    ///     The movie has a counted Seerr request inside the policy's request window. Appended last so existing
    ///     member positions do not change.
    /// </summary>
    RecentlyRequested,
}

/// <summary>A single protection finding paired with a human-readable explanation.</summary>
public sealed record ProtectionFinding
{
    public required ProtectionReason Reason { get; init; }

    public required string Explanation { get; init; }
}
