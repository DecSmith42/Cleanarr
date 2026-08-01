namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, in-memory <see cref="IRadarrClient" /> used only by the E2E host. Never makes a
///     network call; returns caller-supplied synthetic data or throws a caller-supplied exception so
///     scenarios can exercise both healthy and independently-failing integration behavior.
/// </summary>
public sealed class FakeRadarrClient(
    IReadOnlyList<RadarrMovie> movies,
    RadarrSystemStatus status,
    Exception? statusException = null,
    Exception? moviesException = null,
    IReadOnlyList<RadarrImportListMovie>? importListMovies = null,
    Exception? importListMoviesException = null,
    TimeSpan delay = default
) : IRadarrClient
{
    private readonly List<int> _deletedMovieIds = [];
    private readonly List<RadarrMovie> _movies = [.. movies];

    public IReadOnlyList<int> DeletedMovieIds => _deletedMovieIds;

    public async Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (statusException is not null)
            throw statusException;

        return status;
    }

    public async Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (moviesException is not null)
            throw moviesException;

        return [.. _movies];
    }

    public async Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (importListMoviesException is not null)
            throw importListMoviesException;

        return importListMovies is null
            ? []
            : [.. importListMovies];
    }

    public async Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        var removed = _movies.RemoveAll(movie => movie.Id == movieId);

        if (removed == 0)
            throw new InvalidOperationException($"Synthetic Radarr movie #{movieId} does not exist.");

        _deletedMovieIds.Add(movieId);
    }

    private Task DelayAsync(CancellationToken cancellationToken) =>
        delay > TimeSpan.Zero
            ? Task.Delay(delay, cancellationToken)
            : Task.CompletedTask;
}
