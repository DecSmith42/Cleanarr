using Cleanarr.Application.Tmdb;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Time;
using Cleanarr.Tmdb;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Tmdb;

public sealed class TmdbMovieMetadataProviderTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 9, 19, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetCreditsAsync_WithFreshPersistedMetadata_DoesNotCallTmdb()
    {
        var cachedCredits = Credits();

        var cache = new FakeCache
        {
            Value = new()
            {
                TmdbMovieId = 603,
                Credits = cachedCredits,
                CachedUtc = NowUtc.AddDays(-29),
            },
        };

        var client = new FakeClient();
        var provider = CreateProvider(client, cache);

        var result = await provider.GetCreditsAsync(603);

        Assert.Same(cachedCredits, result);
        Assert.Equal(0, client.CreditsCallCount);
        Assert.Equal(0, client.DetailsCallCount);
    }

    [Fact]
    public async Task GetCreditsAsync_WithStalePersistedMetadata_RefreshesAndSavesIt()
    {
        var cache = new FakeCache
        {
            Value = new()
            {
                TmdbMovieId = 603,
                Credits = Credits(),
                CachedUtc = NowUtc.AddDays(-31),
            },
        };

        var client = new FakeClient();
        var provider = CreateProvider(client, cache);

        var result = await provider.GetCreditsAsync(603);

        Assert.Equal(1, client.CreditsCallCount);
        Assert.Equal(1, client.DetailsCallCount);
        Assert.NotNull(cache.Saved);
        Assert.Equal(NowUtc, cache.Saved.CachedUtc);

        Assert.Equal(6384,
            Assert.Single(result.People)
                .TmdbPersonId);

        Assert.Equal([1], result.ProductionCompanyTmdbIds);
    }

    [Fact]
    public async Task GetCreditsAsync_AfterFetchFailure_RetriesInsteadOfCachingFailure()
    {
        var cache = new FakeCache();

        var client = new FakeClient
        {
            Failure = new HttpRequestException("TMDb unavailable."),
        };

        var provider = CreateProvider(client, cache);

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetCreditsAsync(603));

        client.Failure = null;
        var result = await provider.GetCreditsAsync(603);

        Assert.Single(result.People);
        Assert.Equal(2, client.CreditsCallCount);
        Assert.NotNull(cache.Saved);
    }

    private static TmdbMovieMetadataProvider CreateProvider(FakeClient client, FakeCache cache) =>
        new(client,
            cache,
            new FrozenClock(NowUtc),
            TimeSpan.FromDays(30),
            NullLogger<TmdbMovieMetadataProvider>.Instance);

    private static MovieCredits Credits() =>
        new()
        {
            People =
            [
                new()
                {
                    TmdbPersonId = 1,
                    DisplayName = "Cached person",
                    Role = CreditRole.Cast,
                },
            ],
            ProductionCompanyTmdbIds = [2],
        };

    private sealed class FakeCache : ITmdbMovieMetadataCache
    {
        public CachedTmdbMovieMetadata? Value { get; init; }

        public CachedTmdbMovieMetadata? Saved { get; private set; }

        public Task<CachedTmdbMovieMetadata?> TryGetAsync(
            int tmdbMovieId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Value);

        public Task SaveAsync(CachedTmdbMovieMetadata metadata, CancellationToken cancellationToken = default)
        {
            Saved = metadata;

            return Task.CompletedTask;
        }
    }

    private sealed class FakeClient : ITmdbClient
    {
        public Exception? Failure { get; set; }

        public int CreditsCallCount { get; private set; }

        public int DetailsCallCount { get; private set; }

        public Task<TmdbTvDetails> GetTvDetailsAsync(int tvId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TmdbTvExternalIds> GetTvExternalIdsAsync(int tvId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TmdbTvAggregateCredits> GetTvAggregateCreditsAsync(
            int tvId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TmdbTvSearchItem>> FindTvByTvdbIdAsync(
            int tvdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TmdbMovieSearchResult> SearchMoviesAsync(
            string query,
            int page = 1,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TmdbMovieDetails> GetMovieDetailsAsync(int movieId, CancellationToken cancellationToken = default)
        {
            DetailsCallCount++;

            return Task.FromResult(new TmdbMovieDetails
            {
                Id = movieId,
                ProductionCompanies =
                [
                    new()
                    {
                        Id = 1,
                        Name = "Company",
                    },
                ],
            });
        }

        public Task<TmdbMovieCredits> GetMovieCreditsAsync(int movieId, CancellationToken cancellationToken = default)
        {
            CreditsCallCount++;

            return Failure is null
                ? Task.FromResult(new TmdbMovieCredits
                {
                    Id = movieId,
                    Cast =
                    [
                        new()
                        {
                            Id = 6384,
                            Name = "Keanu Reeves",
                        },
                    ],
                })
                : Task.FromException<TmdbMovieCredits>(Failure);
        }

        public Task<TmdbProductionCompany> GetProductionCompanyAsync(
            int companyId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
