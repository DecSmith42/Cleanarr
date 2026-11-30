namespace Cleanarr.Application.Requests;

/// <summary>
///     The application's read of Seerr request history. Seerr is optional: when it is not configured,
///     <see cref="IsConfigured" /> is <see langword="false" /> and every read throws, so a caller that needs the data
///     must treat it as unavailable, never as zero requests.
/// </summary>
public interface ISeerrRequestHistoryProvider
{
    /// <summary>Whether the host configured Seerr.</summary>
    bool IsConfigured { get; }

    /// <summary>
    ///     Reads the complete request history (<paramref name="since" /> null) or the complete part at or after
    ///     <paramref name="since" />. Throws rather than return an incomplete history.
    /// </summary>
    Task<SeerrRequestHistory> GetHistoryAsync(DateTimeOffset? since, CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="ISeerrRequestHistoryProvider" />: a pass-through to <see cref="ISeerrClient" />.</summary>
public sealed class SeerrRequestHistoryProvider(ISeerrClient client) : ISeerrRequestHistoryProvider
{
    public bool IsConfigured => client.IsConfigured;

    public Task<SeerrRequestHistory> GetHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default) =>
        client.GetRequestHistoryAsync(since, cancellationToken);
}
