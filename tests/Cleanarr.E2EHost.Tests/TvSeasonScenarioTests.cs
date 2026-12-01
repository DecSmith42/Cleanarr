using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Sonarr;

namespace Cleanarr.E2EHost.Tests;

/// <summary>Review-only season ranking (design 06 PR 2) against the synthetic scenario data.</summary>
public sealed class TvSeasonScenarioTests
{
    [Fact]
    public async Task Populated_RanksEverySeasonOfEverySeries()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var overview = await GetOverviewAsync(host);
        var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());

        Assert.Equal(SeriesFixture.SeriesCount, overview.Snapshots.Count);

        Assert.Equal(overview
                .Snapshots
                .Select(s => s.SonarrId)
                .Order(),
            overview
                .Seasons
                .Keys
                .Order());

        foreach (var series in overview.Snapshots)
        {
            var expected = (await sonarr.GetEpisodesAsync(series.SonarrId))
                .Select(e => e.SeasonNumber)
                .Distinct()
                .Order();

            Assert.Equal(expected, overview.Seasons[series.SonarrId].Select(s => s.SeasonNumber));

            Assert.All(overview.Seasons[series.SonarrId],
                season =>
                {
                    Assert.Equal(series.SonarrId, season.SonarrId);
                    Assert.Equal(series.TvdbId, season.SeriesTvdbId);
                });
        }

        Assert.NotNull(overview.LatestRun?.SeasonDiagnostics);
    }

    [Fact]
    public async Task Populated_ProtectsSpecialsAndAttributesBaselinePlaysToSeasons()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var overview = await GetOverviewAsync(host);

        foreach (var seasons in overview.Seasons.Values)
        {
            var specials = Assert.Single(seasons, s => s.SeasonNumber == 0);
            Assert.True(specials.IsProtected);
            Assert.False(specials.CanRecommend);
            Assert.Contains(specials.ProtectionFindings, f => f.Code == SeasonFindingCodes.SpecialsProtected);
        }

        // Numbering agrees for both baseline Plex show keys, so each season has its own plays.
        var baseline = overview.Seasons[SeriesFixture.BaselineId];
        Assert.Equal([1, 2, 1], baseline.Select(s => s.EpisodePlays));
        Assert.Equal([1, 2, 1], baseline.Select(s => s.DistinctViewers));

        Assert.All(baseline,
            season =>
            {
                Assert.DoesNotContain(season.EligibilityFindings, f => f.Code.StartsWith("watch-season-"));
                Assert.DoesNotContain(season.EligibilityFindings, f => f.Code == SeasonFindingCodes.WatchUnavailable);

                Assert.DoesNotContain(season.EligibilityFindings,
                    f => f.Code == SeasonFindingCodes.SeriesTypeUnsupported);
            });

        // A series with no in-window rows has zero plays in every season, never unknown.
        Assert.All(overview.Seasons[SeriesFixture.UnwatchedId],
            season =>
            {
                Assert.Equal(0, season.EpisodePlays);
                Assert.Null(season.LastWatchedUtc);
            });

        Assert.Contains(baseline, s => s.CanRecommend);
    }

    [Fact]
    public async Task Populated_CrossSeasonFileBlocksBothSeasonsAndIsOwnedByNeither()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var overview = await GetOverviewAsync(host);
        var seasons = overview.Seasons[SeriesFixture.CrossSeasonId];
        var shared = SeriesFixture.CrossSeasonId * 10 + 1;

        foreach (var number in new[] { 1, 2 })
        {
            var season = Assert.Single(seasons, s => s.SeasonNumber == number);
            Assert.Contains(season.EligibilityFindings, f => f.Code == SeasonFindingCodes.FileSpansSeasons);
            Assert.DoesNotContain(season.Files, f => f.EpisodeFileId == shared);
            Assert.Contains(season.Episodes, e => e.EpisodeFileId == shared);
            Assert.False(season.CanRecommend);
        }

        Assert.Equal(2_000_000_000, Assert.Single(seasons, s => s.SeasonNumber == 1).StoredBytes);
        Assert.Equal(2_500_000_000, Assert.Single(seasons, s => s.SeasonNumber == 2).StoredBytes);

        Assert.DoesNotContain(Assert.Single(seasons, s => s.SeasonNumber == 0).EligibilityFindings,
            f => f.Code == SeasonFindingCodes.FileSpansSeasons);

        var series = Assert.Single(overview.Snapshots, s => s.SonarrId == SeriesFixture.CrossSeasonId);
        Assert.Equal(8_500_000_000, series.StoredBytes);
        Assert.DoesNotContain(series.EligibilityFindings, f => f.Code.StartsWith("season-"));
    }

    [Fact]
    public async Task Populated_NumberingMismatchBlocksEverySeasonButNotTheSeriesRow()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var overview = await GetOverviewAsync(host);

        Assert.All(overview.Seasons[SeriesFixture.NumberingMismatchId],
            season =>
            {
                var finding = Assert.Single(season.EligibilityFindings,
                    f => f.Code == SeasonFindingCodes.WatchSeasonNumberingUnverified);

                Assert.Contains("could not be matched", finding.Message);
                Assert.Contains(season.EligibilityFindings, f => f.Code == SeasonFindingCodes.WatchUnavailable);
                Assert.Null(season.EpisodePlays);
                Assert.Null(season.DistinctViewers);
                Assert.False(season.CanRecommend);
            });

        var series = Assert.Single(overview.Snapshots, s => s.SonarrId == SeriesFixture.NumberingMismatchId);
        Assert.Equal(1, series.EpisodePlays);
        Assert.Equal(1, series.DistinctViewers);

        Assert.DoesNotContain(series
                .EligibilityFindings
                .Concat(series.ProtectionFindings)
                .Concat(series.ScoringFindings),
            f => f.Code.StartsWith("watch-season-") || f.Code.StartsWith("season-"));

        // The series is protected only because it is continuing.
        Assert.True(series.IsProtected);
        Assert.False(series.CanRecommend);

        // No other series has the numbering finding.
        Assert.All(overview.Seasons.Where(p => p.Key != SeriesFixture.NumberingMismatchId),
            pair => Assert.All(pair.Value,
                season => Assert.DoesNotContain(season.EligibilityFindings,
                    f => f.Code == SeasonFindingCodes.WatchSeasonNumberingUnverified)));
    }

    [Fact]
    public async Task Populated_OwnedSeasonBytesPlusSharedBytesEqualSeriesBytes()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var overview = await GetOverviewAsync(host);
        var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());

        foreach (var series in overview.Snapshots)
        {
            var seasons = overview.Seasons[series.SonarrId];
            var sizes = (await sonarr.GetEpisodeFilesAsync(series.SonarrId)).ToDictionary(f => f.Id, f => f.Size);

            var owned = seasons
                .SelectMany(s => s.Files)
                .ToArray();

            // Each file is owned by at most one season, at the size Sonarr reports.
            Assert.Equal(owned.Length,
                owned
                    .Select(f => f.EpisodeFileId)
                    .Distinct()
                    .Count());

            Assert.All(owned, f => Assert.Equal(sizes[f.EpisodeFileId], f.SizeBytes));
            Assert.All(seasons, s => Assert.Equal(s.Files.Sum(f => f.SizeBytes), s.StoredBytes));

            // Shared files are those an episode references but no season owns; each is counted once.
            var sharedBytes = seasons
                .SelectMany(s => s.Episodes)
                .Where(e => e.EpisodeFileId is > 0)
                .Select(e => e.EpisodeFileId!.Value)
                .Distinct()
                .Where(id => owned.All(f => f.EpisodeFileId != id))
                .Sum(id => sizes[id]);

            Assert.Equal(series.StoredBytes, seasons.Sum(s => s.StoredBytes) + sharedBytes);

            Assert.Equal(series.SonarrId == SeriesFixture.CrossSeasonId
                    ? 3_000_000_000
                    : 0,
                sharedBytes);
        }
    }

    [Fact]
    public async Task Empty_DefaultPolicyHasSeasonCandidatesOffAndRanksNoSeasons()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);
        await using var scope = host.Services.CreateAsyncScope();

        var policy = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingSettingsService>()
            .GetPolicyAsync();

        Assert.False(policy.Season.EnableSeasonCandidates);
        Assert.True(policy.Season.ProtectSpecialsFromSeasonCleanup);
        Assert.Equal(6, policy.Season.RuleSettings.Count);
        Assert.All(policy.Season.RuleSettings, rule => Assert.True(rule.IsEnabled));
        Assert.Equal(SeasonRuleIds.All, policy.Season.RuleSettings.Select(rule => rule.RuleId));

        var overview = await GetOverviewAsync(host);
        Assert.Empty(overview.Seasons);
        Assert.NotNull(overview.LatestRun);
        Assert.Null(overview.LatestRun.SeasonDiagnostics);
    }

    private static async Task<TvRankingOverview> GetOverviewAsync(CleanarrE2EHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        return await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();
    }
}
