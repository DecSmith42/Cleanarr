namespace Cleanarr.Radarr;

public interface IRadarrClient
{
    Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default);

    Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default);

    Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Sends one <c>DELETE api/v3/movie/{id}</c> that deletes the movie and its files, with no import exclusion.
    /// </summary>
    /// <exception cref="HttpRequestException">
    ///     Radarr answered with an unsuccessful status, which <see cref="HttpRequestException.StatusCode" /> carries; or
    ///     the request failed before an answer arrived.
    /// </exception>
    /// <exception cref="InvalidDataException">
    ///     The answer was a redirect (any 3xx), or came from another request than the one sent, so the outcome is
    ///     unknown.
    /// </exception>
    Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default);
}
