using System.Collections.Concurrent;
using Cleanarr.Application.Correlation;
using Cleanarr.Application.Tests.Correlation;
using Cleanarr.Application.Watch;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Time;
using Cleanarr.Plex;
using Cleanarr.Tautulli;

namespace Cleanarr.Application.Tests.Watch;

/// <summary>
///     The Plex fallback for movie history whose rating key Plex no longer knows: Tautulli's metadata fails for the
///     stale key and the history GUID is a modern <c>plex://movie/</c> GUID with no external identifier.
/// </summary>
public sealed class MoviePlexLookupTests
{
    private const int StaleKey = 50;
    private const int CurrentKey = 777;
    private const string MovieGuid = "plex://movie/5d776b59ad5437001f79c6f8";

    private static readonly DateTimeOffset AsOfUtc = new(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task StaleKeyResolvesThroughPlexAndIsCachedUnderTheOldKey()
    {
        var cache = new FakeMovieIdentityMappingCache();
        var plex = PlexWithMovie("tmdb://603", "imdb://tt0133093");

        var result = await Aggregator(StaleHistory(), cache, plex)
            .AggregateAsync(Policy(), AsOfUtc);

        var watch = Assert.Single(result.Aggregates);
        Assert.Equal(603, watch.Key);
        Assert.Equal(2, watch.Value.TotalPlaysInLookback);
        Assert.Empty(result.UnresolvedHistory);
        Assert.Equal([("1", MovieGuid), ("2", MovieGuid)], plex.FindCalls.Order());

        var mapping = Assert.Single(cache.SavedMappings);
        Assert.Equal(MovieSource.Tautulli, mapping.Source.Source);
        Assert.Equal("50", mapping.Source.SourceId);
        Assert.Equal(603, mapping.Identity.TmdbId);
        Assert.Equal("tt0133093", mapping.Identity.ImdbId);
        Assert.Equal(CorrelationConfidence.Confirmed, mapping.Confidence);
        Assert.Equal(AsOfUtc, mapping.LastVerifiedUtc);

        // The next run resolves from the cache and never asks Plex.
        var unusedPlex = new MoviePlexClient
        {
            Failure = new HttpRequestException("Plex must not be called."),
        };

        var second = await Aggregator(StaleHistory(), cache, unusedPlex)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Equal([603], second.Aggregates.Keys);
        Assert.Empty(second.UnresolvedHistory);
        Assert.Equal(0, unusedPlex.Calls);
    }

    [Fact]
    public async Task MovieMissingFromPlexStaysUnresolved()
    {
        var cache = new FakeMovieIdentityMappingCache();

        var result = await Aggregator(StaleHistory(), cache, new MoviePlexClient())
            .AggregateAsync(Policy(), AsOfUtc);

        AssertUnresolved(result);
        Assert.Empty(cache.SavedMappings);
    }

    [Fact]
    public async Task MovieInTwoLibrariesIsAmbiguousAndStaysUnresolved()
    {
        var cache = new FakeMovieIdentityMappingCache();
        var plex = PlexWithMovie("tmdb://603");
        plex.Movies[("2", MovieGuid)] = [new(MovieGuid, "movie", 778)];

        var result = await Aggregator(StaleHistory(), cache, plex)
            .AggregateAsync(Policy(), AsOfUtc);

        AssertUnresolved(result);
        Assert.Empty(cache.SavedMappings);
        Assert.Equal(0, plex.MetadataCalls);
    }

    [Fact]
    public async Task MovieWithoutTmdbIdStaysUnresolved()
    {
        var cache = new FakeMovieIdentityMappingCache();

        var result = await Aggregator(StaleHistory(), cache, PlexWithMovie("imdb://tt0133093"))
            .AggregateAsync(Policy(), AsOfUtc);

        AssertUnresolved(result);
        Assert.Empty(cache.SavedMappings);
    }

    [Theory]
    [InlineData("tmdb://603", "tmdb://604")]
    [InlineData("tmdb://603", "imdb://tt0133093", "imdb://tt0000001")]
    public async Task ConflictingIdentifiersStayUnresolved(params string[] guids)
    {
        var cache = new FakeMovieIdentityMappingCache();

        var result = await Aggregator(StaleHistory(), cache, PlexWithMovie(guids))
            .AggregateAsync(Policy(), AsOfUtc);

        AssertUnresolvedWithConflicts(result);
        Assert.Empty(cache.SavedMappings);
    }

    [Fact]
    public async Task AnotherGuidOrTypeFromTheSearchIsNotTrusted()
    {
        var plex = new MoviePlexClient();
        plex.Movies[("1", MovieGuid)] = [new("plex://movie/5d776b59ad5437001f79c000", "movie", CurrentKey)];
        plex.Metadata[CurrentKey] = new(CurrentKey, "movie", [MovieGuid, "tmdb://603"]);

        AssertUnresolved(await Aggregator(StaleHistory(), new(), plex)
            .AggregateAsync(Policy(), AsOfUtc));

        plex.Movies[("1", MovieGuid)] = [new(MovieGuid, "show", CurrentKey)];

        AssertUnresolved(await Aggregator(StaleHistory(), new(), plex)
            .AggregateAsync(Policy(), AsOfUtc));

        Assert.Equal(0, plex.MetadataCalls);
    }

    [Fact]
    public async Task ConflictingIdsKeepEveryNamedMovieUnknown()
    {
        var result = await Aggregator(StaleHistory(), new(), PlexWithMovie("tmdb://603", "tmdb://604",
                "imdb://tt0000001", "imdb://tt0000002"))
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Empty(result.Aggregates);

        // A movie of another title still could own the plays when a conflicting Plex ID names it.
        var otherTitle = new[] { "Another Title" };
        Assert.Contains(result.UnresolvedHistory, h => h.CouldBelongTo(new() { TmdbId = 604 }, otherTitle, 2005));
        Assert.Contains(result.UnresolvedHistory,
            h => h.CouldBelongTo(new() { TmdbId = 9, ImdbId = "tt0000002" }, otherTitle, 2005));
        Assert.DoesNotContain(result.UnresolvedHistory,
            h => h.CouldBelongTo(new() { TmdbId = 9, ImdbId = "tt0000009" }, otherTitle, 2005));
    }

    [Fact]
    public async Task MetadataWithoutTheRequestedGuidIsNotTrusted()
    {
        var plex = PlexWithMovie();
        plex.Metadata[CurrentKey] = new(CurrentKey, "movie", ["plex://movie/5d776b59ad5437001f79c000", "tmdb://604"]);

        AssertUnresolved(await Aggregator(StaleHistory(), new(), plex)
            .AggregateAsync(Policy(), AsOfUtc));
    }

    [Fact]
    public async Task MetadataForAnotherTypeIsNotTrusted()
    {
        var plex = PlexWithMovie();
        plex.Metadata[CurrentKey] = new(CurrentKey, "show", [MovieGuid, "tmdb://603"]);

        AssertUnresolved(await Aggregator(StaleHistory(), new(), plex)
            .AggregateAsync(Policy(), AsOfUtc));
    }

    [Fact]
    public async Task PlexFailureLeavesHistoryUnresolvedWithoutFailingTheRun()
    {
        var plex = PlexWithMovie("tmdb://603");
        plex.FindFailure = new HttpRequestException("Synthetic Plex failure.");

        AssertUnresolved(await Aggregator(StaleHistory(), new(), plex)
            .AggregateAsync(Policy(), AsOfUtc));

        var sectionsFail = new MoviePlexClient
        {
            Failure = new InvalidOperationException("Synthetic Plex failure."),
        };

        AssertUnresolved(await Aggregator(StaleHistory(), new(), sectionsFail)
            .AggregateAsync(Policy(), AsOfUtc));
    }

    [Fact]
    public async Task LookupTimeoutIsAFailure()
    {
        var plex = new MoviePlexClient
        {
            WaitForCancellation = true,
        };

        var results = await new MoviePlexLookup(plex)
            {
                LookupTimeout = TimeSpan.FromMilliseconds(50),
            }
            .LookupAsync([MovieGuid], CancellationToken.None);

        Assert.Equal(MoviePlexLookupOutcome.Failed, results[MovieGuid].Outcome);
    }

    [Fact]
    public async Task RepeatedFailuresStopTheRestOfTheRun()
    {
        var plex = new MoviePlexClient
        {
            FindFailure = new HttpRequestException("Synthetic Plex failure."),
        };

        plex.Sections.Clear();
        plex.Sections.Add("1");

        string[] guids = [.. Enumerable.Range(0, 12).Select(i => $"plex://movie/{i:D24}")];

        var results = await new MoviePlexLookup(plex)
            .LookupAsync(guids, CancellationToken.None);

        Assert.All(guids, g => Assert.Equal(MoviePlexLookupOutcome.Failed, results[g].Outcome));

        // Three lookups fail before the cut-off trips; at most two more can start while they finish.
        Assert.InRange(plex.FindCalls.Count, MoviePlexLookup.MaxConsecutiveFailures,
            MoviePlexLookup.MaxConsecutiveFailures + MoviePlexLookup.MaxConcurrency - 1);
    }

    [Fact]
    public async Task RunCancellationIsRethrown()
    {
        using var cts = new CancellationTokenSource();

        var plex = new MoviePlexClient
        {
            WaitForCancellation = true,
            OnFind = cts.Cancel,
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Aggregator(StaleHistory(), new(), plex)
            .AggregateAsync(Policy(), AsOfUtc, cts.Token));
    }

    [Fact]
    public async Task HistoryWithoutAPlexMovieGuidIsNotLookedUp()
    {
        var client = StaleHistory();
        client.MovieHistory = [Play(AsOfUtc.AddDays(-1), "plex://episode/5d9c0000000000000000aa01")];

        var plex = PlexWithMovie("tmdb://603");

        AssertUnresolved(await Aggregator(client, new(), plex)
            .AggregateAsync(Policy(), AsOfUtc));

        Assert.Equal(0, plex.Calls);
    }

    [Theory]
    [InlineData("tmdb://604")]
    [InlineData("com.plexapp.agents.imdb://tt0000001?lang=en")]
    [InlineData(null)]
    public async Task KeyWhoseRowsDoNotAllCarryTheMovieGuidIsNotLookedUp(string? otherGuid)
    {
        var client = StaleHistory();
        client.MovieHistory = [Play(AsOfUtc.AddDays(-1)), Play(AsOfUtc.AddDays(-2), otherGuid)];

        var plex = PlexWithMovie("tmdb://603");

        var result = await Aggregator(client, new(), plex)
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Empty(result.Aggregates);
        Assert.NotEmpty(result.UnresolvedHistory);
        Assert.Equal(0, plex.Calls);
    }

    [Fact]
    public async Task UpperCaseImdbIdIsNormalized()
    {
        var cache = new FakeMovieIdentityMappingCache();

        var result = await Aggregator(StaleHistory(), cache, PlexWithMovie("tmdb://603", "IMDB://TT0133093"))
            .AggregateAsync(Policy(), AsOfUtc);

        Assert.Equal([603], result.Aggregates.Keys);
        Assert.Equal("tt0133093", Assert.Single(cache.SavedMappings).Identity.ImdbId);
    }

    [Theory]
    [InlineData("plex://movie/5d776b59ad5437001f79c6f8?lang=en", "plex://movie/5d776b59ad5437001f79c6f8")]
    [InlineData("plex://movie/", null)]
    [InlineData("plex://movie/abc/def", null)]
    [InlineData("plex://show/5d776b59ad5437001f79c6f8", null)]
    [InlineData("com.plexapp.agents.imdb://tt0133093", null)]
    [InlineData(null, null)]
    public void MovieGuidAcceptsOnlyPlexMovieGuids(string? rowGuid, string? expected) =>
        Assert.Equal(expected, MoviePlexLookup.MovieGuid(rowGuid));

    private static void AssertUnresolved(MovieWatchAggregation result)
    {
        Assert.Empty(result.Aggregates);
        Assert.Equal("The Matrix", Assert.Single(result.UnresolvedHistory).Title);
    }

    private static void AssertUnresolvedWithConflicts(MovieWatchAggregation result)
    {
        Assert.Empty(result.Aggregates);
        Assert.All(result.UnresolvedHistory, h => Assert.Equal("The Matrix", h.Title));
    }

    private static MoviePlexClient PlexWithMovie(params string[] externalGuids)
    {
        var plex = new MoviePlexClient();
        plex.Movies[("1", MovieGuid)] = [new(MovieGuid, "movie", CurrentKey)];
        plex.Metadata[CurrentKey] = new(CurrentKey, "movie", [MovieGuid, .. externalGuids]);

        return plex;
    }

    private static FakeTautulliClient StaleHistory()
    {
        var client = new FakeTautulliClient
        {
            MovieHistory = [Play(AsOfUtc.AddDays(-1)), Play(AsOfUtc.AddDays(-3))],
        };

        // Tautulli's get_metadata fails for the stale key, as a Plex 404 makes it.
        client.SetFailure(StaleKey, new HttpRequestException("Synthetic Tautulli failure."));

        return client;
    }

    private static TautulliWatchAggregator Aggregator(
        FakeTautulliClient client,
        FakeMovieIdentityMappingCache cache,
        IPlexClient plex)
    {
        var clock = new FrozenClock(AsOfUtc);

        return new(client,
            new TautulliMovieIdentityCorrelator(client, cache, new FakeKnownMovieCatalog([]), clock,
                TimeSpan.FromDays(7)),
            cache,
            clock,
            plex);
    }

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

    private static TautulliHistoryRecord Play(DateTimeOffset watchedUtc, string? guid = MovieGuid) =>
        new()
        {
            Date = watchedUtc.ToUnixTimeSeconds(),
            Title = "The Matrix",
            Year = 1999,
            MediaType = "movie",
            RatingKey = StaleKey,
            UserId = 1,
            Guid = guid,
        };
}

/// <summary>A Plex test double with movie sections, a GUID search per section, and item metadata.</summary>
internal sealed class MoviePlexClient : IPlexClient
{
    private int calls;
    private int metadataCalls;

