namespace Cleanarr.Domain.Requests;

/// <summary>
///     The fixed explanations of the requester rules (design 09 §5.3). They contain no counts, dates, IDs or names, so a
///     persisted explanation cannot identify a requester.
/// </summary>
public static class RequesterWatchText
{
    public const string NotRequested = "Not requested in Seerr.";

    public const string NoneWatched = "No requester has played this in the lookback window.";

    public const string SomeNotWatched = "Some requesters have not played this in the lookback window.";

    public const string Unmatched =
        "A requester could not be matched to a Tautulli user, so is treated as having watched for scoring.";

    public const string RequestBeforeLookback =
        "A request predates the lookback window, so is treated as having watched for scoring.";

    public const string TooRecent = "A request is too recent to count.";

    public const string AllWatched = "Every requester has played this in the lookback window.";

    /// <summary>The message both rules throw with when the summary is unavailable or inconsistent.</summary>
    public const string Unavailable =
        "Seerr request history, the Seerr or Tautulli user list, watch activity, or a verifiable match between the " +
        "item and its Seerr requests is unavailable, so whether the requesters have played this cannot be determined.";

    /// <summary>
    ///     Every fixed text, in table order. Used to check that a persisted explanation is one of them.
    /// </summary>
    public static IReadOnlyList<string> All { get; } =
        [NotRequested, NoneWatched, SomeNotWatched, Unmatched, RequestBeforeLookback, TooRecent, AllWatched];

    /// <summary>
    ///     The explanation of <paramref name="summary" />: the first text in §5.3 order that applies. When some
    ///     requesters have not watched and another bucket that is not <c>Watched</c> is non-empty, the first of the
    ///     unmatched, before-lookback and too-recent texts that applies is appended, so an unmatched requester is always
    ///     stated.
    /// </summary>
    /// <param name="summary">A consistent summary.</param>
    public static string For(RequesterWatchSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        if (summary.Requesters == 0)
            return NotRequested;

        if (summary.NotWatched == summary.Requesters)
            return NoneWatched;

        if (summary.NotWatched > 0)
            return Qualifier(summary) is { } qualifier
                ? string.Concat(SomeNotWatched, " ", qualifier)
                : SomeNotWatched;

        return Qualifier(summary) ?? AllWatched;
    }

    private static string? Qualifier(RequesterWatchSummary summary) =>
        summary.Unmatched > 0
            ? Unmatched
            : summary.RequestBeforeLookback > 0
                ? RequestBeforeLookback
                : summary.TooRecent > 0
                    ? TooRecent
                    : null;
}
