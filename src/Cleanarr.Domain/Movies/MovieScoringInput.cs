namespace Cleanarr.Domain.Movies;

/// <summary>
///     The complete set of application-owned inputs a scoring rule or eligibility/protection evaluator
///     needs for a single movie. <see cref="Watch" /> and <see cref="Ratings" /> are optional because that
///     data may be entirely unavailable for a given movie, which must be treated conservatively by
///     consumers rather than as a favorable cleanup signal.
/// </summary>
public sealed record MovieScoringInput
{
    public required MovieIdentity Identity { get; init; }

    public required MovieReleaseInfo Release { get; init; }

    public required MovieFileState File { get; init; }

    public MovieWatchAggregate? Watch { get; init; }

    public MovieRatings? Ratings { get; init; }

    /// <summary>
    ///     Cast, crew, and production-company data used only for allowlist protection. Null means this data
    ///     is entirely unavailable and must be treated conservatively rather than as "no matches".
    /// </summary>
    public MovieCredits? Credits { get; init; }

    /// <summary>Radarr tag IDs currently applied to the movie, used to evaluate the configurable protection tag.</summary>
    public IReadOnlyList<int> RadarrTagIds { get; init; } = [];

    /// <summary>
    ///     Whether the movie is currently present on an enabled Radarr import list. Null means membership
    ///     could not be determined and must be handled conservatively when list protection is enabled.
    /// </summary>
    public bool? IsOnRadarrImportList { get; init; } = false;

    /// <summary>
    ///     The movie's aggregate Seerr request history. Null means it was unavailable, incomplete, or not gathered,
    ///     and must be handled conservatively when request protection is enabled.
    /// </summary>
    public RequestHistorySummary? Requests { get; init; }

    /// <summary>
    ///     Whether the movie's Seerr requesters have played it, as counts only (design 09). Null means Seerr history, a
    ///     user list needed for a requested movie, or watch activity was unavailable, or the requester rule is off; it is
    ///     never the same as zero requesters.
    /// </summary>
    public RequesterWatchSummary? RequesterWatch { get; init; }
}
