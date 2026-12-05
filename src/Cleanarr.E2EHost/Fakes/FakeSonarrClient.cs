using System.Net;

namespace Cleanarr.E2EHost.Fakes;

/// <summary>A fault <see cref="FakeSonarrClient" /> injects into one episode-file DELETE.</summary>
public enum FakeSonarrFileFault
{
    /// <summary>Sonarr answers 500: the file is not deleted, and the error carries the status.</summary>
    Fail,

    /// <summary>No answer arrives: the file is not deleted, and the error carries no status, like a timeout.</summary>
    TimeOut,

    /// <summary>Sonarr answers 404 without deleting the file, the way a broken proxy path answers.</summary>
    NotFound,
}

/// <summary>
///     A deterministic Sonarr library. All series, episodes, and files are synthetic. It records whole-series and
///     episode-file deletes and monitoring changes, serves a download queue and media-management settings, and can
///     inject faults into file deletes and monitoring changes. Writes are thread safe.
/// </summary>
public sealed class FakeSonarrClient(
    SonarrSystemStatus status,
    Exception? statusException = null,
    TimeSpan delay = default
) : ISonarrClient
{
    private readonly HashSet<int> _deletedFileIds = [];
    private readonly HashSet<int> _deletedSeriesIds = [];
    private readonly Lock _gate = new();
    private readonly Dictionary<int, bool> _monitored = [];
    private int _fileDeleteRequests;
    private int _monitorRequests;

    public IReadOnlyList<SonarrSeries> Series { get; init; } = [];

    public IReadOnlyDictionary<int, IReadOnlyList<SonarrEpisode>> Episodes { get; init; } =
        new Dictionary<int, IReadOnlyList<SonarrEpisode>>();

    public IReadOnlyDictionary<int, IReadOnlyList<SonarrEpisodeFile>> EpisodeFiles { get; init; } =
        new Dictionary<int, IReadOnlyList<SonarrEpisodeFile>>();

    public IReadOnlySet<int> DeletedSeriesIds => _deletedSeriesIds;

    /// <summary>The download queue per series. A series with no entry has an empty queue.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<SonarrQueueItem>> Queue { get; init; } =
        new Dictionary<int, IReadOnlyList<SonarrQueueItem>>();

    /// <summary>When set, every queue read throws it.</summary>
    public Exception? QueueException { get; set; }

    /// <summary>The media-management settings. Tests may change them while the host runs.</summary>
    public SonarrMediaManagementSettings MediaManagementSettings { get; set; } = new(false, true);

    /// <summary>When set, every media-management settings read throws it.</summary>
    public Exception? MediaManagementException { get; set; }

    /// <summary>
    ///     Faults by the 1-based number of the episode-file DELETE they apply to, counted across the host's lifetime:
    ///     key 2 faults the second DELETE sent. Tests may set it while the host runs.
    /// </summary>
    public IReadOnlyDictionary<int, FakeSonarrFileFault> FileDeleteFaults { get; set; } =
        new Dictionary<int, FakeSonarrFileFault>();

    /// <summary>
    ///     When set, every monitoring change throws it after the request counts as sent, and nothing changes.
    /// </summary>
    public Exception? MonitorException { get; set; }

    /// <summary>The episode files deleted so far.</summary>
    public IReadOnlySet<int> DeletedEpisodeFileIds
    {
        get
        {
            lock (_gate)
                return _deletedFileIds.ToHashSet();
        }
    }

    /// <summary>Every episode-file DELETE sent, including faulted ones.</summary>
    public int EpisodeFileDeleteRequests
    {
        get
        {
            lock (_gate)
                return _fileDeleteRequests;
        }
    }

    /// <summary>Every monitoring change sent, including faulted ones.</summary>
    public int MonitorRequests
    {
        get
        {
            lock (_gate)
                return _monitorRequests;
        }
    }

    /// <summary>The monitored flag each changed episode now has.</summary>
    public IReadOnlyDictionary<int, bool> MonitoredOverrides
    {
        get
        {
            lock (_gate)
                return new Dictionary<int, bool>(_monitored);
        }
    }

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

        lock (_gate)
            return Series
                .Where(series => !_deletedSeriesIds.Contains(series.Id))
                .Select(WithCurrentStatistics)
                .ToArray();
    }

    /// <summary>
    ///     Sonarr's summary counts follow deleted episode files, so a series whose files were deleted reports smaller
    ///     statistics afterwards, as Sonarr does. Call under the gate.
    /// </summary>
    private SonarrSeries WithCurrentStatistics(SonarrSeries series)
    {
        if (_deletedFileIds.Count == 0 ||
            series.Statistics is not { } statistics ||
            !EpisodeFiles.TryGetValue(series.Id, out var files))
            return series;

        var deleted = files
            .Where(file => _deletedFileIds.Contains(file.Id))
            .ToArray();

        if (deleted.Length == 0)
            return series;

        return new()
        {
            Id = series.Id,
            TvdbId = series.TvdbId,
            TmdbId = series.TmdbId,
            ImdbId = series.ImdbId,
            Title = series.Title,
            Year = series.Year,
            Status = series.Status,
            Monitored = series.Monitored,
            SeriesType = series.SeriesType,
            Added = series.Added,
            Path = series.Path,
            Tags = series.Tags,
            Statistics = new()
            {
                EpisodeCount = statistics.EpisodeCount,
                TotalEpisodeCount = statistics.TotalEpisodeCount,
                EpisodeFileCount = statistics.EpisodeFileCount - deleted.Length,
                SizeOnDisk = statistics.SizeOnDisk - deleted.Sum(file => file.Size),
            },
        };
    }

    public async Task<SonarrMediaManagementSettings> GetMediaManagementSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        return MediaManagementException is { } exception
            ? throw exception
            : MediaManagementSettings;
    }

    public async Task<IReadOnlyList<SonarrQueueItem>> GetQueueForSeriesAsync(
        int seriesId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seriesId);

        await WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        if (QueueException is { } exception)
            throw exception;

        return Queue.TryGetValue(seriesId, out var items)
            ? items
            : [];
    }

    public Task<SonarrEpisodeFileDeleteResult> DeleteEpisodeFileAsync(
        int episodeFileId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeFileId);

        lock (_gate)
        {
            var number = ++_fileDeleteRequests;

            if (FileDeleteFaults.TryGetValue(number, out var fault))
                return fault switch
                {
                    FakeSonarrFileFault.Fail => Task.FromException<SonarrEpisodeFileDeleteResult>(
                        new HttpRequestException("The Sonarr request failed.",
                            null,
                            HttpStatusCode.InternalServerError)),
                    FakeSonarrFileFault.TimeOut => Task.FromException<SonarrEpisodeFileDeleteResult>(
                        new HttpRequestException("The Sonarr request timed out.", new TimeoutException())),
                    _ => Task.FromResult(SonarrEpisodeFileDeleteResult.NotFound),
                };

            // A file Sonarr no longer has, or never had, is a 404.
            var exists = !_deletedFileIds.Contains(episodeFileId) &&
                         EpisodeFiles.Values.Any(files => files.Any(file => file.Id == episodeFileId));

            if (!exists)
                return Task.FromResult(SonarrEpisodeFileDeleteResult.NotFound);

            _deletedFileIds.Add(episodeFileId);

            return Task.FromResult(SonarrEpisodeFileDeleteResult.Deleted);
        }
    }

    public Task SetEpisodesMonitoredAsync(
        IReadOnlyList<int> episodeIds,
        bool monitored,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(episodeIds);

        if (episodeIds.Count == 0 || episodeIds.Any(id => id <= 0) || episodeIds.Distinct().Count() != episodeIds.Count)
            throw new ArgumentException("Episode IDs must be positive and distinct.", nameof(episodeIds));

        lock (_gate)
        {
            _monitorRequests++;

            if (MonitorException is { } exception)
                return Task.FromException(exception);

            var known = Episodes
                .Values
                .SelectMany(episodes => episodes)
                .Select(episode => episode.Id)
                .ToHashSet();

            // Sonarr would leave an unknown episode out of its response, which the real client rejects.
            if (!episodeIds.All(known.Contains))
                return Task.FromException(new InvalidDataException("Sonarr did not confirm the monitoring change."));

            foreach (var id in episodeIds)
                _monitored[id] = monitored;
        }

        return Task.CompletedTask;
    }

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

        if (!Episodes.TryGetValue(seriesId, out var episodes))
            throw new InvalidOperationException($"No synthetic episodes configured for series {seriesId}.");

        lock (_gate)
        {
            if (_deletedFileIds.Count == 0 && _monitored.Count == 0)
                return episodes;

            // Deleted files and monitoring changes show in later reads, as they would in Sonarr.
            return episodes
                .Select(episode =>
                {
                    var fileDeleted = episode.EpisodeFileId is { } fileId && _deletedFileIds.Contains(fileId);

                    return new SonarrEpisode
                    {
                        Id = episode.Id,
                        SeriesId = episode.SeriesId,
                        SeasonNumber = episode.SeasonNumber,
                        EpisodeNumber = episode.EpisodeNumber,
                        AirDateUtc = episode.AirDateUtc,
                        EpisodeFileId = fileDeleted
                            ? 0
                            : episode.EpisodeFileId,
                        HasFile = fileDeleted
                            ? false
                            : episode.HasFile,
                        Monitored = _monitored.TryGetValue(episode.Id, out var flag)
                            ? flag
                            : episode.Monitored,
                    };
                })
                .ToArray();
        }
    }

    public async Task<IReadOnlyList<SonarrEpisodeFile>> GetEpisodeFilesAsync(
        int seriesId,
        CancellationToken cancellationToken = default)
    {
        await WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!EpisodeFiles.TryGetValue(seriesId, out var files))
            throw new InvalidOperationException($"No synthetic episode files configured for series {seriesId}.");

        lock (_gate)
            return _deletedFileIds.Count == 0
                ? files
                : files
                    .Where(file => !_deletedFileIds.Contains(file.Id))
                    .ToArray();
    }

    private Task WaitAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return delay > TimeSpan.Zero
            ? Task.Delay(delay, cancellationToken)
            : Task.CompletedTask;
    }
}
