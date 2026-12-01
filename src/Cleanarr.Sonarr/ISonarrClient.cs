namespace Cleanarr.Sonarr;

public interface ISonarrClient
{
    Task<SonarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SonarrEpisode>> GetEpisodesAsync(int seriesId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SonarrEpisodeFile>> GetEpisodeFilesAsync(
        int seriesId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Reads the media-management settings that change what a file deletion does. The recycle-bin path is reduced to
    ///     a flag inside the client and never returned.
    /// </summary>
    /// <exception cref="HttpRequestException">The request failed or timed out.</exception>
    /// <exception cref="InvalidDataException">Sonarr returned an invalid or incomplete response.</exception>
    Task<SonarrMediaManagementSettings> GetMediaManagementSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Reads every item of Sonarr's download queue that belongs to one series, following every page. Any sign that
    ///     the queue changed or was cut short while paging fails the whole read.
    /// </summary>
    /// <exception cref="HttpRequestException">The request failed or timed out.</exception>
    /// <exception cref="InvalidDataException">
    ///     Sonarr returned an invalid response, the queue changed during paging, or it holds more items than the client
    ///     reads.
    /// </exception>
    Task<IReadOnlyList<SonarrQueueItem>> GetQueueForSeriesAsync(
        int seriesId,
        CancellationToken cancellationToken = default);

    Task DeleteSeriesAsync(int seriesId, CancellationToken cancellationToken = default);
}
