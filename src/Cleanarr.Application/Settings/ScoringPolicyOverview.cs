namespace Cleanarr.Application.Settings;

/// <summary>A known scoring rule's stable identity and display name, independent of whether it has a persisted weight yet.</summary>
public sealed record ScoringRuleCatalogEntry
{
    public required string RuleId
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Rule ID must not be empty or whitespace.", nameof(RuleId));
    } = string.Empty;

    public required string DisplayName
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Display name must not be empty or whitespace.", nameof(DisplayName));
    } = string.Empty;
}

/// <summary>
///     The scoring policy as shown in the settings UI: the current versioned policy values, every known
///     rule's current weight/enablement (defaulted for any rule not yet represented in a saved version),
///     and the full rule catalog so the UI can render a stable, complete list of every configurable rule.
/// </summary>
public sealed record ScoringPolicyOverview
{
    public required ScoringPolicyContext Policy { get; init; }

    public required IReadOnlyList<ScoringRuleSetting> RuleSettings { get; init; }

    public required IReadOnlyList<ScoringRuleCatalogEntry> RuleCatalog { get; init; }

    /// <summary>
    ///     Whether the host configured Seerr. The request rule may be enabled without it, and every deletion is then
    ///     refused, so the settings page warns; so may the requester rule, which then leaves every movie with a request
    ///     with insufficient data.
    /// </summary>
    public bool SeerrConfigured { get; init; }
}

/// <summary>
///     The editable subset of the scoring policy the settings UI persists: durations, the free-space
///     buffer, Radarr import-list protection, Seerr request protection and its window (null keeps the current
///     value), and every scoring rule's weight/enablement. Saving always
///     creates a new immutable policy version; policy values not editable here (e.g. normalization caps)
///     are carried forward unchanged from the current version rather than reset to their type defaults.
/// </summary>
public sealed record ScoringPolicyUpdate
{
    public required bool ProtectRadarrListMovies { get; init; }

    /// <summary>
    ///     Whether a recent counted Seerr request is a hard veto. Null keeps the current version's value, so a caller
    ///     that does not edit request protection never resets it.
    /// </summary>
    public bool? ProtectRecentlyRequestedMovies { get; init; }

    /// <summary>
    ///     How long after the latest counted Seerr request a movie stays protected, from 1 to 3650 days. Null keeps the
    ///     current version's value.
    /// </summary>
    public TimeSpan? RecentlyRequestedGracePeriod { get; init; }

    /// <summary>
    ///     How old a requester's latest counted Seerr request must be before the requester rule counts it, from 0 to 3650
    ///     days. Null keeps the current version's value.
    /// </summary>
    public TimeSpan? RequesterWatchMinimumRequestAge { get; init; }

    /// <summary>
    ///     Whether a confirmed movie deletion also clears the movie's Seerr record (design 09). Null keeps the current
    ///     version's value. The flag is read from the policy version revalidation loads, so it applies to deletions
    ///     confirmed after the save.
    /// </summary>
    public bool? ClearSeerrRecordAfterDeletion { get; init; }

    /// <summary>How long after release a movie is protected from cleanup regardless of score.</summary>
    public required TimeSpan PostReleaseGracePeriod
    {
        get;

        init =>
            field = value >= TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(PostReleaseGracePeriod),
                    value,
                    "Post-release grace period cannot be negative.");
    }

    /// <summary>The window over which plays and distinct viewers are aggregated.</summary>
    public required TimeSpan WatchLookbackWindow
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(WatchLookbackWindow),
                    value,
                    "Watch lookback window must be positive.");
    }

    /// <summary>The maximum age of required source data before it is treated as stale.</summary>
    public required TimeSpan DataFreshnessThreshold
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(DataFreshnessThreshold),
                    value,
                    "Data freshness threshold must be positive.");
    }

    /// <summary>How long a recently added movie is protected from cleanup regardless of score.</summary>
    public required TimeSpan RecentlyAddedGracePeriod
    {
        get;

        init =>
            field = value >= TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(RecentlyAddedGracePeriod),
                    value,
                    "Recently added grace period cannot be negative.");
    }

    /// <summary>The amount of free storage recommendations should restore.</summary>
    public required long FreeSpaceBufferBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(FreeSpaceBufferBytes),
                    value,
                    "Free space buffer cannot be negative.");
    }

    /// <summary>Every configurable rule's weight and enablement, keyed by the rule's stable ID.</summary>
    public required IReadOnlyList<ScoringRuleSetting> RuleSettings { get; init; }
}
