using Cleanarr.Application.Correlation;

namespace Cleanarr.Application.Tests.Correlation;

/// <summary>
///     Hand-written <see cref="IKnownMovieCatalog" /> test double returning a fixed, configurable
///     set of known movies used for IMDb-only and title/year fallback matching.
/// </summary>
public sealed class FakeKnownMovieCatalog(IReadOnlyList<KnownMovieReference> movies) : IKnownMovieCatalog
{
    public int CallCount { get; private set; }

    public Task<IReadOnlyList<KnownMovieReference>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        CallCount++;

        return Task.FromResult(movies);
    }
}
