namespace Cleanarr.Application.Radarr;

/// <summary>Revalidates and executes explicit Radarr movie-management requests.</summary>
public interface IRadarrMovieManagementService
{
    Task DeleteMovieAsync(int radarrId, int tmdbId, CancellationToken cancellationToken = default);
}

public sealed class RadarrMovieManagementService(IRadarrClient client) : IRadarrMovieManagementService
{
    public async Task DeleteMovieAsync(int radarrId, int tmdbId, CancellationToken cancellationToken = default)
    {
        if (radarrId <= 0)
            throw new ArgumentOutOfRangeException(nameof(radarrId), radarrId, "Radarr movie ID must be positive.");

        if (tmdbId <= 0)
            throw new ArgumentOutOfRangeException(nameof(tmdbId), tmdbId, "TMDb movie ID must be positive.");

        var movies = await client
            .GetMoviesAsync(cancellationToken)
            .ConfigureAwait(false);

        var current = movies.SingleOrDefault(movie => movie.Id == radarrId);

        if (current is null)
            throw new InvalidOperationException($"Radarr movie #{radarrId} no longer exists.");

        if (current.TmdbId != tmdbId)
            throw new InvalidOperationException(
                $"Radarr movie #{radarrId} no longer matches TMDb #{tmdbId}; deletion was not sent.");

        await client
            .DeleteMovieAsync(radarrId, cancellationToken)
            .ConfigureAwait(false);
    }
}
