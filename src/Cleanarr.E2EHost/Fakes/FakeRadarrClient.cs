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
    private long _deletedBytes;

    public IReadOnlyList<int> DeletedMovieIds => _deletedMovieIds;

    /// <summary>The summed <see cref="RadarrMovie.SizeOnDisk" /> of every movie deleted so far.</summary>
    public long DeletedBytes => Interlocked.Read(ref _deletedBytes);

    /// <summary>
    ///     When set, every movie DELETE throws it after the request counts as sent, and removes nothing, so a test can
    ///     simulate a deletion whose outcome is unknown. Null (the default) deletes normally.
    /// </summary>
    public Exception? DeleteFault { get; set; }

    /// <summary>The media-management settings: no recycle bin unless a scenario sets one.</summary>
    public RadarrMediaManagementSettings MediaManagementSettings { get; set; } = new(false);

    /// <summary>When set, every media-management settings read throws it.</summary>
    public Exception? MediaManagementException { get; set; }

    public async Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        return MediaManagementException is { } exception
            ? throw exception
            : MediaManagementSettings;
    }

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

    /// <summary>
    ///     Replaces the record with <paramref name="movie" />'s ID, so a scenario can change Radarr's data after its
    ///     ranking has run. Only seeding calls it, before the host reports ready.
    /// </summary>
    public void ReplaceMovie(RadarrMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);

        var index = _movies.FindIndex(candidate => candidate.Id == movie.Id);

        if (index < 0)
            throw new InvalidOperationException($"Synthetic Radarr movie #{movie.Id} does not exist.");

        _movies[index] = movie;
    }

    public async Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (DeleteFault is { } fault)
            throw fault;

        var target = _movies.Find(movie => movie.Id == movieId) ??
                     throw new InvalidOperationException($"Synthetic Radarr movie #{movieId} does not exist.");

        _movies.Remove(target);
        _deletedMovieIds.Add(movieId);
        Interlocked.Add(ref _deletedBytes, target.SizeOnDisk ?? 0);
    }

    private Task DelayAsync(CancellationToken cancellationToken) =>
        delay > TimeSpan.Zero
            ? Task.Delay(delay, cancellationToken)
            : Task.CompletedTask;
}
