using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Cleanarr.Sonarr;

public sealed class SonarrClient(HttpClient httpClient) : ISonarrClient
{
    internal const int MaxQueueRecords = 10_000;

    private const string MonitorPath = "api/v3/episode/monitor";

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

        // Read the whole queue in one response. Separate pages are separate snapshots: an item removed from an earlier
        // page shifts a later page, so a still-queued item can be skipped while the total and the IDs stay consistent.
        // Sonarr versions without the seriesIds filter return the whole queue, which the series check below narrows.
        var path = string.Concat("api/v3/queue?page=1&pageSize=",
            MaxQueueRecords.ToString(CultureInfo.InvariantCulture),
            "&sortKey=added&sortDirection=ascending&includeUnknownSeriesItems=false",
            "&includeSeries=false&includeEpisode=false&seriesIds=",
            seriesId.ToString(CultureInfo.InvariantCulture));

        var response = await GetAsync<SonarrQueuePage>(path, cancellationToken)
            .ConfigureAwait(false);

        // A server that caps the page size, or a queue larger than the client reads, fails as truncated.
        if (response.Records is null ||
            response.Page != 1 ||
            response.TotalRecords < 0 ||
            response.TotalRecords > MaxQueueRecords ||
            response.Records.Count != response.TotalRecords)
            throw new InvalidDataException("Sonarr returned an incomplete or truncated download queue.");

        var seen = new HashSet<int>();
        var items = new List<SonarrQueueItem>();

        foreach (var record in response.Records)
        {
            if (record is null ||
                !seen.Add(record.Id) ||
                record.SeriesId is not > 0 ||
                record.EpisodeId <= 0 ||
                record.SeasonNumber < 0)
                throw new InvalidDataException("Sonarr returned an invalid download queue item.");

            if (record.SeriesId == seriesId)
                items.Add(new(record.Id, seriesId, record.EpisodeId, record.SeasonNumber));
        }

        return items;
    }

    public async Task DeleteSeriesAsync(int seriesId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seriesId);

        var path = $"api/v3/series/{seriesId}?deleteFiles=true&addImportListExclusion=false";

        try
        {
            using var response = await httpClient
                .DeleteAsync(path, cancellationToken)
                .ConfigureAwait(false);

            ThrowIfRedirected(response, HttpMethod.Delete, path);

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

    public async Task<SonarrEpisodeFileDeleteResult> DeleteEpisodeFileAsync(
        int episodeFileId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeFileId);

        var path = $"api/v3/episodefile/{episodeFileId.ToString(CultureInfo.InvariantCulture)}";

        // One request, never retried: the typed client has no retry handler, and nothing here loops.
        return await SendWriteAsync(async token =>
                {
                    using var response = await httpClient
                        .DeleteAsync(path, token)
                        .ConfigureAwait(false);

                    // Before the 404 check: a redirect that ends on a 404 page says nothing about the file.
                    ThrowIfRedirected(response, HttpMethod.Delete, path);

                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return SonarrEpisodeFileDeleteResult.NotFound;

                    ThrowIfUnsuccessful(response);

                    return SonarrEpisodeFileDeleteResult.Deleted;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetEpisodesMonitoredAsync(
        IReadOnlyList<int> episodeIds,
        bool monitored,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(episodeIds);

        var requested = new HashSet<int>();

        foreach (var id in episodeIds)
            if (id <= 0 || !requested.Add(id))
                throw new ArgumentException("Episode IDs must be positive and distinct.", nameof(episodeIds));

        if (requested.Count == 0)
            throw new ArgumentException("At least one episode ID is required.", nameof(episodeIds));

        var body = new SonarrEpisodesMonitoredRequest
        {
            EpisodeIds = episodeIds.ToArray(),
            Monitored = monitored,
        };

        var episodes = await SendWriteAsync(async token =>
                {
                    using var response = await httpClient
                        .PutAsJsonAsync(MonitorPath, body, token)
                        .ConfigureAwait(false);

                    ThrowIfRedirected(response, HttpMethod.Put, MonitorPath);
                    ThrowIfUnsuccessful(response);

                    return await response
                        .Content
                        .ReadFromJsonAsync<List<SonarrMonitoredEpisode?>>(token)
                        .ConfigureAwait(false);
                },
                cancellationToken)
            .ConfigureAwait(false);

        // The response must confirm the change for exactly the requested episodes: none missing, none extra, none
        // repeated, and each with the requested flag.
        if (episodes is null || episodes.Count != requested.Count)
            throw new InvalidDataException("Sonarr did not confirm the monitoring change.");

        var confirmed = new HashSet<int>();

        foreach (var episode in episodes)
            if (episode is null ||
                !requested.Contains(episode.Id) ||
                !confirmed.Add(episode.Id) ||
                episode.Monitored != monitored)
                throw new InvalidDataException("Sonarr did not confirm the monitoring change.");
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

    /// <summary>
    ///     Fails a write whose answer is a redirect, or came from another request than the one this client sent. The
    ///     registered handler never follows redirects, so a 3xx arrives here; it says nothing about what Sonarr did, so it
    ///     reads as unreadable, never success, not found or a plain error. The final-request check guards a handler that
    ///     does follow them, where a 303 turns a DELETE into a GET of a login page that answers 200 and a 307 or 308 sends
    ///     the write again to another address. The message names neither the address nor the <c>Location</c> header.
    /// </summary>
    private void ThrowIfRedirected(HttpResponseMessage response, HttpMethod method, string path)
    {
        if ((int)response.StatusCode is >= 300 and <= 399)
            throw new InvalidDataException("Sonarr redirected the request, so its outcome is unknown.");

        // A handler that follows redirects attaches the final request; with none attached, nothing was redirected.
        if (response.RequestMessage is not { } request)
            return;

        var expected = httpClient.BaseAddress is { } baseAddress
            ? new Uri(baseAddress, path)
            : new Uri(path, UriKind.RelativeOrAbsolute);

        if (request.Method != method || request.RequestUri != expected)
            throw new InvalidDataException("Sonarr redirected the request, so its outcome is unknown.");
    }

    private static void ThrowIfUnsuccessful(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Sonarr returned HTTP status {(int)response.StatusCode}.",
                null,
                response.StatusCode);
    }

    /// <summary>
    ///     Sends one write request and translates its failures without exposing the URI or response text. An
    ///     unsuccessful status keeps its <see cref="HttpRequestException.StatusCode" />; a transport failure or timeout
    ///     has none, because Sonarr may or may not have applied the request. A timeout also carries a
    ///     <see cref="TimeoutException" /> with no message as its inner exception, so a caller can record it as one.
    /// </summary>
    private static async Task<T> SendWriteAsync<T>(
        Func<CancellationToken, Task<T>> send,
        CancellationToken cancellationToken)
    {
        try
        {
            return await send(cancellationToken)
                .ConfigureAwait(false);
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
            throw new HttpRequestException("The Sonarr request timed out.", new TimeoutException());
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
