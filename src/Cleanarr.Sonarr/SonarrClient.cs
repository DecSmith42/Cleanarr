using System.Globalization;
using System.Text.Json;

namespace Cleanarr.Sonarr;

public sealed class SonarrClient(HttpClient httpClient) : ISonarrClient
{
    internal const int QueuePageSize = 250;
    internal const int MaxQueueRecords = 10_000;

    public async Task<IReadOnlyList<SonarrSeries>> GetSeriesAsync(CancellationToken cancellationToken = default)
    {
        var series = await GetAsync<List<SonarrSeries>>("api/v3/series", cancellationToken)
            .ConfigureAwait(false);

        var ids = new HashSet<int>();

        foreach (var item in series)
            if (item is null ||
                item.Id <= 0 ||
                !ids.Add(item.Id) ||
                string.IsNullOrWhiteSpace(item.Title) ||
                string.IsNullOrWhiteSpace(item.Status) ||
                item.TvdbId < 0 ||
                item.TmdbId < 0 ||
                item.Year < 0 ||
                item.Tags is null ||
                item.Tags.Any(static tag => tag <= 0) ||
                item.Statistics is { EpisodeFileCount: < 0 }
                    or { EpisodeCount: < 0 }
                    or { TotalEpisodeCount: < 0 }
                    or { SizeOnDisk: < 0 })
                throw new InvalidDataException("Sonarr returned incomplete or inconsistent series inventory.");

        return series;
    }

    public async Task<IReadOnlyList<SonarrEpisode>> GetEpisodesAsync(
        int seriesId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seriesId);

        var episodes = await GetAsync<List<SonarrEpisode>>($"api/v3/episode?seriesId={seriesId}", cancellationToken)
            .ConfigureAwait(false);

        var ids = new HashSet<int>();

        foreach (var episode in episodes)
            if (episode is null ||
                episode.Id <= 0 ||
                !ids.Add(episode.Id) ||
                episode.SeriesId != seriesId ||
                episode.SeasonNumber < 0 ||
                episode.EpisodeNumber < 0 ||
                episode.EpisodeFileId < 0 ||
                episode is { HasFile: true, EpisodeFileId: null or 0 } ||
                episode is { HasFile: false, EpisodeFileId: > 0 })
                throw new InvalidDataException("Sonarr returned incomplete or inconsistent episode inventory.");

        return episodes;
    }

    public async Task<IReadOnlyList<SonarrEpisodeFile>> GetEpisodeFilesAsync(
        int seriesId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seriesId);

        var files = await GetAsync<List<SonarrEpisodeFile>>($"api/v3/episodefile?seriesId={seriesId}",
                cancellationToken)
            .ConfigureAwait(false);

        var distinctFiles = new Dictionary<int, SonarrEpisodeFile>();

        foreach (var file in files)
        {
            if (file is null ||
                file.Id <= 0 ||
                file.SeriesId != seriesId ||
                file.Size < 0 ||
                (distinctFiles.TryGetValue(file.Id, out var previous) && previous != file))
                throw new InvalidDataException("Sonarr returned incomplete or inconsistent episode-file inventory.");

            distinctFiles.TryAdd(file.Id, file);
        }

        return distinctFiles.Values.ToArray();
    }

    public async Task<SonarrMediaManagementSettings> GetMediaManagementSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        var config = await GetAsync<SonarrMediaManagementConfigResponse>("api/v3/config/mediamanagement",
                cancellationToken)
            .ConfigureAwait(false);

        // Sonarr deletes permanently when the recycle bin is null, empty, or whitespace. Reduce the path to that test
        // here so it never leaves the client.
        return new(config.AutoUnmonitorPreviouslyDownloadedEpisodes, !string.IsNullOrWhiteSpace(config.RecycleBin));
    }

    public async Task<IReadOnlyList<SonarrQueueItem>> GetQueueForSeriesAsync(
        int seriesId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seriesId);

        var seriesIdText = seriesId.ToString(CultureInfo.InvariantCulture);
        var seen = new HashSet<int>();
        var items = new List<SonarrQueueItem>();
        int? totalRecords = null;
        var page = 1;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Sort by a key that does not change while downloads progress, so pages stay stable. Sonarr versions without
            // the seriesIds filter return the whole queue, which the series check below narrows.
            var path = string.Concat("api/v3/queue?page=",
                page.ToString(CultureInfo.InvariantCulture),
                "&pageSize=",
                QueuePageSize.ToString(CultureInfo.InvariantCulture),
                "&sortKey=added&sortDirection=ascending&includeUnknownSeriesItems=false",
                "&includeSeries=false&includeEpisode=false&seriesIds=",
                seriesIdText);

            var response = await GetAsync<SonarrQueuePage>(path, cancellationToken)
                .ConfigureAwait(false);

            if (response.Records is null ||
                response.Page != page ||
                response.TotalRecords < 0 ||
                response.TotalRecords > MaxQueueRecords ||
                response.Records.Count > QueuePageSize ||
                (totalRecords.HasValue && totalRecords != response.TotalRecords))
                throw new InvalidDataException("Sonarr returned an incomplete or changing download queue.");

            totalRecords = response.TotalRecords;

            foreach (var record in response.Records)
            {
                if (record is null ||
                    !seen.Add(record.Id) ||
                    record.SeriesId is not > 0 ||
                    record.EpisodeId <= 0 ||
                    record.SeasonNumber < 0)
                    throw new InvalidDataException("Sonarr returned an invalid or changing download queue item.");

                if (record.SeriesId == seriesId)
                    items.Add(new(record.Id, seriesId, record.EpisodeId, record.SeasonNumber));
            }

            if (seen.Count >= totalRecords)
                break;

            if (response.Records.Count == 0)
                throw new InvalidDataException("Sonarr download queue was truncated.");

            page = checked(page + 1);
        }

        if (seen.Count != totalRecords)
            throw new InvalidDataException("Sonarr download queue was truncated or changed during paging.");

        return items;
    }

    public async Task DeleteSeriesAsync(int seriesId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seriesId);

        try
        {
            using var response = await httpClient
                .DeleteAsync($"api/v3/series/{seriesId}?deleteFiles=true&addImportListExclusion=false",
                    cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Sonarr returned HTTP status {(int)response.StatusCode}.",
                    null,
                    response.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException("The Sonarr request failed.", null, exception.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The Sonarr request was canceled.", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new HttpRequestException("The Sonarr request timed out.");
        }
    }

    public async Task<SonarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync("api/v3/system/status",
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        response.EnsureSuccessStatusCode();

        var status = await response.Content.ReadFromJsonAsync<SonarrSystemStatus>(cancellationToken);

        if (status is null || string.IsNullOrWhiteSpace(status.AppName) || string.IsNullOrWhiteSpace(status.Version))
            throw new InvalidDataException("The Sonarr system status response is missing required data.");

        return status;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient
                .GetAsync(path, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"Sonarr returned HTTP status {(int)response.StatusCode}.",
                    null,
                    response.StatusCode);

            return await response
                       .Content
                       .ReadFromJsonAsync<T>(cancellationToken)
                       .ConfigureAwait(false) ??
                   throw new InvalidDataException("Sonarr returned an empty response.");
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException("The Sonarr request failed.", null, exception.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The Sonarr request was canceled.", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new HttpRequestException("The Sonarr request timed out.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Sonarr returned an invalid response.");
        }
        catch (IOException)
        {
            throw new InvalidDataException("Sonarr returned an incomplete response.");
        }
    }
}
