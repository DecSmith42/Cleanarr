using System.Collections.Concurrent;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.Plex;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;
using Microsoft.Extensions.Options;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     The Plex fallback for TV history whose show key Plex no longer knows: Tautulli's show metadata fails and the
///     history GUIDs are modern <c>plex://episode/</c> GUIDs with no external identifier.
/// </summary>
public sealed class TvPlexShowLookupTests
{
    private const int StaleKey = 50;
    private const int CurrentKey = 777;
    private const string EpisodeGuid = "plex://episode/5d9c0000000000000000aa01";

    private static TvWatchAggregator Watch(TvTautulliClient client, TvMemoryStores stores, IPlexClient? plex) =>
        new(client,
            stores,
            Options.Create(new TautulliOptions
            {
                BaseUrl = "http://synthetic.invalid/tautulli",
            }),
            Options.Create(new SonarrOptions
            {
                BaseUrl = "http://synthetic.invalid/sonarr",
            }),
            plex);

    private static TvTautulliClient StaleHistory(params TautulliEpisodeHistoryRecord[] rows) =>
        new()
        {
            // No show metadata: Tautulli's get_metadata fails for the stale key, as a Plex 404 makes it.
            Rows = rows.Length > 0
                ? rows
                :
                [
                    TvTestData.Row(1, StaleKey, guid: EpisodeGuid, grandparentTitle: TvTestData.Input()
                        .Title),
                ],
        };

    private static TvPlexClient PlexWithShow(params string[] showGuids)
    {
        var plex = new TvPlexClient();
        plex.Episodes[EpisodeGuid] = [new(EpisodeGuid, "episode", CurrentKey)];
        plex.Shows[CurrentKey] = new(CurrentKey, "show", ["plex://show/5d9c0000000000000000bb01", .. showGuids]);

        return plex;
    }

