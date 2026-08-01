namespace Cleanarr.Application.Scoring;

/// <summary>
///     Supplies the application-owned <see cref="MovieScoringInput" /> for every correlated movie,
///     mapped from whichever integrations are currently reachable. Implementations are responsible for
///     keeping one integration's failure from corrupting inputs derived from the others.
/// </summary>
public interface IMovieScoringInputProvider
{
    Task<IReadOnlyList<MovieScoringInput>> GetInputsAsync(CancellationToken cancellationToken = default);
}
