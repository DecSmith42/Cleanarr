namespace Cleanarr.Seerr.Models;

/// <summary>
///     A complete Seerr request history, or the complete part of it at or after <see cref="CoversSinceUtc" />.
/// </summary>
/// <param name="Requests">The requests, newest first, deduplicated by request ID.</param>
/// <param name="RetrievedUtc">When the fetch started.</param>
/// <param name="CoversSinceUtc">
///     The earliest request time the history is complete from, or null when it is the full history.
/// </param>
public sealed record SeerrRequestHistory(
    IReadOnlyList<SeerrMediaRequest> Requests,
    DateTimeOffset RetrievedUtc,
    DateTimeOffset? CoversSinceUtc
);