    [Fact]
    public async Task StaleShowKeyResolvesThroughPlexAndIsCachedUnderTheOldKey()
    {
        var stores = new TvMemoryStores();
        var plex = PlexWithShow("tvdb://101", "tmdb://201", "imdb://tt1001");

        var result = await Watch(StaleHistory(), stores, plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.Equal(1, result.Aggregates[1].EpisodePlays);
        Assert.Equal(0, result.Aggregates[2].EpisodePlays);
        Assert.Empty(result.Findings);
        Assert.Empty(result.Failures);
        Assert.Equal([("2", EpisodeGuid)], plex.FindCalls);

        var mapping = Assert.Single(stores.Mappings.Values);
        Assert.Equal("50", mapping.SourceKey);
        Assert.Equal(1, mapping.SonarrId);
        Assert.Equal(201, mapping.TmdbId);

        // The next run resolves from the cache and never asks Plex.
        var unusedPlex = new TvPlexClient
        {
            Failure = new HttpRequestException("Plex must not be called."),
        };

        var second = await Watch(StaleHistory(), stores, unusedPlex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        Assert.Equal(1, second.Aggregates[1].EpisodePlays);
        Assert.Empty(second.Failures);
        Assert.Equal(0, unusedPlex.Calls);
    }

    [Fact]
    public async Task PlexResolvedHistoryLeavesSeasonNumberingUnverified()
    {
        var tautulli = StaleHistory(TvTestData.SeasonRow(1, 1, 1, StaleKey) with
        {
            Guid = EpisodeGuid,
        });

        tautulli.AddShowChildren(CurrentKey, TvTestData.SeasonEpisodes);

        var result = await Watch(tautulli, new(), PlexWithShow("tvdb://101", "tmdb://201"))
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        // Whole-series activity counts, but historical season numbers predate the rekey, so seasons stay unverified
        // even though today's numbering under the current key would agree.
        Assert.Equal(1, result.Aggregates[1].EpisodePlays);
        Assert.Null(result.Seasons[1].Aggregates);
        Assert.Equal(SeasonFindingCodes.WatchSeasonNumberingUnverified, Assert.Single(result.Seasons[1].Findings).Code);
    }

    [Fact]
    public async Task ConflictBesideAUniqueIdentifierStillBoundsEverySeries()
    {
        // TVDb and TMDb name series 1 alone, but two IMDb IDs also name series 2: neither may be resolved.
        var noImdb = TvTestData.Input() with
        {
            Identity = new(1, 101, 201, null),
        };

        var result = await Watch(StaleHistory(), new(),
                PlexWithShow("tvdb://101", "tmdb://201", "imdb://tt9000001", "imdb://tt1002"))
            .GatherAsync([noImdb, TvTestData.Input(2), TvTestData.Input(3)], new(), TvTestData.Now);

        AssertUnresolved(result, 1, 2);
        Assert.Equal(0, result.Aggregates[3].EpisodePlays);
    }

    [Fact]
    public async Task ShowGuidsNamingTwoSeriesStayUnresolved()
    {
        // TVDb names series 1 and TMDb names series 2: the strict rules resolve neither.
        var result = await Watch(StaleHistory(), new(), PlexWithShow("tvdb://101", "tmdb://202"))
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1, 2);
    }

    [Fact]
    public async Task ConflictingShowGuidsBoundEverySeriesTheyName()
    {
        // Two TVDb IDs resolve nothing; series 2 is named by Plex though not by the title, so it must not get zero plays.
        var result = await Watch(StaleHistory(), new(), PlexWithShow("tvdb://101", "tvdb://102"))
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2), TvTestData.Input(3)], new(), TvTestData.Now);

        AssertUnresolved(result, 1, 2);
        Assert.Equal(0, result.Aggregates[3].EpisodePlays);
    }

    [Fact]
    public async Task ConflictingShowGuidsAlsoBoundSeriesWithNothingToCompare()
    {
        // Two IMDb IDs resolve nothing; a series with no IMDb ID could still be the show, so it must not get zero plays.
        var noImdb = TvTestData.Input(3) with
        {
            Identity = new(3, 103, 203, null),
        };

        var result = await Watch(StaleHistory(), new(), PlexWithShow("imdb://tt8000001", "imdb://tt8000002"))
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2), noImdb], new(), TvTestData.Now);

        AssertUnresolved(result, 1, 3);
        Assert.Equal(0, result.Aggregates[2].EpisodePlays);
    }

    [Fact]
    public async Task TwoEpisodesForOneGuidAreNotTrusted()
    {
        var plex = PlexWithShow("tvdb://101", "tmdb://201");

        // An ignored filter returns arbitrary episodes; two matches never resolve, whatever their parents.
        plex.Episodes[EpisodeGuid] = [new(EpisodeGuid, "episode", CurrentKey), new(EpisodeGuid, "episode", 778)];

        var result = await Watch(StaleHistory(), new(), plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1);
        Assert.Equal(0, plex.ShowCalls);
    }

    [Theory]
    [InlineData("plex://episode/5d9c0000000000000000ffff", "episode")]
    [InlineData(EpisodeGuid, "movie")]
    public async Task OneItemThatIsNotTheRequestedEpisodeIsNotTrusted(string returnedGuid, string returnedType)
    {
        var plex = PlexWithShow("tvdb://101", "tmdb://201");
        plex.Episodes[EpisodeGuid] = [new(returnedGuid, returnedType, CurrentKey)];

        var result = await Watch(StaleHistory(), new(), plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1);
        Assert.Equal(0, plex.ShowCalls);
    }

    [Fact]
    public async Task ParentThatIsNotAShowIsNotTrusted()
    {
        var plex = PlexWithShow();
        plex.Shows[CurrentKey] = new(CurrentKey, "season", ["tvdb://101", "tmdb://201"]);

        var result = await Watch(StaleHistory(), new(), plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1);
    }

    [Fact]
    public async Task PlexErrorLeavesTheSeriesUnresolved()
    {
        var plex = PlexWithShow("tvdb://101", "tmdb://201");
        plex.Failure = new HttpRequestException("Synthetic Plex failure.");

        var result = await Watch(StaleHistory(), new(), plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1);
    }

    [Fact]
    public async Task HttpClientTimeoutLeavesTheSeriesUnresolvedInsteadOfCancellingTheRun()
    {
        var plex = PlexWithShow("tvdb://101", "tmdb://201");

        // HttpClient reports its own timeout as a cancellation the caller did not ask for.
        plex.FindFailure = new TaskCanceledException("Synthetic HttpClient timeout.", new TimeoutException());

        var result = await Watch(StaleHistory(), new(), plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1);
    }

    [Fact]
    public async Task LookupTimeoutIsAFailedResult()
    {
        var plex = PlexWithShow("tvdb://101", "tmdb://201");
        plex.WaitForCancellation = true;

        var results = await new TvPlexShowLookup(plex)
            {
                LookupTimeout = TimeSpan.FromMilliseconds(50),
            }
            .LookupAsync(new Dictionary<int, IReadOnlyList<string>>
                {
                    [StaleKey] = [EpisodeGuid],
                },
                CancellationToken.None);

        Assert.Equal(TvPlexLookupOutcome.Failed, results[StaleKey].Outcome);
    }

    [Fact]
    public async Task CallerCancellationStillCancelsTheRun()
    {
        var plex = PlexWithShow("tvdb://101", "tmdb://201");
        plex.WaitForCancellation = true;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Watch(StaleHistory(), new(), plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now, cancellation.Token));
    }

    [Fact]
    public async Task RepeatedFailuresStopFurtherLookups()
    {
        var plex = new TvPlexClient
        {
            FindFailure = new HttpRequestException("Synthetic Plex failure."),
        };

        var keys = Enumerable
            .Range(1, 12)
            .ToDictionary(k => k, IReadOnlyList<string> (k) => [$"plex://episode/{k:D24}"]);

        var results = await new TvPlexShowLookup(plex).LookupAsync(keys, CancellationToken.None);

        Assert.All(results.Values, r => Assert.Equal(TvPlexLookupOutcome.Failed, r.Outcome));
        Assert.Equal(12, results.Count);

        // At most MaxConcurrency lookups can start after the limit is reached by others still in flight.
        Assert.InRange(plex.FindCalls.Count,
            TvPlexShowLookup.MaxConsecutiveFailures,
            TvPlexShowLookup.MaxConsecutiveFailures + TvPlexShowLookup.MaxConcurrency);
    }

    [Fact]
    public async Task WithoutPlexTheTitleStillOnlyBoundsTheSeries()
    {
        var result = await Watch(StaleHistory(), new(), null)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1);
    }

    [Fact]
    public async Task HistoryWithoutPlexEpisodeGuidsMakesNoPlexCall()
    {
        var plex = PlexWithShow("tvdb://101", "tmdb://201");

        var result = await Watch(StaleHistory(TvTestData.Row(1, StaleKey, guid: "com.plexapp.agents.none://1",
                    grandparentTitle: TvTestData.Input()
                        .Title)),
                new(),
                plex)
            .GatherAsync([TvTestData.Input(), TvTestData.Input(2)], new(), TvTestData.Now);

        AssertUnresolved(result, 1);
        Assert.Equal(0, plex.Calls);
    }

    [Fact]
    public void EpisodeGuidsAreDistinctMostRecentFirstAndBounded()
    {
        var guids = TvPlexShowLookup.EpisodeGuids([
            TvTestData.Row(1, daysAgo: 5, guid: "plex://episode/aaa"),
            TvTestData.Row(2, daysAgo: 1, guid: "plex://episode/bbb?lang=en"),
            TvTestData.Row(3, daysAgo: 2, guid: "plex://episode/bbb"),
            TvTestData.Row(4, daysAgo: 3, guid: "plex://episode/c/d"),
            TvTestData.Row(5, daysAgo: 4, guid: "plex://show/eee"),
            TvTestData.Row(6, daysAgo: 6, guid: "plex://episode/fff"),
        ]);

        Assert.Equal(["plex://episode/bbb", "plex://episode/aaa"], guids);
    }

    private static void AssertUnresolved(TvWatchResult result, params int[] bounded)
    {
        foreach (var id in bounded)
        {
            Assert.False(result.Aggregates.ContainsKey(id));
            Assert.Equal("watch-identity-unresolved", Assert.Single(result.Findings[id]).Code);
        }

        Assert.Equal(bounded.Order(), result.Findings.Keys.Order());
        Assert.Contains(result.Failures, f => f.ErrorMessage!.Contains("unresolved", StringComparison.Ordinal));
    }
}

