namespace Cleanarr.Seerr;

/// <summary>
///     The fallback <see cref="ISeerrClient" /> when the host has no <c>Seerr</c> configuration. It fails closed: every
///     call throws <see cref="SeerrNotConfiguredException" />.
/// </summary>
public sealed class UnconfiguredSeerrClient : ISeerrClient
{
    public bool IsConfigured => false;

    public Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<SeerrServerStatus>(new SeerrNotConfiguredException());

    public Task<SeerrRequestHistory> GetRequestHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default) =>
        Task.FromException<SeerrRequestHistory>(new SeerrNotConfiguredException());

    public Task<SeerrUserList> GetUsersAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<SeerrUserList>(new SeerrNotConfiguredException());

    public Task<SeerrMediaRecordDeleteResult> DeleteMediaRecordAsync(
        int mediaId,
        CancellationToken cancellationToken = default) =>
        Task.FromException<SeerrMediaRecordDeleteResult>(new SeerrNotConfiguredException());
}
