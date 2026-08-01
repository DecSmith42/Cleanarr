namespace Cleanarr.Persistence.Tests;

public sealed class MovieIdentityMappingRepositoryTests : IDisposable
{
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    private MovieIdentityMappingRepository CreateRepository() =>
        new(new TestDbContextFactory(_fixture.CreateContext));

    [Fact]
    public async Task TryGetAsync_WhenNoMappingExists_ReturnsNull()
    {
        var repository = CreateRepository();

        var result = await repository.TryGetAsync(new()
        {
            Source = MovieSource.Radarr,
            SourceId = "1",
        });

        Assert.Null(result);
    }

    [Fact]
    public async Task SaveAsync_ThenTryGetAsync_RoundTripsMapping()
    {
        var repository = CreateRepository();

        var reference = new SourceMovieReference
        {
            Source = MovieSource.Plex,
            SourceId = "plex-123",
        };

        var mapping = new CachedMovieIdentityMapping
        {
            Source = reference,
            Identity = new()
            {
                TmdbId = 603,
                ImdbId = "tt0133093",
                RadarrId = 42,
                PlexRatingKey = "plex-123",
            },
            Confidence = CorrelationConfidence.Confirmed,
            LastVerifiedUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        };

        await repository.SaveAsync(mapping);

        var freshRepository = CreateRepository();
        var result = await freshRepository.TryGetAsync(reference);

        Assert.NotNull(result);
        Assert.Equal(603, result.Identity.TmdbId);
        Assert.Equal("tt0133093", result.Identity.ImdbId);
        Assert.Equal(42, result.Identity.RadarrId);
        Assert.Equal(CorrelationConfidence.Confirmed, result.Confidence);
        Assert.Equal(mapping.LastVerifiedUtc, result.LastVerifiedUtc);
    }

    [Fact]
    public async Task SaveAsync_WhenMappingAlreadyExists_UpdatesInPlace_RatherThanDuplicating()
    {
        var repository = CreateRepository();

        var reference = new SourceMovieReference
        {
            Source = MovieSource.Tautulli,
            SourceId = "tautulli-9",
        };

        await repository.SaveAsync(new()
        {
            Source = reference,
            Identity = new()
            {
                TmdbId = 1,
            },
            Confidence = CorrelationConfidence.LowConfidenceFallback,
        });

        await repository.SaveAsync(new()
        {
            Source = reference,
            Identity = new()
            {
                TmdbId = 2,
            },
            Confidence = CorrelationConfidence.Confirmed,
        });

        var result = await repository.TryGetAsync(reference);

        Assert.NotNull(result);
        Assert.Equal(2, result.Identity.TmdbId);
        Assert.Equal(CorrelationConfidence.Confirmed, result.Confidence);
    }

    [Fact]
    public async Task SaveAsync_WithUnresolvedConfidence_Throws()
    {
        var repository = CreateRepository();

        var reference = new SourceMovieReference
        {
            Source = MovieSource.Radarr,
            SourceId = "5",
        };

        var mapping = new CachedMovieIdentityMapping
        {
            Source = reference,
            Identity = new()
            {
                TmdbId = 1,
            },
            Confidence = CorrelationConfidence.Unresolved,
        };

        await Assert.ThrowsAsync<ArgumentException>(() => repository.SaveAsync(mapping));
    }

    [Fact]
    public async Task ConcurrentOperations_UseIndependentContexts()
    {
        var repository = CreateRepository();

        var mappings = Enumerable
            .Range(1, 20)
            .Select(id => new CachedMovieIdentityMapping
            {
                Source = new()
                {
                    Source = MovieSource.Tautulli,
                    SourceId = id.ToString(),
                },
                Identity = new()
                {
                    TmdbId = id,
                },
                Confidence = CorrelationConfidence.Confirmed,
            })
            .ToArray();

        await Task.WhenAll(mappings.Select(mapping => repository.SaveAsync(mapping)));
        var results = await Task.WhenAll(mappings.Select(mapping => repository.TryGetAsync(mapping.Source)));

        Assert.All(results, result => Assert.NotNull(result));
        Assert.Equal(mappings.Length, results.Length);
    }

    private sealed class TestDbContextFactory(Func<CleanarrDbContext> createContext)
        : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            createContext();

        public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(createContext());
    }
}
