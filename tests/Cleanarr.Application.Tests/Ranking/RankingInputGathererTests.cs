using System.Net;
using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Tmdb;
using Cleanarr.Application.Watch;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Radarr;

namespace Cleanarr.Application.Tests.Ranking;

public sealed class RankingInputGathererTests
{
    [Fact]
    public async Task GatherAsync_WithDebugLimit_OnlyEnrichesTheLimitedInventory()
    {
        var inventory = new FakeInventory([Movie(1, 101), Movie(2, 102), Movie(3, 103)]);
        var metadata = new FakeMetadataProvider();

        var gatherer = new RankingInputGatherer(inventory,
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            metadata,
            2);

        var result = await gatherer.GatherAsync(Policy(), DateTimeOffset.UtcNow);

        Assert.True(result.InventoryAvailable);
        Assert.Equal([101, 102], result.Candidates.Select(c => c.Input!.Identity.TmdbId));
        Assert.Equal([101, 102], metadata.RequestedMovieIds);
    }

    [Fact]
    public async Task GatherAsync_WithEnabledListProtection_MapsMembershipAndTimestamp()
    {
        var asOfUtc = new DateTimeOffset(2026, 8, 3, 12, 0, 0, TimeSpan.Zero);

        var lists = new FakeImportListProvider(new HashSet<int>
        {
            102,
        });

        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)], lists);

        var result = await gatherer.GatherAsync(Policy(), asOfUtc);

        Assert.Empty(result.Failures);
        Assert.False(result.Candidates[0].Input!.IsOnRadarrImportList);
        Assert.True(result.Candidates[1].Input!.IsOnRadarrImportList);

        Assert.All(result.Candidates,
            candidate => Assert.Equal(asOfUtc,
                candidate.SourceDataTimestamps[RankingInputGatherer.SourceNames.RadarrImportLists]));

        Assert.Equal(1, lists.CallCount);
    }

    [Fact]
    public async Task GatherAsync_WhenListLookupFails_RecordsFailureAndLeavesMembershipUnknown()
    {
        var lists = new FakeImportListProvider(new HashSet<int>(),
            new HttpRequestException("List lookup unavailable."));

        var gatherer = CreateGatherer([Movie(1, 101), Movie(2, 102)], lists);

        var result = await gatherer.GatherAsync(Policy(), DateTimeOffset.UtcNow);

        Assert.True(result.InventoryAvailable);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.RadarrImportLists, failure.Source);

        Assert.All(result.Candidates,
            candidate =>
            {
                Assert.Null(candidate.Input!.IsOnRadarrImportList);
                Assert.Null(candidate.SourceDataTimestamps[RankingInputGatherer.SourceNames.RadarrImportLists]);
            });
    }

    [Fact]
    public async Task GatherAsync_WhenTmdbReturnsUnauthorized_RecordsFailureAndSkipsRemainingMetadataRequests()
    {
        var metadata = new FakeMetadataProvider
        {
            Failure = new HttpRequestException("TMDb returned HTTP status 401 (Unauthorized).",
                null,
                HttpStatusCode.Unauthorized),
        };

        var gatherer = new RankingInputGatherer(new FakeInventory([Movie(1, 101), Movie(2, 102), Movie(3, 103)]),
            new FakeImportListProvider(new HashSet<int>()),
            new FakeWatchAggregator(),
            metadata);

        var result = await gatherer.GatherAsync(Policy(), DateTimeOffset.UtcNow);

        Assert.True(result.InventoryAvailable);
        Assert.Equal(3, result.Candidates.Count);
        Assert.Equal([101], metadata.RequestedMovieIds);
        Assert.All(result.Candidates, candidate => Assert.Null(candidate.Input!.Credits));
        var failure = Assert.Single(result.Failures);
        Assert.Equal(RankingInputGatherer.SourceNames.Tmdb, failure.Source);
        Assert.Contains("401", failure.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GatherAsync_WithListProtectionDisabled_SkipsLookupAndListTimestamp()
    {
        var lists = new FakeImportListProvider(new HashSet<int>
            {
                101,
            },
            new HttpRequestException("Must not be called."));

        var gatherer = CreateGatherer([Movie(1, 101)], lists);

        var result = await gatherer.GatherAsync(Policy(false), DateTimeOffset.UtcNow);

        Assert.Empty(result.Failures);

        Assert.Null(Assert.Single(result.Candidates)
            .Input!.IsOnRadarrImportList);

        Assert.DoesNotContain(RankingInputGatherer.SourceNames.RadarrImportLists,
            result.Candidates[0].SourceDataTimestamps.Keys);

        Assert.Equal(0, lists.CallCount);
    }

    [Fact]
    public void CleanarrApplicationOptions_RejectsNonPositiveDebugLimit()
    {
        var options = new CleanarrApplicationOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.DebugItemLimit = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.DebugItemLimit = -1);
    }

    [Fact]
    public void CleanarrApplicationOptions_RejectsNonPositiveTmdbCacheFreshness()
    {
        var options = new CleanarrApplicationOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.TmdbMetadataCacheFreshnessThreshold = TimeSpan.Zero);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            options.TmdbMetadataCacheFreshnessThreshold = TimeSpan.FromDays(-1));
    }

    private static RankingInputGatherer CreateGatherer(
        IReadOnlyList<RadarrMovie> movies,
        IRadarrImportListProvider importLists) =>
        new(new FakeInventory(movies), importLists, new FakeWatchAggregator(), new FakeMetadataProvider());

    private static RadarrMovie Movie(int id, int tmdbId) =>
        new()
        {
            Id = id,
            Title = $"Movie {id}",
            TmdbId = tmdbId,
        };

    private static ScoringPolicyContext Policy(bool protectRadarrListMovies = true) =>
        new()
        {
            ProtectRadarrListMovies = protectRadarrListMovies,
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.Zero,
            WatchLookbackWindow = TimeSpan.FromDays(30),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.Zero,
            FreeSpaceBufferBytes = 0,
        };

    private sealed class FakeInventory(IReadOnlyList<RadarrMovie> movies) : IRadarrInventoryProvider
    {
        public Task<IReadOnlyList<RadarrMovie>> GetMoviesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(movies);
    }

    private sealed class FakeWatchAggregator : ITautulliWatchAggregator
    {
        public Task<IReadOnlyDictionary<int, MovieWatchAggregate>> AggregateAsync(
            ScoringPolicyContext policy,
            DateTimeOffset asOfUtc,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<int, MovieWatchAggregate>>(new Dictionary<int, MovieWatchAggregate>());
    }

    private sealed class FakeImportListProvider(IReadOnlySet<int> tmdbIds, Exception? exception = null)
        : IRadarrImportListProvider
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlySet<int>> GetListedTmdbIdsAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;

            return exception is null
                ? Task.FromResult(tmdbIds)
                : Task.FromException<IReadOnlySet<int>>(exception);
        }
    }

    private sealed class FakeMetadataProvider : ITmdbMovieMetadataProvider
    {
        public Exception? Failure { get; init; }

        public List<int> RequestedMovieIds { get; } = [];

        public Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default)
        {
            RequestedMovieIds.Add(tmdbMovieId);

            if (Failure is not null)
                return Task.FromException<MovieCredits>(Failure);

            return Task.FromResult(new MovieCredits
            {
                People = [],
                ProductionCompanyTmdbIds = [],
            });
        }
    }
}
