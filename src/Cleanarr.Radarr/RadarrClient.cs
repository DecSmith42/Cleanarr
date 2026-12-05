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
