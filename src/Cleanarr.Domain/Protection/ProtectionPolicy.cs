namespace Cleanarr.Domain.Protection;

/// <summary>A single allowlisted TMDb person, scoped to the role that qualifies for protection.</summary>
public sealed record PersonAllowlistEntry
{
    public required int TmdbPersonId
    {
        get;

        init =>
            field = value > 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(TmdbPersonId),
                    value,
                    "TMDb person ID must be a positive integer.");
    }

    public required CreditRole Role { get; init; }
}

/// <summary>
///     Configured, persisted protection allowlists and the local Radarr protection tag, evaluated as hard
///     vetoes rather than score contributions. All collections default to empty so a policy with no
///     configured overrides evaluates no allowlist/tag protections.
/// </summary>
public sealed record ProtectionPolicy
{
    public IReadOnlyCollection<int> AllowlistedMovieTmdbIds { get; init; } = [];

    public IReadOnlyCollection<PersonAllowlistEntry> AllowlistedPeople { get; init; } = [];

    public IReadOnlyCollection<int> AllowlistedCompanyTmdbIds { get; init; } = [];

    /// <summary>Radarr tag IDs that, when present on a movie, protect it regardless of score.</summary>
    public IReadOnlyCollection<int> ProtectionRadarrTagIds { get; init; } = [];

    /// <summary>
    ///     TMDb movie IDs an operator has manually protected outside of a configured allowlist rule.
    ///     Evaluated as a hard veto producing a <see cref="ProtectionReason.Manual" /> finding.
    /// </summary>
    public IReadOnlyCollection<int> ManuallyProtectedMovieTmdbIds { get; init; } = [];
}
