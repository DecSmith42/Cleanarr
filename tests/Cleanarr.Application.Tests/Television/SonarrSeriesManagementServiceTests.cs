using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Domain.Time;
using Cleanarr.Sonarr;
using Microsoft.Extensions.Logging.Abstractions;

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
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsChangedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tvdbId: 999)];

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.IdentityChanged, entry.Outcome);
        Assert.Equal(TvTestData.Item().Title, entry.Title);
    }

    [Fact]
    public async Task DeleteSeriesAsync_RejectsMissingStableIdentity()
    {
        var harness = new Harness();

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, null, null, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.IdentityChanged, entry.Outcome);
        Assert.Null(entry.TvdbId);
        Assert.Null(entry.TmdbId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_AuditsTheDeletionWithItsRankingContext()
    {
        var harness = new Harness();
        var ranked = RankedItem();

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.Bulk);

        var entry = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Series, entry.MediaKind);
        Assert.Equal(DeletionTrigger.Bulk, entry.Trigger);
        Assert.Equal(7, entry.ManagerId);
        Assert.Equal(101, entry.TvdbId);
        Assert.Equal(201, entry.TmdbId);
        Assert.Equal(ranked.Title, entry.Title);
        Assert.True(entry.DeleteRequestSent);
        Assert.Equal(Now, entry.AttemptedUtc);

        Assert.Equal((await harness.Stores.GetCurrentAsync()).PolicyVersion, entry.RevalidationPolicyVersion);

        var ranking = Assert.IsType<DeletionAuditRanking>(entry.Ranking);
        Assert.Equal(harness.LatestRunId, ranking.RunId);
        Assert.Equal(ranked.PolicyVersion, ranking.PolicyVersion);
        Assert.Equal(ranked.TotalScore, ranking.TotalScore);
        Assert.NotEmpty(ranking.Contributions);

        Assert.Equal(ranked.Contributions.Select(c => (c.RuleId, c.WeightedValue)),
            ranking.Contributions.Select(c => (c.RuleId, c.WeightedValue)));
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheSeriesIsNotRanked_AuditsTheSonarrTitleWithoutRankingContext()
    {
        var harness = new Harness();
        harness.SetRankedItem(null);

        await AssertRefusedAsync(harness);

        var entry = harness.Audit.Single();
        Assert.Equal("Synthetic", entry.Title);
        Assert.Null(entry.Ranking);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheAuditEntryCannotBeSaved_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Audit.AddFailure = _ => new IOException("Disk full.");

        await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSonarrHasNoTmdbId_AcceptsTheMetadataResolvedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tmdbId: null)];

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenSonarrHasNoTvdbId_AcceptsTheMetadataResolvedIdentity()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tvdbId: null)];

        await harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);
    }

    [Fact]
    public async Task DeleteSeriesAsync_WhenTheResolvedTmdbIdentityChanged_DoesNotDelete()
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(tmdbId: null)];

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => harness
            .CreateService()
            .DeleteSeriesAsync(7, 101, 999, DeletionTrigger.SingleRow));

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
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow);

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
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.NotEmpty(exception.Reasons);

        var audit = harness.Audit.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, audit.Outcome);
        Assert.Equal(exception.Reasons, audit.RefusalReasons);
        Assert.False(audit.DeleteRequestSent);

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

        public Guid LatestRunId { get; private set; }

        public void SetRankedItem(TvRankingItem? item)
        {
            var runId = LatestRunId = Guid.NewGuid();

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

        public MemoryDeletionAuditStore Audit { get; } = new();

        public FakeSeerrRequestHistoryProvider Seerr { get; } = new();

        public SonarrSeriesManagementService CreateService() =>
            new(Sonarr,
                new SonarrInventoryProvider(Sonarr),
                new TvMetadataProvider(Tmdb, Stores),
                Stores,
                Stores,
                Stores,
                Seerr,
                new FrozenClock(Now),
                new DeletionAuditor(Audit,
                    new AllowingDeletionSessionGate(),
                    new DeletionTargetLocks(),
                    new LiveDeletionAttempts(),
                    new FrozenClock(Now),
                    NullLogger<DeletionAuditor>.Instance));
    }
}
