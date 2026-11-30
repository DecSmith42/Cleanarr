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
    ///     succeeds, with <see cref="SeerrServerStatus.CanViewAllRequests" /> set to <see langword="false" />.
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
}
