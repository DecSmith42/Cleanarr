using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Requests;

namespace Cleanarr.Application.Tests.Television;

/// <summary>
///     Season deletion with <see cref="TvSeasonPolicySettings.SeasonCandidatesInActiveSeries" /> on (design 06 D14).
///     Revalidation evaluates the same season findings ranking does, under the current policy: the continuing veto and
///     the series-wide graces stop refusing a season, the season graces, <c>season-latest</c> and
///     <c>season-has-unaired</c> refuse instead, and every explicit rule and Seerr request still refuses. Season 2 is the
///     latest regular season of the fixture.
/// </summary>
public sealed partial class SonarrSeasonManagementServiceTests
{
    private static Harness ActiveSeriesHarness(bool modeOn = true)
    {
        var harness = new Harness();
        harness.Sonarr.Series = [Series(status: "continuing")];

        harness.Stores.Policy = harness.Stores.Policy with
        {
            Season = harness.Stores.Policy.Season with
            {
                SeasonCandidatesInActiveSeries = modeOn,
            },
        };

        return harness;
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_DeletesAnOldSeasonOfAContinuingSeries()
    {
        var harness = ActiveSeriesHarness();

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(SeasonOneFiles, harness.Sonarr.DeleteRequests);
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOff_StillRefusesAContinuingSeries()
    {
        var harness = ActiveSeriesHarness(false);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("continuing-series:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_RefusesTheLatestSeason()
    {
        var harness = ActiveSeriesHarness();

        var exception = await AssertRefusedAsync(harness,
            Request() with
            {
                SeasonNumber = 2,
                ConfirmedFileIds = [20, 21],
            });

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-latest:", StringComparison.Ordinal));
        Assert.DoesNotContain(exception.Reasons, reason => reason.StartsWith("continuing-series:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(null)]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_RefusesASeasonWithAnUnairedOrUndatedEpisode(int? days)
    {
        var harness = ActiveSeriesHarness();

        // Episode 5 of season 1 has no file, so the series storage and addition checks are unaffected.
        harness.Sonarr.Episodes.Single(episode => episode.Id == 5).AirDateUtc = days is { } d
            ? Now.AddDays(d)
            : null;

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-has-unaired:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_ReplacesTheSeriesWideAiringGraceWithTheSeasonGrace()
    {
        var harness = ActiveSeriesHarness();
        harness.Sonarr.Episodes.Single(episode => episode.Id == 1).AirDateUtc = Now.AddDays(-5);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-airing-grace:", StringComparison.Ordinal));
        Assert.DoesNotContain(exception.Reasons, reason => reason.StartsWith("latest-airing-grace:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_IgnoresARecentAdditionToAnotherSeason()
    {
        var harness = ActiveSeriesHarness();
        harness.Sonarr.Files.Single(file => file.Id == 21).DateAdded = Now.AddDays(-5);

        var result = await harness
            .CreateService()
            .DeleteSeasonAsync(Request());

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_RefusesARecentAdditionToThisSeason()
    {
        var harness = ActiveSeriesHarness();
        harness.Sonarr.Files.Single(file => file.Id == 10).DateAdded = Now.AddDays(-5);

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("season-addition-grace:", StringComparison.Ordinal));
        Assert.DoesNotContain(exception.Reasons, reason => reason.StartsWith("latest-addition-grace:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(TvProtectionKind.Series, 101, null)]
    [InlineData(TvProtectionKind.Manual, 7, null)]
    [InlineData(TvProtectionKind.Person, 6, TvCreditRole.Cast)]
    [InlineData(TvProtectionKind.Company, 8, null)]
    [InlineData(TvProtectionKind.SonarrTag, 5, null)]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_StillRefusesEveryExplicitSeriesRule(
        TvProtectionKind kind,
        int externalId,
        TvCreditRole? role)
    {
        var harness = ActiveSeriesHarness();
        harness.Sonarr.Series = [Series(status: "continuing", tags: [5])];
        harness.Stores.Protections.Add(Rule(kind, externalId, role: role));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith($"protected-{kind.ToString().ToLowerInvariant()}:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_StillRefusesASeasonRuleForThisSeason()
    {
        var harness = ActiveSeriesHarness();
        harness.Stores.Protections.Add(Rule(TvProtectionKind.Season, 101, 1));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("protected-season:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeasonAsync_ActiveSeriesModeOn_StillRefusesARecentSeerrRequest()
    {
        var harness = ActiveSeriesHarness();
        harness.Seerr.IsConfigured = true;

        harness.Stores.Policy = harness.Stores.Policy with
        {
            ProtectRecentlyRequestedSeries = true,
        };

        harness.Seerr.Requests.Add(FakeSeerrRequestHistoryProvider.Tv(1, 201, 101, Now.AddDays(-1)));

        var exception = await AssertRefusedAsync(harness);

        Assert.Contains(exception.Reasons,
            reason => reason.StartsWith("recently-requested: Requested in Seerr on", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteSeriesAsync_ActiveSeriesModeOn_StillRefusesTheContinuingSeries()
    {
        var harness = ActiveSeriesHarness();

        var exception = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateSeriesService()
            .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));

        Assert.Contains(exception.Reasons, reason => reason.StartsWith("continuing-series:", StringComparison.Ordinal));
        Assert.Empty(harness.Sonarr.Writes);
    }
}
