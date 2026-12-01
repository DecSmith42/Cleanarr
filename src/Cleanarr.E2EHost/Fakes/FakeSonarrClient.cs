namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, read-only Sonarr library. All series, episodes, and files are synthetic.
/// </summary>
public sealed class FakeSonarrClient(
    SonarrSystemStatus status,
    Exception? statusException = null,
    TimeSpan delay = default
) : ISonarrClient
{
    private readonly HashSet<int> _deletedSeriesIds = [];

    public IReadOnlyList<SonarrSeries> Series { get; init; } = [];

    public IReadOnlyDictionary<int, IReadOnlyList<SonarrEpisode>> Episodes { get; init; } =
        new Dictionary<int, IReadOnlyList<SonarrEpisode>>();

    public IReadOnlyDictionary<int, IReadOnlyList<SonarrEpisodeFile>> EpisodeFiles { get; init; } =
        new Dictionary<int, IReadOnlyList<SonarrEpisodeFile>>();

    public IReadOnlySet<int> DeletedSeriesIds => _deletedSeriesIds;

    public Exception? InventoryException { get; init; }

    /// <summary>
    ///     When set, every series DELETE throws it after the request counts as sent, the way a timeout after Sonarr
    ///     received the request looks. Nothing is recorded as deleted. Tests set it while the host runs.
    /// </summary>
    public Exception? DeleteException { get; set; }

    public async Task<SonarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        if (delay > TimeSpan.Zero)
            await Task
                .Delay(delay, cancellationToken)
                .ConfigureAwait(false);

        if (statusException is not null)
            throw statusException;

        return status;
    }

    public async Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        if (InventoryException is not null)
            throw InventoryException;

        return Series
            .Where(series => !_deletedSeriesIds.Contains(series.Id))
            .ToArray();
    }

    public Task<SonarrMediaManagementSettings> GetMediaManagementSettingsAsync(
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Media-management settings are not used by this fake yet.");

    public Task<IReadOnlyList<SonarrQueueItem>> GetQueueForSeriesAsync(
        int seriesId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The download queue is not used by this fake yet.");

    public Task DeleteSeriesAsync(int seriesId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seriesId);

        if (DeleteException is { } exception)
            return Task.FromException(exception);

        _deletedSeriesIds.Add(seriesId);

        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<SonarrEpisode>> GetEpisodesAsync(
        int seriesId,
        CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        return Episodes.TryGetValue(seriesId, out var episodes)
            ? episodes
            : throw new InvalidOperationException($"No synthetic episodes configured for series {seriesId}.");
    }

    public async Task<IReadOnlyList<SonarrEpisodeFile>> GetEpisodeFilesAsync(
        int seriesId,
        CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        return EpisodeFiles.TryGetValue(seriesId, out var files)
            ? files
            : throw new InvalidOperationException($"No synthetic episode files configured for series {seriesId}.");
    }

    private Task WaitAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return delay > TimeSpan.Zero
            ? Task.Delay(delay, cancellationToken)
            : Task.CompletedTask;
    }
}