    public List<string> Sections { get; } = ["1", "2"];

    public Dictionary<(string Section, string Guid), IReadOnlyList<PlexMovieMatch>> Movies { get; } = [];

    public Dictionary<int, PlexShowGuids> Metadata { get; } = [];

    /// <summary>When set, every call fails with it.</summary>
    public Exception? Failure { get; set; }

    /// <summary>When set, every movie search fails with it.</summary>
    public Exception? FindFailure { get; set; }

    /// <summary>When set, every movie search waits until it is cancelled.</summary>
    public bool WaitForCancellation { get; set; }

    /// <summary>Runs at the start of every movie search.</summary>
    public Action? OnFind { get; set; }

    public int Calls => Volatile.Read(ref calls);

    public int MetadataCalls => Volatile.Read(ref metadataCalls);

    public ConcurrentQueue<(string Section, string Guid)> FindCallQueue { get; } = new();

    public IReadOnlyList<(string Section, string Guid)> FindCalls => FindCallQueue.ToArray();

    public Task<PlexIdentity> GetIdentityAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> GetShowSectionKeysAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<PlexEpisodeMatch>> FindEpisodesByGuidAsync(
        string sectionKey,
        string episodeGuid,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> GetMovieSectionKeysAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);

        return Failure is null
            ? Task.FromResult<IReadOnlyList<string>>(Sections)
            : Task.FromException<IReadOnlyList<string>>(Failure);
    }

    public async Task<IReadOnlyList<PlexMovieMatch>> FindMoviesByGuidAsync(
        string sectionKey,
        string movieGuid,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);
        FindCallQueue.Enqueue((sectionKey, movieGuid));
        OnFind?.Invoke();

        if (WaitForCancellation)
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        if ((Failure ?? FindFailure) is { } failure)
            throw failure;

        return Movies.GetValueOrDefault((sectionKey, movieGuid)) ?? [];
    }

    public Task<PlexShowGuids> GetShowGuidsAsync(int ratingKey, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);
        Interlocked.Increment(ref metadataCalls);

        if (Failure is not null)
            return Task.FromException<PlexShowGuids>(Failure);

        return Metadata.TryGetValue(ratingKey, out var item)
            ? Task.FromResult(item)
            : Task.FromException<PlexShowGuids>(new HttpRequestException("Synthetic Plex 404."));
    }
}
