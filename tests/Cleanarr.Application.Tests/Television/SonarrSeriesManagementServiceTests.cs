using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Time;
using Cleanarr.Sonarr;

namespace Cleanarr.Application.Tests.Television;

public sealed class SonarrSeriesManagementServiceTests
{
    private static DateTimeOffset Now => TvTestData.Now;

    [Fact]
    public async Task DeleteSeriesAsync_WhenStillEligibleAndUnprotected_Deletes()
    {
        var harness = new Harness();

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsChangedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tvdbId: 999)];

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsMissingStableIdentity()
    {
        var harness = new Harness();

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, null, null));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSonarrHasNoTmdbId_AcceptsTheMetadataResolvedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tmdbId: null)];

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSonarrHasNoTvdbId_AcceptsTheMetadataResolvedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tvdbId: null)];

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheResolvedTmdbIdentityChanged_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tmdbId: null)];

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 999));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSeriesIsContinuing_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(status: "continuing")];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("continuing-series", exception.Message);
    }

    [Theory]
    [InlineData(TvProtectionKind.Series, 101, null)]
    [InlineData(TvProtectionKind.Manual, 7, null)]
    [InlineData(TvProtectionKind.Person, 6, TvCreditRole.Cast)]
    [InlineData(TvProtectionKind.Company, 8, null)]
    [InlineData(TvProtectionKind.SonarrTag, 5, null)]
    public async Task DeleteSeriesAsync_WhenAnActiveRuleNowProtectsTheSeries_Refuses(
        TvProtectionKind kind,
        int externalId,
        TvCreditRole? role)
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tags: [5])];

        harness.Stores.Protections.Add(new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            ExternalId = externalId,
            Role = role,
            DisplayLabel = "Synthetic rule",
            IsActive = true,
        });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains($"protected-{kind.ToString().ToLowerInvariant()}", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenAnEpisodeAiredRecently_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Episodes = [Episode(airedUtc: Now.AddDays(-2))];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("latest-airing-grace", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheEpisodeFileInventoryIsInconsistent_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Files = [];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("sonarr-series-incomplete", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTmdbMetadataCannotVerifyTheIdentity_Refuses()
    {
        var harness = new Harness();

        harness.Tmdb.ExternalIds = new()
        {
            Id = 202,
            TvdbId = 101,
        };

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("tmdb-tv-unavailable", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheCurrentPolicyNoLongerProtectsContinuingSeries_Deletes()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(status: "continuing")];

        harness.Stores.Policy = new()
        {
            ProtectContinuingSeries = false,
        };

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSeriesIsMissingFromTheLatestTvRanking_Refuses()
    {
        var harness = new Harness();
        harness.SetRankedItem(null);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("ranking-missing", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenRankingFoundEpisodeHistoryUnavailable_Refuses()
    {
        var harness = new Harness();

        harness.SetRankedItem(RankedItem() with
        {
            EpisodePlays = null,
            DistinctViewers = null,
            WatchAsOfUtc = null,
            WatchWindowStartUtc = null,
            EligibilityFindings = [new("watch-history-unavailable", "Complete TV episode history is unavailable.")],
        });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("watch-history-unavailable", exception.Message);
        Assert.Contains("watch-stale", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenNoTvRankingHasCompleted_Refuses()
    {
        var harness = new Harness();
        harness.Stores.Runs.Clear();
        harness.Stores.Snapshots.Clear();

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("ranking-missing", exception.Message);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(1)]
    public async Task DeleteSeriesAsync_WhenRankingWatchDataIsStaleOrFutureDated_Refuses(int watchAgeOffsetDays)
    {
        var harness = new Harness();

        harness.SetRankedItem(RankedItem() with
        {
            WatchAsOfUtc = Now.AddDays(watchAgeOffsetDays),
        });

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("watch-stale", exception.Message);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenAnotherSonarrSeriesSharesTheIdentity_Refuses()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(), Series(id: 8)];

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains("identity-ambiguous", exception.Message);
    }

    private static async Task<DeletionRefusedException> AssertRefusedAsync(Harness harness)
    {
        var exception = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.NotEmpty(exception.Reasons);

        return exception;
    }

    private static SonarrSeries Series(
        int id = 7,
        int? tvdbId = 101,
        int? tmdbId = 201,
        string status = "ended",
        IReadOnlyList<int>? tags = null) =>
        new()
        {
            Id = id,
            Title = "Synthetic",
            Status = status,
            TvdbId = tvdbId,
            TmdbId = tmdbId,
            Added = Now.AddYears(-2),
            Tags = tags ?? [],
        };

    private static SonarrEpisode Episode(DateTimeOffset? airedUtc = null) =>
        new()
        {
            Id = 1,
            SeriesId = 7,
            SeasonNumber = 1,
            EpisodeNumber = 1,
            AirDateUtc = airedUtc ?? Now.AddYears(-1),
            EpisodeFileId = 10,
            HasFile = true,
        };

    /// <summary>The series' item in the latest completed TV ranking, with fresh zero-play watch data.</summary>
    private static TvRankingItem RankedItem() =>
        TvTestData.Item() with
        {
            SonarrId = 7,
        };

    private sealed class Harness
    {
        public Harness() =>
            SetRankedItem(RankedItem());

        public void SetRankedItem(TvRankingItem? item)
        {
            var runId = Guid.NewGuid();

            Stores.Runs.Add(new()
            {
                RunId = runId,
                StartedUtc = Now.AddHours(-1),
                Status = RankingRunStatus.Completed,
                PolicyVersion = 1,
                Failures = [],
            });

            Stores.Snapshots[runId] = item is null
                ? []
                : [item];
        }

        public TvSonarrClient Sonarr { get; } = new()
        {
            Series = [Series()],
            Episodes = [Episode()],
            Files =
            [
                new()
                {
                    Id = 10,
                    SeriesId = 7,
                    Size = 1_000,
                    DateAdded = Now.AddYears(-1),
                },
            ],
        };

        public TvTmdbClient Tmdb { get; } = new();

        public TvMemoryStores Stores { get; } = new();

        public SonarrSeriesManagementService CreateService() =>
            new(Sonarr,
                new SonarrInventoryProvider(Sonarr),
                new TvMetadataProvider(Tmdb, Stores),
                Stores,
                Stores,
                Stores,
                new FrozenClock(Now));
    }
}
