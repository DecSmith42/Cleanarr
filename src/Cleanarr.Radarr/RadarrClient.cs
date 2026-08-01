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

        using var response = await httpClient
            .DeleteAsync($"api/v3/movie/{movieId}?deleteFiles=true&addImportExclusion=false", cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Radarr movie deletion failed with HTTP status {(int)response.StatusCode} ({response.StatusCode}).",
                null,
                response.StatusCode);
    }
}
