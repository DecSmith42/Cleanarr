namespace Cleanarr.Application.Radarr;

/// <summary>
///     Fetches the Radarr movie inventory once per ranking run and memoizes it, so the several consumers
///     that need it within a single run (identity anchoring via <see cref="RadarrKnownMovieCatalog" /> and
///     scoring-input gathering) do not each issue an independent Radarr request. Registered with a scoped
///     lifetime so each run gets its own fresh, single fetch.
/// </summary>
public interface IRadarrInventoryProvider
{
    Task<IReadOnlyList<RadarrMovie>> GetMoviesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="IRadarrInventoryProvider" /> that memoizes a single Radarr inventory fetch for its
///     lifetime.
/// </summary>
public sealed class RadarrInventoryProvider(IRadarrClient client) : IRadarrInventoryProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyList<RadarrMovie>? _cached;

    public async Task<IReadOnlyList<RadarrMovie>> GetMoviesAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is not null)
            return _cached;

        await _gate
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            if (_cached is null)
            {
                var movies = await client
                    .GetMoviesAsync(cancellationToken)
                    .ConfigureAwait(false);

                _cached = movies;
            }

            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }
}
