using Cleanarr.Application.Correlation;
using Cleanarr.Application.Tests.Correlation;
using Cleanarr.Application.Watch;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Time;
using Cleanarr.Tautulli;

namespace Cleanarr.Application.Tests.Watch;

public sealed class TautulliWatchAggregatorTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AggregateAsync_WithCorrelatedHistory_AggregatesPlaysViewersAndLastWatch()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory =
            [
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-10), userId: 1),
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-3), userId: 2),
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-5), userId: 1),
            ],
        };

        client.SetMetadata(100, Metadata(100, "Resolved Movie", 2020, "tmdb://603"));

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        var watch = Assert.Single(result.Aggregates);
        Assert.Equal(603, watch.Key);
        Assert.Equal(3, watch.Value.TotalPlaysInLookback);
        Assert.Equal(2, watch.Value.DistinctViewersInLookback);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(AsOfUtc.AddDays(-3).ToUnixTimeSeconds()),
            watch.Value.LastWatchedUtc);
        Assert.Empty(result.UnresolvedHistory);
        Assert.Equal(1, client.CallCount);
    }

    /// <summary>
    ///     Design 09 §4.5: the same correlation gives each movie the Plex accounts that played it, and a play with no
    ///     account marks the movie so its requester summary is unavailable.
    /// </summary>
    [Fact]
    public async Task AggregateAsync_ReportsViewerAccountsAndUnattributedPlays()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory =
            [
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-10), userId: 1),
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-3), userId: 2),
                Play(200, "Other Movie", 2021, AsOfUtc.AddDays(-4), userId: 3),
                Play(200, "Other Movie", 2021, AsOfUtc.AddDays(-2), userId: null),
            ],
        };

        client.SetMetadata(100, Metadata(100, "Resolved Movie", 2020, "tmdb://603"));
        client.SetMetadata(200, Metadata(200, "Other Movie", 2021, "tmdb://604"));

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Equal([1L, 2L], result.ViewerAccounts[603].Order());
        Assert.Equal([3L], result.ViewerAccounts[604]);
        Assert.Equal([604], result.UnattributedPlayTmdbIds);
    }

    /// <summary>
    ///     Tautulli's built-in Local user (<c>user_id</c> 0, unauthenticated sessions) is never a requester's account, so
    ///     its play is unattributed, like one with no user. The play aggregate still counts it as before.
    /// </summary>
    [Fact]
    public async Task AggregateAsync_TreatsALocalUserPlayAsUnattributed()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory =
            [
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-3), userId: 0),
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-2), userId: 5),
            ],
        };

        client.SetMetadata(100, Metadata(100, "Resolved Movie", 2020, "tmdb://603"));

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Equal([5L], result.ViewerAccounts[603]);
        Assert.Equal([603], result.UnattributedPlayTmdbIds);
        Assert.Equal(2, result.Aggregates[603].TotalPlaysInLookback);
        Assert.Equal(2, result.Aggregates[603].DistinctViewersInLookback);
    }

    /// <summary>
    ///     Tautulli's history query is day-granular, so it can return plays just before the window or just after the run
    ///     instant. Viewing accounts count only plays inside <c>[asOf - lookback, asOf]</c>; the play aggregate is
    ///     unchanged.
    /// </summary>
    [Fact]
    public async Task AggregateAsync_ViewerAccountsUseTheExactWindow()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory =
            [
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-30).AddHours(-1), userId: 7),
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddHours(1), userId: 8),
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-30), userId: 9),
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-30).AddHours(-2), userId: 0),
            ],
        };

        client.SetMetadata(100, Metadata(100, "Resolved Movie", 2020, "tmdb://603"));

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Equal([9L], result.ViewerAccounts[603]);

        // The Local-user play is outside the exact window, so it does not make the movie unattributed.
        Assert.Empty(result.UnattributedPlayTmdbIds);
        Assert.Equal(4, result.Aggregates[603].TotalPlaysInLookback);
    }

    [Fact]
    public async Task AggregateAsync_WhenRatingKeyCannotBeCorrelated_ReportsHistoryInsteadOfDroppingIt()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory =
            [
                Play(100, "Resolved Movie", 2020, AsOfUtc.AddDays(-1)),
                Play(200, "Removed From Plex", 2018, AsOfUtc.AddDays(-2)),
                Play(200, "Removed From Plex", 2018, AsOfUtc.AddDays(-4)),
            ],
        };

        client.SetMetadata(100, Metadata(100, "Resolved Movie", 2020, "tmdb://603"));
        client.SetFailure(200, new InvalidOperationException("Tautulli returned no metadata."));

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Equal([603], result.Aggregates.Keys);

        var unresolved = Assert.Single(result.UnresolvedHistory);
        Assert.Equal("Removed From Plex", unresolved.Title);
        Assert.Equal(2018, unresolved.Year);
        Assert.Null(unresolved.TmdbId);
        Assert.Null(unresolved.ImdbId);
    }

    [Fact]
    public async Task AggregateAsync_WhenCatalogMatchIsAmbiguous_ReportsHistoryAsUnresolved()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory = [Play(300, "Remade", 2020, AsOfUtc.AddDays(-1))],
        };

        client.SetMetadata(300, Metadata(300, "Remade", 2020));

        var catalog = new FakeKnownMovieCatalog([Known(1, "Remade", 2020), Known(2, "Remade", 2020)]);

        var result = await CreateAggregator(client, catalog)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Empty(result.Aggregates);
        Assert.Equal("Remade", Assert.Single(result.UnresolvedHistory).Title);
    }

    [Fact]
    public async Task AggregateAsync_WithoutRatingKey_ReportsHistoryAsUnresolvedWithoutCorrelating()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory = [Play(null, "No Rating Key", 2021, AsOfUtc.AddDays(-1))],
        };

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Empty(result.Aggregates);
        Assert.Equal("No Rating Key", Assert.Single(result.UnresolvedHistory).Title);
        Assert.Equal(0, client.CallCount);
    }

    [Theory]
    [InlineData("com.plexapp.agents.themoviedb://603?lang=en", 603, null)]
    [InlineData("com.plexapp.agents.imdb://tt0133093?lang=en", null, "tt0133093")]
    [InlineData("tmdb://604", 604, null)]
    [InlineData("plex://movie/5d776b59ad5437001f79c6f8", null, null)]
    [InlineData("com.plexapp.agents.imdb://not-an-imdb-id", null, null)]
    [InlineData(null, null, null)]
    public async Task AggregateAsync_WithUnresolvedHistory_KeepsStableIdsFromLegacyAgentGuids(
        string? guid,
        int? expectedTmdbId,
        string? expectedImdbId)
    {
        var client = new FakeTautulliClient
        {
            MovieHistory = [Play(400, "Legacy Agent", 1999, AsOfUtc.AddDays(-1), guid: guid)],
        };

        client.SetFailure(400, new HttpRequestException("Tautulli is unavailable."));

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        var unresolved = Assert.Single(result.UnresolvedHistory);
        Assert.Equal(expectedTmdbId, unresolved.TmdbId);
        Assert.Equal(expectedImdbId, unresolved.ImdbId);
    }

    [Fact]
    public async Task AggregateAsync_IgnoresNonMovieHistory()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory = [Play(500, "An Episode", 2022, AsOfUtc.AddDays(-1), "episode")],
        };

        var result = await CreateAggregator(client)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Empty(result.Aggregates);
        Assert.Empty(result.UnresolvedHistory);
        Assert.Equal(0, client.CallCount);
    }

    private static TautulliWatchAggregator CreateAggregator(
        FakeTautulliClient client,
        FakeKnownMovieCatalog? catalog = null) =>
        new(client,
            new TautulliMovieIdentityCorrelator(client,
                new FakeMovieIdentityMappingCache(),
                catalog ?? new FakeKnownMovieCatalog([]),
                new FrozenClock(AsOfUtc),
                TimeSpan.FromDays(7)));

    private static ScoringPolicyContext Policy() =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.Zero,
            WatchLookbackWindow = TimeSpan.FromDays(30),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.Zero,
            FreeSpaceBufferBytes = 0,
        };

    private static TautulliHistoryRecord Play(
        int? ratingKey,
        string title,
        int year,
        DateTimeOffset watchedUtc,
        string mediaType = "movie",
        int? userId = 1,
        string? guid = null) =>
        new()
        {
            Date = watchedUtc.ToUnixTimeSeconds(),
            Title = title,
            Year = year,
            MediaType = mediaType,
            RatingKey = ratingKey,
            UserId = userId,
            Guid = guid,
        };

    private static TautulliMovieMetadata Metadata(int ratingKey, string title, int year, params string[] guids) =>
        new()
        {
            RatingKey = ratingKey,
            MediaType = "movie",
            Title = title,
            Year = year,
            Guids = guids,
        };

    private static KnownMovieReference Known(int tmdbId, string title, int year) =>
        new()
        {
            Identity = new()
            {
                TmdbId = tmdbId,
            },
            Title = title,
            Year = year,
        };
}
