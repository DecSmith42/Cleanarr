namespace Cleanarr.Seerr;

/// <summary>
///     A read-only Seerr client. There are no write methods: Cleanarr never changes Seerr.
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
}
