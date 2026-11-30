using Cleanarr.Application.Requests;
using Cleanarr.Domain.Television;
using Cleanarr.Seerr.Models;
using static Cleanarr.Application.Tests.Requests.FakeSeerrRequestHistoryProvider;

namespace Cleanarr.Application.Tests.Requests;

public sealed class MediaRequestIndexTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowStart = Now.AddDays(-90);

    [Fact]
    public void MovieAndTvKeySpaces_NeverCollide()
    {
        var index = Build([Tv(1, 100, 900, Now.AddDays(-1))]);

        Assert.Equal(0, index.ForMovie(100).RequestCount);

        var movieIndex = Build([Movie(2, 100, Now.AddDays(-1))]);
        var match = movieIndex.ForSeries(Series(1, 900, 100), [Series(1, 900, 100)]);

        Assert.Equal(0, match.Summary!.RequestCount);
        Assert.Equal(1, movieIndex.ForMovie(100).RequestCount);
    }

    [Fact]
    public void ForMovie_WithNoRequests_IsACountOfZeroStampedWithAsOf()
    {
        var summary = Build([]).ForMovie(5);

        Assert.Equal(0, summary.RequestCount);
        Assert.Null(summary.LatestRequestedUtc);
        Assert.Equal(Now, summary.AsOfUtc);
    }

    [Fact]
    public void SummaryAsOf_IsTheGivenInstant_NotTheFetchTime()
    {
        var history = new SeerrRequestHistory([Movie(1, 5, Now.AddDays(-1))], Now.AddMinutes(5), null);

        var summary = MediaRequestIndex
            .Build(history, RequestCountingOptions.Default, WindowStart, Now)
            .ForMovie(5);

        Assert.Equal(Now, summary.AsOfUtc);
    }

    [Theory]
    [InlineData(900, 0)]
    [InlineData(0, 100)]
    public void Series_MatchesOnTvdbOnlyOrTmdbOnly(int tvdbOnSeries, int tmdbOnSeries)
    {
        var series = Series(1, tvdbOnSeries == 0 ? null : tvdbOnSeries, tmdbOnSeries == 0 ? null : tmdbOnSeries);

        var match = Build([Tv(1, 100, 900, Now.AddDays(-1))]).ForSeries(series, [series]);

        Assert.Equal(1, match.Summary!.RequestCount);
        Assert.False(match.Conflict);
        Assert.False(match.Unverifiable);
    }

    [Fact]
    public void TvdbAndTmdbPointingAtTwoSeries_IsAConflictForBoth()
    {
        var first = Series(1, 900, 101);
        var second = Series(2, 901, 100);
        var catalog = new[] { first, second };

        var matches = Build([Tv(1, 100, 900, Now.AddDays(-1))]).MatchSeries(catalog);

        Assert.True(matches[1].Conflict);
        Assert.True(matches[2].Conflict);
        Assert.Equal(0, matches[1].Summary!.RequestCount);
        Assert.Equal(0, matches[2].Summary!.RequestCount);
    }

    [Fact]
    public void TvdbMatchWithADifferentKnownTmdb_IsAConflict()
    {
        var series = Series(1, 900, 555);

        var match = Build([Tv(1, 100, 900, Now.AddDays(-1))]).ForSeries(series, [series]);

        Assert.True(match.Conflict);
        Assert.Equal(0, match.Summary!.RequestCount);
    }

    [Fact]
    public void TmdbMatchWithADifferentKnownTvdb_IsAConflict()
    {
        var series = Series(1, 999, 100);

        var match = Build([Tv(1, 100, 900, Now.AddDays(-1))]).ForSeries(series, [series]);

        Assert.True(match.Conflict);
    }

    [Fact]
    public void ARequestNamingTwoSeriesThatShareAnId_IsAConflictForBoth()
    {
        var catalog = new[] { Series(1, 900, null), Series(2, 900, null) };

        var matches = Build([Tv(1, 100, 900, Now.AddDays(-1))]).MatchSeries(catalog);

        Assert.True(matches[1].Conflict);
        Assert.True(matches[2].Conflict);
    }

    [Fact]
    public void ARequestWithoutTvdb_MakesASeriesWithoutTmdbUnverifiable()
    {
        var series = Series(1, 900, null);

        var match = Build([Tv(1, 100, null, Now.AddDays(-1))]).ForSeries(series, [series]);

        Assert.True(match.Unverifiable);
        Assert.Null(match.Summary);
        Assert.Null(match.LatestRequester);
    }

    [Fact]
    public void ASeriesWithNoStableId_IsUnverifiableWhileAnInWindowRequestIsUnmatched()
    {
        var series = Series(1, null, null);

        Assert.True(Build([Tv(1, 100, 900, Now.AddDays(-1))]).ForSeries(series, [series]).Unverifiable);
        Assert.False(Build([Tv(1, 100, 900, WindowStart.AddTicks(-1))]).ForSeries(series, [series]).Unverifiable);
    }

    [Fact]
    public void WindowScoping_OnlyInWindowRequestsRaiseConflictsOrUnverifiable()
    {
        var conflicting = Series(1, 900, 555);
        var noTmdb = Series(2, 901, null);
        var catalog = new[] { conflicting, noTmdb };

        var outside = Build([Tv(1, 100, 900, WindowStart.AddTicks(-1)), Tv(2, 200, null, WindowStart.AddTicks(-1))])
            .MatchSeries(catalog);

        Assert.False(outside[1].Conflict);
        Assert.False(outside[2].Unverifiable);

        var atEdge = Build([Tv(1, 100, 900, WindowStart), Tv(2, 200, null, WindowStart)]).MatchSeries(catalog);

        Assert.True(atEdge[1].Conflict);
        Assert.True(atEdge[2].Unverifiable);
    }

    [Fact]
    public void MovingTheWindowStart_ChangesOnlyConflictAndUnverifiable()
    {
        var plain = Series(1, 900, 100);
        var catalog = new[] { plain, Series(2, 950, 555) };

        SeerrMediaRequest[] requests =
        [
            Tv(1, 100, 900, Now.AddDays(-200)),
            Tv(2, 100, 900, Now.AddDays(-10)),
            Tv(3, 300, 950, Now.AddDays(-50)),
        ];

        var wide = Build(requests, Now.AddDays(-365)).MatchSeries(catalog);
        var narrow = Build(requests, Now.AddDays(-5)).MatchSeries(catalog);

        Assert.Equal(wide[1].Summary, narrow[1].Summary);
        Assert.Equal(2, wide[1].Summary!.RequestCount);
        Assert.True(wide[2].Conflict);
        Assert.False(narrow[2].Conflict);
    }

    [Fact]
    public void RankingAndRevalidation_AgreeOnConflictAndUnverifiable()
    {
        var catalog = new[] { Series(1, 900, 555), Series(2, 901, null), Series(3, 902, 300), Series(4, 903, 400) };

        SeerrMediaRequest[] requests =
        [
            Tv(1, 100, 900, WindowStart.AddDays(-1)),
            Tv(2, 100, 900, WindowStart),
            Tv(3, 200, null, WindowStart.AddDays(-3)),
            Tv(4, 300, 902, Now.AddDays(-2)),
            Tv(5, 400, 999, Now.AddDays(-1)),
        ];

        var full = MediaRequestIndex
            .Build(new(requests, Now, null), RequestCountingOptions.Default, WindowStart, Now)
            .MatchSeries(catalog);

        var windowed = MediaRequestIndex
            .Build(new(requests.Where(r => r.RequestedUtc >= WindowStart).ToList(), Now, WindowStart),
                RequestCountingOptions.Default,
                WindowStart,
                Now)
            .MatchSeries(catalog);

        foreach (var series in catalog)
        {
            Assert.Equal(full[series.SonarrId].Conflict, windowed[series.SonarrId].Conflict);
            Assert.Equal(full[series.SonarrId].Unverifiable, windowed[series.SonarrId].Unverifiable);
        }
    }

    [Fact]
    public void DeclinedRequests_AreExcludedByDefault()
    {
        var summary = Build([Movie(1, 5, Now.AddDays(-1), SeerrRequestState.Declined)]).ForMovie(5);

        Assert.Equal(0, summary.RequestCount);
    }

    [Theory]
    [InlineData(SeerrRequestState.Pending)]
    [InlineData(SeerrRequestState.Approved)]
    [InlineData(SeerrRequestState.Failed)]
    [InlineData(SeerrRequestState.Completed)]
    [InlineData(SeerrRequestState.Unknown)]
    public void EveryOtherState_Counts(SeerrRequestState state) =>
        Assert.Equal(1, Build([Movie(1, 5, Now.AddDays(-1), state)]).ForMovie(5).RequestCount);

    [Fact]
    public void TheLatestRequestWins_WithATieBrokenByTheHighestId()
    {
        var at = Now.AddDays(-3);

        var index = Build([
            Movie(10, 5, Now.AddDays(-30), requester: "Synthetic Requester A", requesterId: 1),
            Movie(11, 5, at, requester: "Synthetic Requester A", requesterId: 1),
            Movie(12, 5, at, requester: "Synthetic Requester B", requesterId: 2),
        ]);

        Assert.Equal(3, index.ForMovie(5).RequestCount);
        Assert.Equal(at, index.ForMovie(5).LatestRequestedUtc);
        Assert.Equal(new SeerrRequester(2, "Synthetic Requester B"), index.MovieLatestRequester(5));
    }

    [Fact]
    public void FourKAndAutoRequests_CountByDefault()
    {
        var fourK = Movie(1, 5, Now.AddDays(-2)) with { Is4k = true };
        var auto = Movie(2, 5, Now.AddDays(-1)) with { IsAutoRequest = true };

        Assert.Equal(2, Build([fourK, auto]).ForMovie(5).RequestCount);
    }

    [Fact]
    public void ARequestForMediaNotInTheLibrary_IsIgnored()
    {
        var series = Series(1, 900, 100);

        var match = Build([Tv(1, 777, 778, Now.AddDays(-1))]).ForSeries(series, [series]);

        Assert.Equal(0, match.Summary!.RequestCount);
        Assert.False(match.Conflict);
    }

    private static MediaRequestIndex Build(IReadOnlyList<SeerrMediaRequest> requests, DateTimeOffset? windowStart = null) =>
        MediaRequestIndex.Build(new(requests, Now, null), RequestCountingOptions.Default, windowStart ?? WindowStart, Now);

    private static SeriesIdentity Series(int sonarrId, int? tvdbId, int? tmdbId) => new(sonarrId, tvdbId, tmdbId, null);
}
