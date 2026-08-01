using Cleanarr.Application.Correlation;

namespace Cleanarr.Application.Tests.Correlation;

/// <summary>
///     Hand-written <see cref="IMovieIdentityMappingCache" /> test double backed by an in-memory
///     dictionary, with call counters and an optional hook to simulate cancellation/failure on lookup.
/// </summary>
public sealed class FakeMovieIdentityMappingCache : IMovieIdentityMappingCache
{
    private readonly Dictionary<(MovieSource, string), CachedMovieIdentityMapping> _mappings = [];

    public int TryGetCallCount { get; private set; }

    public int SaveCallCount { get; private set; }

    public List<CachedMovieIdentityMapping> SavedMappings { get; } = [];

    public Func<CancellationToken, Task>? BeforeTryGet { get; set; }

    public async Task<CachedMovieIdentityMapping?> TryGetAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken = default)
    {
        TryGetCallCount++;

        if (BeforeTryGet is not null)
            await BeforeTryGet(cancellationToken)
                .ConfigureAwait(false);

        return _mappings.GetValueOrDefault((reference.Source, reference.SourceId));
    }

    public Task SaveAsync(CachedMovieIdentityMapping mapping, CancellationToken cancellationToken = default)
    {
        SaveCallCount++;
        SavedMappings.Add(mapping);
        _mappings[(mapping.Source.Source, mapping.Source.SourceId)] = mapping;

        return Task.CompletedTask;
    }

    public void Seed(CachedMovieIdentityMapping mapping) =>
        _mappings[(mapping.Source.Source, mapping.Source.SourceId)] = mapping;
}
