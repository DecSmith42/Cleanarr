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
    ///     Reads every item of Sonarr's download queue that belongs to one series, in one response, because separate
    ///     pages are separate snapshots and can skip an item. A response with fewer records than its total fails the
    ///     whole read.
    /// </summary>
    /// <exception cref="HttpRequestException">The request failed or timed out.</exception>
    /// <exception cref="InvalidDataException">
    ///     Sonarr returned an invalid or truncated response, or the queue holds more items than the client reads.
    /// </exception>
    Task<IReadOnlyList<SonarrQueueItem>> GetQueueForSeriesAsync(
        int seriesId,
        CancellationToken cancellationToken = default);

    Task DeleteSeriesAsync(int seriesId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Sends one <c>DELETE api/v3/episodefile/{id}</c>. Sonarr deletes the file, or moves it to its recycle bin. The
    ///     request is sent exactly once and never retried.
    /// </summary>
    /// <returns>
    ///     <see cref="SonarrEpisodeFileDeleteResult.Deleted" /> for a success status, and
    ///     <see cref="SonarrEpisodeFileDeleteResult.NotFound" /> for 404 only.
    /// </returns>
    /// <exception cref="HttpRequestException">
    ///     Sonarr answered with another unsuccessful status, which <see cref="HttpRequestException.StatusCode" />
    ///     carries; or no answer arrived (a transport failure or timeout), in which case it is null and the file may or
    ///     may not have been deleted. A timeout's inner exception is a <see cref="TimeoutException" />.
    /// </exception>
    Task<SonarrEpisodeFileDeleteResult> DeleteEpisodeFileAsync(
        int episodeFileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Sends one <c>PUT api/v3/episode/monitor</c> that sets the monitored flag of exactly the listed episodes. The
    ///     request is sent exactly once and never retried. The response must list exactly the requested episodes, each
    ///     with the requested flag.
    /// </summary>
    /// <exception cref="ArgumentException">The list is empty, or holds a duplicate or non-positive ID.</exception>
    /// <exception cref="HttpRequestException">
    ///     As for <see cref="DeleteEpisodeFileAsync" />: a status code means Sonarr answered with an error, and none
    ///     means no answer arrived.
    /// </exception>
    /// <exception cref="InvalidDataException">
    ///     The response was unreadable, or did not confirm the change for exactly the requested episodes.
    /// </exception>
    Task SetEpisodesMonitoredAsync(
        IReadOnlyList<int> episodeIds,
        bool monitored,
        CancellationToken cancellationToken = default);
}
