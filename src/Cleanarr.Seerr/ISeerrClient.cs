namespace Cleanarr.Seerr;

/// <summary>
///     The Seerr client. Every method reads, except <see cref="DeleteMediaRecordAsync" />, the only write: it removes
///     one media record (and, by Seerr's cascade, its requests), never media in Radarr or Sonarr.
/// </summary>
public interface ISeerrClient
{
    /// <summary>
    ///     <see langword="false" /> for <see cref="UnconfiguredSeerrClient" />, whose methods always throw
    ///     <see cref="SeerrNotConfiguredException" />.
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>
    ///     Reads the public server status, then the API key's permissions. A key that cannot view every request still
    ///     succeeds, with <see cref="SeerrServerStatus.CanViewAllRequests" /> set to <see langword="false" />, and so does
    ///     a key that cannot read users' Plex accounts, with <see cref="SeerrServerStatus.CanReadUserPlexAccounts" />
    ///     set to <see langword="false" />, or manage requests, with <see cref="SeerrServerStatus.CanManageRequests" />
    ///     set to <see langword="false" />.
    /// </summary>
    Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Reads request history, newest first. With <paramref name="since" /> <see langword="null" />, reads the full
    ///     history; otherwise reads pages until one crosses <paramref name="since" /> and returns only the requests made
    ///     at or after it. Fails with <see cref="InvalidDataException" /> rather than return an incomplete history.
    /// </summary>
    Task<SeerrRequestHistory> GetRequestHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Reads every Seerr user with its Plex account link, in ascending ID order. The API key's user must have
    ///     <c>ADMIN</c> or <c>MANAGE_USERS</c>, because without either Seerr silently leaves the link out; the read fails
    ///     with <see cref="InvalidDataException" /> before listing users otherwise. Fails with
    ///     <see cref="InvalidDataException" /> rather than return an incomplete list (one without the API key's own user
    ///     is incomplete, so an empty list fails too), or more than
    ///     <see cref="SeerrOptions.MaxUsers" /> users.
    /// </summary>
    Task<SeerrUserList> GetUsersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Sends exactly one <c>DELETE api/v1/media/{id}</c>, which removes Seerr's media record and, by Seerr's own
    ///     cascade, its requests, seasons, issues and watchlist entries. It never sends a path suffix: Seerr's
    ///     <c>media/{id}/file</c> route deletes the movie or series in Radarr or Sonarr, and Cleanarr never calls it. The
    ///     request is never retried, not even after a 429, and the client follows no redirect.
    /// </summary>
    /// <param name="mediaId">Seerr's media record ID, from <see cref="SeerrMediaRequest.MediaId" />. Must be positive.</param>
    /// <param name="cancellationToken">Callers that must not abandon a sent request pass <c>CancellationToken.None</c>.</param>
    /// <returns>
    ///     <see cref="SeerrMediaRecordDeleteResult.Deleted" /> for 204 (Seerr also answers 204 when the record is already
    ///     gone, and for a blocklisted record, which it keeps and only resets its service data), and
    ///     <see cref="SeerrMediaRecordDeleteResult.UnexpectedSuccess" /> for any other 2xx.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mediaId" /> is not positive; nothing is sent.</exception>
    /// <exception cref="HttpRequestException">
    ///     Seerr answered with an error status, which <see cref="HttpRequestException.StatusCode" /> carries (403 when the
    ///     key lacks <c>MANAGE_REQUESTS</c>); or no answer arrived (a transport failure or timeout), in which case it is
    ///     null and Seerr may or may not have applied the request. A timeout's inner exception is a
    ///     <see cref="TimeoutException" />.
    /// </exception>
    /// <exception cref="InvalidDataException">
    ///     The answer was a redirect (any 3xx), or came from another request than the one sent, so the outcome is
    ///     unknown.
    /// </exception>
    /// <exception cref="SeerrNotConfiguredException">Seerr is not configured; nothing is sent.</exception>
    Task<SeerrMediaRecordDeleteResult> DeleteMediaRecordAsync(int mediaId, CancellationToken cancellationToken = default);
}
