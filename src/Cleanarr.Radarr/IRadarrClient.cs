namespace Cleanarr.Radarr;

public interface IRadarrClient
{
    Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default);

    Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default);

    Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default);

    Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default);
}
