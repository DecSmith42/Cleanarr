namespace Cleanarr.Domain.Requests;

/// <summary>
///     Whether the Seerr requesters of one movie or one whole series have played it, as counts only (design 09 §4.6).
///     Each requester falls into exactly one bucket, so the buckets add up to <see cref="Requesters" />. It never
///     carries a Seerr user ID, Plex account ID, Tautulli user ID or name, and it is never persisted. A null summary on
///     an input means the data was unavailable, which is never the same as zero requesters.
/// </summary>
public sealed record RequesterWatchSummary
{
    /// <summary>The distinct requesters of the item's counted requests.</summary>
    public int Requesters { get; init; }

    /// <summary>Matched requesters with no play in the window, whose requests are inside the window and old enough.</summary>
    public int NotWatched { get; init; }

    /// <summary>Matched requesters with at least one play in the watch lookback window.</summary>
    public int Watched { get; init; }

    /// <summary>Matched requesters whose latest counted request is newer than the minimum request age.</summary>
    public int TooRecent { get; init; }

    /// <summary>Matched requesters whose earliest counted request is before the watch lookback window starts.</summary>
    public int RequestBeforeLookback { get; init; }

    /// <summary>Requesters that could not be matched to exactly one Tautulli user that keeps history.</summary>
    public int Unmatched { get; init; }

    /// <summary>Whether every count is nonnegative and the buckets add up to <see cref="Requesters" />.</summary>
    public bool IsConsistent =>
        Requesters >= 0 &&
        NotWatched >= 0 &&
        Watched >= 0 &&
        TooRecent >= 0 &&
        RequestBeforeLookback >= 0 &&
        Unmatched >= 0 &&
        (long)NotWatched + Watched + TooRecent + RequestBeforeLookback + Unmatched == Requesters;

    /// <summary>The summary of an item with no counted request.</summary>
    public static RequesterWatchSummary NotRequested { get; } = new();

    /// <summary>
    ///     The requester rules' normalised value: <see cref="NotWatched" /> over <see cref="Requesters" />, or 0 with no
    ///     requesters. Every other bucket counts in the denominator only, so it can lower the value but never raise it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The counts do not add up.</exception>
    public double NormalizedValue =>
        !IsConsistent
            ? throw new InvalidOperationException("Requester watch counts do not add up.")
            : Requesters == 0
                ? 0d
                : (double)NotWatched / Requesters;

    /// <summary>
    ///     Prints the type name only. The counts are never logged (design 09 §8.3), and printing a scoring input record
    ///     prints this summary.
    /// </summary>
    public override string ToString() => nameof(RequesterWatchSummary);
}
