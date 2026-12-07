using Cleanarr.Application.Correlation;

namespace Cleanarr.Application.Tests.Correlation;

/// <summary>
///     Hand-written <see cref="IMovieIdentityMappingCache" /> test double backed by an in-memory
///     dictionary, with call counters and an optional hook to simulate cancellation/failure on lookup. Safe for the
///     concurrent calls <see cref="IMovieIdentityCorrelator.ResolveManyAsync" /> makes.
/// </summary>
public sealed class FakeMovieIdentityMappingCache : IMovieIdentityMappingCache
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(MovieSource, string), CachedMovieIdentityMapping> _mappings = [];
    private readonly List<CachedMovieIdentityMapping> _savedMappings = [];
    private int _saveCallCount;
    private int _tryGetCallCount;

    public int TryGetCallCount => Volatile.Read(ref _tryGetCallCount);

    public int SaveCallCount => Volatile.Read(ref _saveCallCount);

    public IReadOnlyList<CachedMovieIdentityMapping> SavedMappings
    {
        get
        {
            lock (_lock)
            {
                return [.. _savedMappings];
            }
        }
    }

    public Func<CancellationToken, Task>? BeforeTryGet { get; set; }

    public async Task<CachedMovieIdentityMapping?> TryGetAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _tryGetCallCount);

        if (BeforeTryGet is not null)
            await BeforeTryGet(cancellationToken)
                .ConfigureAwait(false);

        lock (_lock)
        {
            return _mappings.GetValueOrDefault((reference.Source, reference.SourceId));
        }
    }

    public Task SaveAsync(CachedMovieIdentityMapping mapping, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _saveCallCount);

        lock (_lock)
        {
            _savedMappings.Add(mapping);
            _mappings[(mapping.Source.Source, mapping.Source.SourceId)] = mapping;
        }

        return Task.CompletedTask;
    }

    public void Seed(CachedMovieIdentityMapping mapping)
    {
        lock (_lock)
        {
            _mappings[(mapping.Source.Source, mapping.Source.SourceId)] = mapping;
        }
    }
}