internal sealed class TvPlexClient : IPlexClient
{
    private int calls;

    public List<string> Sections { get; } = ["2"];

    public Dictionary<string, IReadOnlyList<PlexEpisodeMatch>> Episodes { get; } = [];

    public Dictionary<int, PlexShowGuids> Shows { get; } = [];

    /// <summary>When set, every call fails with it.</summary>
    public Exception? Failure { get; set; }

    /// <summary>When set, every episode search fails with it.</summary>
    public Exception? FindFailure { get; set; }

    /// <summary>When set, every episode search waits until it is cancelled.</summary>
    public bool WaitForCancellation { get; set; }

    public int Calls => Volatile.Read(ref calls);

    public ConcurrentQueue<(string Section, string Guid)> FindCallQueue { get; } = new();

    public IReadOnlyList<(string Section, string Guid)> FindCalls => FindCallQueue.ToArray();

    private int showCalls;

    public int ShowCalls => Volatile.Read(ref showCalls);

    public Task<PlexIdentity> GetIdentityAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> GetShowSectionKeysAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);

        return Failure is null
            ? Task.FromResult<IReadOnlyList<string>>(Sections)
            : Task.FromException<IReadOnlyList<string>>(Failure);
    }

    public async Task<IReadOnlyList<PlexEpisodeMatch>> FindEpisodesByGuidAsync(
        string sectionKey,
        string episodeGuid,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);
        FindCallQueue.Enqueue((sectionKey, episodeGuid));

        if (WaitForCancellation)
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        if ((Failure ?? FindFailure) is { } failure)
            throw failure;

        return Episodes.GetValueOrDefault(episodeGuid) ?? [];
    }

    public Task<IReadOnlyList<string>> GetMovieSectionKeysAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<PlexMovieMatch>> FindMoviesByGuidAsync(
        string sectionKey,
        string movieGuid,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<PlexShowGuids> GetShowGuidsAsync(int ratingKey, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref calls);
        Interlocked.Increment(ref showCalls);

        if (Failure is not null)
            return Task.FromException<PlexShowGuids>(Failure);

        return Shows.TryGetValue(ratingKey, out var show)
            ? Task.FromResult(show)
            : Task.FromException<PlexShowGuids>(new HttpRequestException("Synthetic Plex 404."));
    }
}
