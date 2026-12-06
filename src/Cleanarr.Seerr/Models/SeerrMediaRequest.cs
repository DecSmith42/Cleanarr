namespace Cleanarr.Seerr.Models;

/// <summary>
///     One Seerr request. Only the fields that correlation and the request window need are read strictly; the
///     requester is optional detail.
/// </summary>
/// <param name="RequestId">Seerr's request ID, always positive.</param>
/// <param name="Kind">Whether the request is for a movie or a series.</param>
/// <param name="TmdbId">A TMDb movie ID for a movie request, or a TMDb TV ID for a TV request.</param>
/// <param name="TvdbId">The TVDb ID of a TV request, when Seerr has a positive one. Always null for a movie.</param>
/// <param name="State">The request status.</param>
/// <param name="Is4k">Whether this is a 4K request.</param>
/// <param name="IsAutoRequest">Whether Seerr made the request automatically, for example from a watchlist.</param>
/// <param name="RequestedUtc">When the request was created, in UTC.</param>
/// <param name="RequesterId">
///     The requesting Seerr user's ID, or null when Seerr did not supply a positive one. It is user activity data: never
///     log it or put it in a message.
/// </param>
/// <param name="RequesterDisplayName">
///     The requester's display name, or null when it is blank or looks like an email address (contains <c>@</c>),
///     because Seerr falls back to the email address.
/// </param>
public sealed record SeerrMediaRequest(
    int RequestId,
    SeerrMediaKind Kind,
    int TmdbId,
    int? TvdbId,
    SeerrRequestState State,
    bool Is4k,
    bool IsAutoRequest,
    DateTimeOffset RequestedUtc,
    int? RequesterId,
    string? RequesterDisplayName
)
{
    /// <summary>
    ///     Seerr's ID for the media record the request belongs to, or null when Seerr did not supply a positive one. It is
    ///     Seerr's internal row ID, not user data. Clearing a Seerr record after a deletion (design 09) deletes the record
    ///     by this ID, so a request without it can never name the record to clear.
    /// </summary>
    public int? MediaId { get; init; }

    /// <summary>
    ///     The 4K status of the request's media record, or null when Seerr did not send it or sent a value this version
    ///     does not know. Null is never read as <see cref="SeerrMediaStatus.Unknown" />.
    /// </summary>
    public SeerrMediaStatus? MediaStatus4k { get; init; }
}
