using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;
using Microsoft.Extensions.Options;

namespace Cleanarr.Application.Tests.Television;

/// <summary>Season watch attribution and the Plex/Sonarr numbering check (design 06 section 7).</summary>
public sealed class TvSeasonWatchTests
{
    private static readonly DateTimeOffset WindowStart = TvTestData.Now.AddDays(-365);

    private static TvWatchAggregator Watch(TvTautulliClient client) =>
        new(client,
            new TvMemoryStores(),
            Options.Create(new TautulliOptions
            {
                BaseUrl = "http://synthetic.invalid/tautulli",
            }),
            Options.Create(new SonarrOptions
            {
                BaseUrl = "http://synthetic.invalid/sonarr",
            }));

    /// <summary>A client whose show 50 resolves to series 1 and numbers it exactly as Sonarr does.</summary>
    private static TvTautulliClient AgreeingClient(params TautulliEpisodeHistoryRecord[] rows)
    {
        var client = new TvTautulliClient
        {
            Rows = rows,
        };

        client.Shows[50] = TvTestData.Show();
        client.AddShowChildren(50, TvTestData.SeasonEpisodes);

        return client;
    }

    [Fact]
    public async Task RowsAreAttributedToSeasonsByPlexSeasonWithViewersAndLastWatchedPerSeason()
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1, user: 1, daysAgo: 10),
            TvTestData.SeasonRow(2, 1, 2, user: 2, daysAgo: 3),
            TvTestData.SeasonRow(3, 1, 1, user: 1, daysAgo: 5),
            TvTestData.SeasonRow(4, 2, 1, user: 3, daysAgo: 1));

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        var seasons = result.Seasons[1];
        Assert.Empty(seasons.Findings);
        Assert.NotNull(seasons.Aggregates);

        Assert.Equal(new SeasonWatchAggregate(3, 2, TvTestData.Now.AddDays(-3), WindowStart, TvTestData.Now),
            seasons.Aggregates[1]);

        Assert.Equal(new SeasonWatchAggregate(1, 1, TvTestData.Now.AddDays(-1), WindowStart, TvTestData.Now),
            seasons.Aggregates[2]);

        Assert.Equal(2, seasons.PlayedEpisodeCounts[1]);
        Assert.Equal(1, seasons.PlayedEpisodeCounts[2]);

        // The series row is aggregated exactly as before, and its findings carry nothing season-related.
        Assert.Equal(new SeriesWatchAggregate(4, 3, TvTestData.Now.AddDays(-1), WindowStart, TvTestData.Now),
            result.Aggregates[1]);

        Assert.Empty(result.Findings);

        // One show call and one call per Plex season.
        Assert.Equal(3, client.ChildrenCalls);
    }

    [Fact]
    public async Task DuplicateRowIdIsCountedOnceAndInOneSeasonOnly()
    {
        var duplicated = TvTestData.SeasonRow(1, 2, 1, user: 1, daysAgo: 2);

        var client = AgreeingClient(duplicated, duplicated, TvTestData.SeasonRow(2, 1, 1, user: 1, daysAgo: 4));

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        var aggregates = Assert.IsAssignableFrom<IReadOnlyDictionary<int, SeasonWatchAggregate>>(result
            .Seasons[1]
            .Aggregates);

        Assert.Equal(1, aggregates[1].EpisodePlays);
        Assert.Equal(1, aggregates[2].EpisodePlays);
        Assert.Equal(2, result.Aggregates[1].EpisodePlays);
        Assert.Equal(result.Aggregates[1].EpisodePlays, aggregates.Values.Sum(a => a.EpisodePlays));
    }

    [Fact]
    public async Task OneRowIdNamingTwoSeasonsMakesHistoryUnavailableRatherThanCountingTwice()
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1), TvTestData.SeasonRow(1, 2, 1));

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        Assert.Empty(result.Aggregates);
        Assert.Equal("watch-history-unavailable", Assert.Single(result.Findings[1]).Code);
        Assert.Null(result.Seasons[1].Aggregates);
        Assert.Empty(result.Seasons[1].Findings);
        Assert.Equal(0, client.ChildrenCalls);
    }

    [Fact]
    public async Task SeriesWithNoResolvedRowsHasZeroPlaysInEverySeasonWithoutChildrenCalls()
    {
        var client = new TvTautulliClient();

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        var seasons = result.Seasons[1];
        Assert.NotNull(seasons.Aggregates);
        Assert.Empty(seasons.Aggregates);
        Assert.Empty(seasons.Findings);
        Assert.Equal(0, client.ChildrenCalls);
        Assert.Equal(0, result.Aggregates[1].EpisodePlays);
    }

    [Fact]
    public async Task AgreedSeasonWithNoRowsIsAbsentFromTheMapSoItReadsAsZeroPlays()
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1));

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        var aggregates = Assert.IsAssignableFrom<IReadOnlyDictionary<int, SeasonWatchAggregate>>(result
            .Seasons[1]
            .Aggregates);

        Assert.Equal([1], aggregates.Keys);
        Assert.Equal(3, client.ChildrenCalls);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(1, null)]
    [InlineData(null, null)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(3, 1)]
    [InlineData(1, 9)]
    public async Task UnattributableRowLeavesEverySeasonUnavailableAndTheSeriesUnchanged(int? season, int? episode)
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1, user: 1, daysAgo: 2),
            TvTestData.SeasonRow(2, season, episode, user: 2, daysAgo: 1));

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        var seasons = result.Seasons[1];
        Assert.Null(seasons.Aggregates);
        Assert.Equal(SeasonFindingCodes.WatchSeasonUnresolved, Assert.Single(seasons.Findings).Code);
        Assert.Equal(0, client.ChildrenCalls);

        // The row still counts for the series, which keeps its own aggregate and gets no season finding.
        Assert.Equal(new SeriesWatchAggregate(2, 2, TvTestData.Now.AddDays(-1), WindowStart, TvTestData.Now),
            result.Aggregates[1]);

        Assert.Empty(result.Findings);
        Assert.Empty(result.Failures);
    }

    public static TheoryData<string> NumberingMismatches =>
    [
        "plex-episode-missing-from-sonarr",
        "plex-season-missing-from-sonarr",
        "stored-sonarr-episode-missing-from-plex",
        "show-children-unavailable",
        "season-children-unavailable",
        "season-child-of-another-show",
        "duplicate-plex-season-number",
        "episode-child-of-another-season",
        "episode-season-number-disagrees",
    ];

    [Theory]
    [MemberData(nameof(NumberingMismatches))]
    public async Task NumberingMismatchLeavesEverySeasonOfThatSeriesUnverifiedButNotTheSeriesOrOtherSeries(
        string mismatch)
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1, user: 1, daysAgo: 2),
            TvTestData.SeasonRow(2, 2, 2, user: 2, daysAgo: 1),
            TvTestData.SeasonRow(3, 1, 2, key: 51));

        client.Shows[51] = TvTestData.Show(51, 202);
        client.AddShowChildren(51, TvTestData.SeasonEpisodes);
        Break(client, mismatch);

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput(), TvTestData.SeasonInput(2)], TvTestData.SeasonsOn, TvTestData.Now);

        var seasons = result.Seasons[1];
        Assert.Null(seasons.Aggregates);
        Assert.Equal(SeasonFindingCodes.WatchSeasonNumberingUnverified, Assert.Single(seasons.Findings).Code);
        Assert.True(client.ChildrenCalls > 0);

        Assert.Equal(new SeriesWatchAggregate(2, 2, TvTestData.Now.AddDays(-1), WindowStart, TvTestData.Now),
            result.Aggregates[1]);

        Assert.Empty(result.Findings);
        Assert.Empty(result.Failures);

        // The other series is checked on its own and still agrees.
        var other = result.Seasons[2];
        Assert.Empty(other.Findings);
        Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<int, SeasonWatchAggregate>>(other.Aggregates)[1].EpisodePlays);
    }

    private static void Break(TvTautulliClient client, string mismatch)
    {
        // AddShowChildren keys season n of show 50 as 50 * 1000 + n + 1.
        const int season1 = 50_002;
        const int season2 = 50_003;

        switch (mismatch)
        {
            case "plex-episode-missing-from-sonarr":
                client.AddShowChildren(50, [.. TvTestData.SeasonEpisodes, (2, 3)]);

                break;

            case "plex-season-missing-from-sonarr":
                client.AddShowChildren(50, [.. TvTestData.SeasonEpisodes, (3, 1)]);

                break;

            case "stored-sonarr-episode-missing-from-plex":
                client.AddShowChildren(50, (1, 1), (1, 2), (2, 1));

                break;

            case "show-children-unavailable":
                client.Children.Remove((50, TautulliChildrenParent.Show));

                break;

            case "season-children-unavailable":
                client.Children.Remove((season2, TautulliChildrenParent.Season));

                break;

            case "season-child-of-another-show":
                client.Children[(50, TautulliChildrenParent.Show)] =
                [
                    new(season1, 50, 1, null),
                    new(season2, 49, 2, null),
                ];

                break;

            case "duplicate-plex-season-number":
                client.Children[(50, TautulliChildrenParent.Show)] =
                [
                    new(season1, 50, 1, null),
                    new(season2, 50, 1, null),
                ];

                break;

            case "episode-child-of-another-season":
                client.Children[(season2, TautulliChildrenParent.Season)] =
                [
                    new(9001, season2, 1, 2),
                    new(9002, season1, 2, 2),
                ];

                break;

            case "episode-season-number-disagrees":
                client.Children[(season2, TautulliChildrenParent.Season)] =
                [
                    new(9001, season2, 1, 1),
                    new(9002, season2, 2, 1),
                ];

                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(mismatch), mismatch, null);
        }
    }

    [Fact]
    public async Task FailingChildrenReadIsUnverifiedNeverAgreedAndKeepsItsTextOutOfFindings()
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1));
        client.ChildrenFailure = new HttpRequestException("SECRET_URI");

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        var finding = Assert.Single(result.Seasons[1].Findings);
        Assert.Equal(SeasonFindingCodes.WatchSeasonNumberingUnverified, finding.Code);
        Assert.DoesNotContain("SECRET_URI", finding.Message);
        Assert.Null(result.Seasons[1].Aggregates);
        Assert.Equal(1, result.Aggregates[1].EpisodePlays);

        // A children failure is a season finding, never a run source failure.
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task UnexpectedChildrenFailurePropagates()
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1));
        client.ChildrenFailure = new NullReferenceException("Unexpected implementation failure.");

        await Assert.ThrowsAsync<NullReferenceException>(() => Watch(client)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now));
    }

    [Fact]
    public async Task SonarrEpisodeWithoutAFileNeedNotBeInPlex()
    {
        var input = TvTestData.SeasonInput() with
        {
            Episodes = [.. TvTestData.SeasonInput().Episodes, new(5, 2, 3, TvTestData.Now.AddYears(-1), null)],
        };

        var client = AgreeingClient(TvTestData.SeasonRow(1, 2, 2));

        var result = await Watch(client)
            .GatherAsync([input], TvTestData.SeasonsOn, TvTestData.Now);

        Assert.Empty(result.Seasons[1].Findings);
        Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<int, SeasonWatchAggregate>>(result.Seasons[1].Aggregates)[2].EpisodePlays);
    }

    [Fact]
    public async Task RowForAnEpisodeSonarrHasWithoutAFileIsStillAttributed()
    {
        var input = TvTestData.SeasonInput() with
        {
            Episodes = [.. TvTestData.SeasonInput().Episodes, new(5, 2, 3, TvTestData.Now.AddYears(-1), null)],
        };

        var client = AgreeingClient(TvTestData.SeasonRow(1, 2, 3));
        client.AddShowChildren(50, [.. TvTestData.SeasonEpisodes, (2, 3)]);

        var result = await Watch(client)
            .GatherAsync([input], TvTestData.SeasonsOn, TvTestData.Now);

        Assert.Empty(result.Seasons[1].Findings);
        Assert.Equal(1, Assert.IsAssignableFrom<IReadOnlyDictionary<int, SeasonWatchAggregate>>(result.Seasons[1].Aggregates)[2].EpisodePlays);
    }

    [Theory]
    [InlineData("anime")]
    [InlineData(null)]
    [InlineData("unknown")]
    public async Task SeriesWhoseSeasonsCannotBeCandidatesIsNotCheckedAndStaysUnverified(string? seriesType)
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1));

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput(seriesType: seriesType)], TvTestData.SeasonsOn, TvTestData.Now);

        Assert.Null(result.Seasons[1].Aggregates);
        Assert.Equal(SeasonFindingCodes.WatchSeasonNumberingUnverified, Assert.Single(result.Seasons[1].Findings).Code);
        Assert.Equal(0, client.ChildrenCalls);
    }

    [Fact]
    public async Task UnresolvedSeriesHistoryLeavesItsSeasonsUnavailableThroughTheSeriesFinding()
    {
        // Show 99 has no metadata, so its title bounds series 1, even though show 50 resolves to it too.
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1),
            TvTestData.Row(2,
                99,
                grandparentTitle: TvTestData.Input()
                    .Title,
                season: 1,
                episode: 2));

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput(), TvTestData.SeasonInput(2)], TvTestData.SeasonsOn, TvTestData.Now);

        Assert.Equal("watch-identity-unresolved", Assert.Single(result.Findings[1]).Code);
        Assert.False(result.Aggregates.ContainsKey(1));
        Assert.Null(result.Seasons[1].Aggregates);
        Assert.Empty(result.Seasons[1].Findings);

        // The other series has no rows: complete and zero, with no children call needed.
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyDictionary<int, SeasonWatchAggregate>>(result.Seasons[2].Aggregates));
        Assert.Equal(0, client.ChildrenCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnavailableOrTruncatedHistoryLeavesEverySeasonUnavailable(bool truncated)
    {
        var client = AgreeingClient(TvTestData.SeasonRow(1, 1, 1));

        client.Failure = truncated
            ? new InvalidDataException("Tautulli returned a truncated history page.")
            : new HttpRequestException("SECRET_URI");

        var result = await Watch(client)
            .GatherAsync([TvTestData.SeasonInput(), TvTestData.SeasonInput(2)], TvTestData.SeasonsOn, TvTestData.Now);

        Assert.Empty(result.Aggregates);

        foreach (var id in new[] { 1, 2 })
        {
            Assert.Equal("watch-history-unavailable", Assert.Single(result.Findings[id]).Code);
            Assert.Null(result.Seasons[id].Aggregates);
            Assert.Empty(result.Seasons[id].Findings);
        }

        Assert.Equal(0, client.ChildrenCalls);
    }

    [Fact]
    public async Task SeasonCandidatesOffMakeNoChildrenCallsAndLeaveTheSeriesAggregateUnchanged()
    {
        TautulliEpisodeHistoryRecord[] rows =
        [
            TvTestData.SeasonRow(1, 1, 1, user: 1, daysAgo: 4),
            TvTestData.SeasonRow(2, 2, 1, user: 2, daysAgo: 2),
            TvTestData.SeasonRow(3, null, null, user: 2, daysAgo: 1),
        ];

        var off = AgreeingClient(rows);

        var offResult = await Watch(off)
            .GatherAsync([TvTestData.SeasonInput()], new(), TvTestData.Now);

        var on = AgreeingClient(rows);

        var onResult = await Watch(on)
            .GatherAsync([TvTestData.SeasonInput()], TvTestData.SeasonsOn, TvTestData.Now);

        Assert.Empty(offResult.Seasons);
        Assert.Equal(0, off.ChildrenCalls);
        Assert.Equal(onResult.Aggregates[1], offResult.Aggregates[1]);
        Assert.Equal(onResult.Findings, offResult.Findings);
        Assert.NotEmpty(onResult.Seasons);
    }
}
