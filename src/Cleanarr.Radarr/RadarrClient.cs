using System.Text.Json;

namespace Cleanarr.Radarr;

public sealed class RadarrClient(HttpClient httpClient) : IRadarrClient
{
    public async Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient
            .GetAsync("api/v3/system/status", HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Radarr system status request failed with HTTP status {(int)response.StatusCode} " +
                $"({response.StatusCode}).",
                null,
                response.StatusCode);

        var status = await response
            .Content
            .ReadFromJsonAsync<RadarrSystemStatus>(cancellationToken)
            .ConfigureAwait(false);

        if (status is null)
            throw new InvalidDataException("Radarr returned an empty system status response.");

        if (string.IsNullOrWhiteSpace(status.AppName) || string.IsNullOrWhiteSpace(status.Version))
            throw new InvalidDataException("Radarr returned an incomplete system status response.");

        return status;
    }

    public async Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient
            .GetAsync("api/v3/movie", HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Radarr movies request failed with HTTP status {(int)response.StatusCode} " +
                $"({response.StatusCode}).",
                null,
                response.StatusCode);

        var movies = await response
            .Content
            .ReadFromJsonAsync<RadarrMovie[]>(cancellationToken)
            .ConfigureAwait(false);

        return movies ?? throw new InvalidDataException("Radarr returned an empty movies response.");
    }

    public async Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient
            .GetAsync("api/v3/importlist/movie", HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Radarr import-list movies request failed with HTTP status {(int)response.StatusCode} " +
                $"({response.StatusCode}).",
                null,
                response.StatusCode);

        var movies = await response
            .Content
            .ReadFromJsonAsync<RadarrImportListMovie[]>(cancellationToken)
            .ConfigureAwait(false);

        return movies ?? throw new InvalidDataException("Radarr returned an empty import-list movies response.");
    }

    public async Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        RadarrMediaManagementConfigResponse? config;

        try
        {
            // ResponseContentRead, so the client timeout covers the body as well as the headers: a Radarr that sends
            // headers and then stalls times out instead of holding the read open. The answer is small.
            using var response = await httpClient
                .GetAsync("api/v3/config/mediamanagement", HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Radarr media-management settings request failed with HTTP status {(int)response.StatusCode} " +
                    $"({response.StatusCode}).",
                    null,
                    response.StatusCode);

            config = await response
                .Content
                .ReadFromJsonAsync<RadarrMediaManagementConfigResponse>(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            // Rethrown with fixed text, so no transport message can carry the address.
            throw new HttpRequestException("The Radarr media-management settings request failed.",
                null,
                exception.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new HttpRequestException("The Radarr media-management settings request timed out.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            // NotSupportedException: the answer is not JSON (no or another content type), such as an HTML page.
            throw new InvalidDataException("Radarr returned an invalid media-management settings response.");
        }
        catch (IOException)
        {
            throw new InvalidDataException("Radarr returned an incomplete media-management settings response.");
        }

        if (config is null)
            throw new InvalidDataException("Radarr returned an empty media-management settings response.");

        // Radarr deletes permanently when the recycle bin is null, empty, or whitespace. Reduce the path to that test
        // here so it never leaves the client.
        return new(!string.IsNullOrWhiteSpace(config.RecycleBin));
    }

    public async Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default)
    {
        if (movieId <= 0)
            throw new ArgumentOutOfRangeException(nameof(movieId), movieId, "Radarr movie ID must be positive.");

        var path = $"api/v3/movie/{movieId}?deleteFiles=true&addImportExclusion=false";

        using var response = await httpClient
            .DeleteAsync(path, cancellationToken)
            .ConfigureAwait(false);

        ThrowIfRedirected(response, path);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Radarr movie deletion failed with HTTP status {(int)response.StatusCode} ({response.StatusCode}).",
                null,
                response.StatusCode);
    }

    /// <summary>
    ///     Fails a DELETE whose answer is a redirect, or came from another request than the one sent. The registered
    ///     handler never follows redirects, so a 3xx arrives here; it says nothing about what Radarr did, so the outcome
    ///     is unknown and never success or a plain error. The final-request check guards a handler that does follow
    ///     them, where a 303 turns the DELETE into a GET of a login page that answers 200. The message names neither
    ///     the address nor the <c>Location</c> header.
    /// </summary>
    private void ThrowIfRedirected(HttpResponseMessage response, string path)
    {
        if ((int)response.StatusCode is >= 300 and <= 399)
            throw new InvalidDataException("Radarr redirected the request, so its outcome is unknown.");

        // A handler that follows redirects attaches the final request; with none attached, nothing was redirected.
        if (response.RequestMessage is not { } request)
            return;

        var expected = httpClient.BaseAddress is { } baseAddress
            ? new Uri(baseAddress, path)
            : new Uri(path, UriKind.RelativeOrAbsolute);

        if (request.Method != HttpMethod.Delete || request.RequestUri != expected)
            throw new InvalidDataException("Radarr redirected the request, so its outcome is unknown.");
    }
}
