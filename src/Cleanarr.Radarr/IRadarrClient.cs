namespace Cleanarr.Radarr;

public interface IRadarrClient
{
    Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default);

    Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default);

    Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Reads <c>api/v3/config/mediamanagement</c>, read only. The recycle-bin path is reduced to a flag inside the
    ///     client and never returned.
    /// </summary>
    /// <exception cref="HttpRequestException">
    ///     The request failed or timed out, or Radarr answered with an unsuccessful status, a redirect included, which
    ///     <see cref="HttpRequestException.StatusCode" /> carries.
    /// </exception>
    /// <exception cref="InvalidDataException">Radarr returned an invalid or incomplete response.</exception>
    Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(CancellationToken cancellationToken = default);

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
