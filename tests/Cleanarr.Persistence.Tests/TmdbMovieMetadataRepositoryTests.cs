using Cleanarr.Application.Tmdb;

namespace Cleanarr.Persistence.Tests;

public sealed class TmdbMovieMetadataRepositoryTests : IDisposable
{
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task SaveAsync_ThenTryGetAsync_RoundTripsMetadata()
    {
        var repository = CreateRepository();
        var cachedUtc = new DateTimeOffset(2026, 9, 19, 0, 0, 0, TimeSpan.Zero);

        await repository.SaveAsync(new()
        {
            TmdbMovieId = 603,
            CachedUtc = cachedUtc,
            Credits = new()
            {
                People =
                [
                    new()
                    {
                        TmdbPersonId = 6384,
                        DisplayName = "Keanu Reeves",
                        Role = CreditRole.Cast,
                    },
                    new()
                    {
                        TmdbPersonId = 9340,
                        DisplayName = "Lana Wachowski",
                        Role = CreditRole.Director,
                    },
                ],
                ProductionCompanyTmdbIds = [79, 372],
            },
        });

        var result = await CreateRepository()
            .TryGetAsync(603);

        Assert.NotNull(result);
        Assert.Equal(cachedUtc, result.CachedUtc);
        Assert.Equal([6384, 9340], result.Credits.People.Select(credit => credit.TmdbPersonId));
        Assert.Equal(["Keanu Reeves", "Lana Wachowski"], result.Credits.People.Select(credit => credit.DisplayName));
        Assert.Equal([CreditRole.Cast, CreditRole.Director], result.Credits.People.Select(credit => credit.Role));
        Assert.Equal([79, 372], result.Credits.ProductionCompanyTmdbIds);
    }

    [Fact]
    public async Task SaveAsync_WhenMetadataExists_ReplacesPreviousSnapshot()
    {
        var repository = CreateRepository();

        await repository.SaveAsync(Metadata(603, 1, 10));
        await repository.SaveAsync(Metadata(603, 2, 20));

        var result = await repository.TryGetAsync(603);

        Assert.NotNull(result);

        Assert.Equal(2,
            Assert.Single(result.Credits.People)
                .TmdbPersonId);

        Assert.Equal(20, Assert.Single(result.Credits.ProductionCompanyTmdbIds));
    }

    [Fact]
    public async Task TryGetAsync_WhenMetadataDoesNotExist_ReturnsNull()
    {
        var result = await CreateRepository()
            .TryGetAsync(603);

        Assert.Null(result);
    }

    private TmdbMovieMetadataRepository CreateRepository() =>
        new(new TestDbContextFactory(_fixture.CreateContext));

    private static CachedTmdbMovieMetadata Metadata(int movieId, int personId, int companyId) =>
        new()
        {
            TmdbMovieId = movieId,
            CachedUtc = new(2026, 9, 19, 0, 0, 0, TimeSpan.Zero),
            Credits = new()
            {
                People =
                [
                    new()
                    {
                        TmdbPersonId = personId,
                        DisplayName = $"Person {personId}",
                        Role = CreditRole.Cast,
                    },
                ],
                ProductionCompanyTmdbIds = [companyId],
            },
        };

    private sealed class TestDbContextFactory(Func<CleanarrDbContext> createContext)
        : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            createContext();

        public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(createContext());
    }
}
