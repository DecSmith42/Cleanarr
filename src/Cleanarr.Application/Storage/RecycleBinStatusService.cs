using Cleanarr.Sonarr;

namespace Cleanarr.Application.Storage;

/// <summary>Whether a manager's recycle bin is set, as one read of its media-management settings found it.</summary>
public enum RecycleBinState
{
    /// <summary>No recycle bin is set, so the manager deletes files permanently.</summary>
    NotConfigured = 1,

    /// <summary>A recycle bin is set, so the manager moves deleted files there.</summary>
    Configured = 2,

    /// <summary>The settings could not be read, so whether files go to a recycle bin is unknown.</summary>
    Unknown = 3,
}

/// <summary>
///     Reads whether Radarr's and Sonarr's recycle bins are set, for the warnings on the ranking pages and
///     <c>/storage</c>. It reads live on every call, caches and persists nothing, and only informs: no selection,
///     deletion or automation decision reads it. A failed read is <see cref="RecycleBinState.Unknown" />, never
///     <see cref="RecycleBinState.NotConfigured" />. The path is reduced to a flag inside each client and never reaches
///     this service.
/// </summary>
public interface IRecycleBinStatusService
{
    /// <summary>Reads Radarr's setting. Throws only when <paramref name="cancellationToken" /> is canceled.</summary>
    Task<RecycleBinState> GetRadarrAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads Sonarr's setting. Throws only when <paramref name="cancellationToken" /> is canceled.</summary>
    Task<RecycleBinState> GetSonarrAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class RecycleBinStatusService(
    IRadarrClient radarrClient,
    ISonarrClient sonarrClient,
    ILogger<RecycleBinStatusService> logger
) : IRecycleBinStatusService
{
    /// <summary>
    ///     How long one read may take, body included, before it is Unknown. The clients' reads can rely on the caller's
    ///     token alone once the headers arrive, and a page's token lasts until the page closes.
    /// </summary>
    internal TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public Task<RecycleBinState> GetRadarrAsync(CancellationToken cancellationToken = default) =>
        ReadAsync("Radarr",
            async token => (await radarrClient
                    .GetMediaManagementSettingsAsync(token)
                    .ConfigureAwait(false))
                .RecycleBinConfigured,
            cancellationToken);

    public Task<RecycleBinState> GetSonarrAsync(CancellationToken cancellationToken = default) =>
        ReadAsync("Sonarr",
            async token => (await sonarrClient
                    .GetMediaManagementSettingsAsync(token)
                    .ConfigureAwait(false))
                .RecycleBinConfigured,
            cancellationToken);

    private async Task<RecycleBinState> ReadAsync(
        string manager,
        Func<CancellationToken, Task<bool>> read,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReadTimeout);

        try
        {
            return await read(timeout.Token)
                .ConfigureAwait(false)
                ? RecycleBinState.Configured
                : RecycleBinState.NotConfigured;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // The exception type only: a message could carry an address.
            logger.LogWarning("Could not read the {Manager} recycle-bin setting ({ExceptionType}).",
                manager,
                exception.GetType().Name);

            return RecycleBinState.Unknown;
        }
    }
}

/// <summary>The fixed texts of the recycle-bin warnings. They name the manager only, never a path.</summary>
public static class RecycleBinText
{
    /// <summary>
    ///     The warning for <paramref name="state" />, or null when there is nothing to say (no recycle bin is set).
    /// </summary>
    public static string? Warning(string manager, RecycleBinState state) =>
        state switch
        {
            RecycleBinState.Configured =>
                $"{manager} has a recycle bin configured, so deleting here moves files to the recycle bin. If it is " +
                "on the same volume, the space may not be freed until the recycle bin is emptied. The storage " +
                "preview does not account for this.",
            RecycleBinState.Unknown =>
                $"Cleanarr could not read {manager}'s recycle-bin setting, so whether deleting here moves files to a " +
                "recycle bin is unknown. If it does, the space may not be freed until the recycle bin is emptied.",
            _ => null,
        };
}
