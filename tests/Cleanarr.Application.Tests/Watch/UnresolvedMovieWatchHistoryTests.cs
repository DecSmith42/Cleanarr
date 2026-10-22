using Cleanarr.Application.Watch;
using Cleanarr.Domain.Movies;

namespace Cleanarr.Application.Tests.Watch;

public sealed class UnresolvedMovieWatchHistoryTests
{
    [Theory]
    [InlineData("The Matrix", 1999, true)]
    [InlineData("the matrix!", 1999, true)]
    [InlineData("The Matrix", 2000, true)]
    [InlineData("The Matrix", 1998, true)]
    [InlineData("The Matrix", 2001, false)]
    [InlineData("The Matrix Reloaded", 1999, false)]
    public void CouldBelongTo_MatchesNormalizedTitleWithinAYear(string historyTitle, int historyYear, bool expected)
    {
        var history = new UnresolvedMovieWatchHistory
        {
            Title = historyTitle,
            Year = historyYear,
        };

        Assert.Equal(expected, history.CouldBelongTo(Identity(603), ["The Matrix"], 1999));
    }

    [Fact]
    public void CouldBelongTo_IgnoresDiacriticsAndMatchesAnyKnownTitle()
    {
        var history = new UnresolvedMovieWatchHistory
        {
            Title = "Le Fabuleux Destin d'Amélie Poulain",
            Year = 2001,
        };

        Assert.True(history.CouldBelongTo(Identity(194),
            ["Amélie", null, "Le fabuleux destin d'Amelie Poulain"],
            2001));
        Assert.False(history.CouldBelongTo(Identity(194), ["Amélie"], 2001));
    }

    [Fact]
    public void CouldBelongTo_KeepsNonLatinTitlesDistinct()
    {
        var history = new UnresolvedMovieWatchHistory
        {
            Title = "千と千尋の神隠し",
            Year = 2001,
        };

        Assert.True(history.CouldBelongTo(Identity(129), ["千と千尋の神隠し"], 2001));
        Assert.False(history.CouldBelongTo(Identity(128), ["もののけ姫"], 2001));
    }

    [Fact]
    public void CouldBelongTo_WithTmdbId_MatchesOnlyThatMovieWhateverTheTitle()
    {
        var history = new UnresolvedMovieWatchHistory
        {
            Title = "The Matrix",
            Year = 1999,
            TmdbId = 603,
        };

        Assert.True(history.CouldBelongTo(Identity(603), ["Matrix (Localized)"], 1999));
        Assert.False(history.CouldBelongTo(Identity(604), ["The Matrix"], 1999));
    }

    [Fact]
    public void CouldBelongTo_WithImdbId_DecidesWhenTheMovieImdbIdIsKnown_AndFallsBackToTitleOtherwise()
    {
        var history = new UnresolvedMovieWatchHistory
        {
            Title = "The Matrix",
            Year = 1999,
            ImdbId = "TT0133093",
        };

        Assert.True(history.CouldBelongTo(Identity(603, "tt0133093"), ["Other Title"], 1999));
        Assert.False(history.CouldBelongTo(Identity(604, "tt0234215"), ["The Matrix"], 1999));
        Assert.True(history.CouldBelongTo(Identity(605), ["The Matrix"], 1999));
        Assert.False(history.CouldBelongTo(Identity(606), ["Other Title"], 1999));
    }

    [Theory]
    [InlineData(null, null, 1999, true)]
    [InlineData("", null, 1980, true)]
    [InlineData("!!!", 1999, 2000, true)]
    [InlineData(null, 1999, 2005, false)]
    [InlineData("The Matrix", null, 1950, true)]
    [InlineData("The Matrix", 1999, 0, true)]
    public void CouldBelongTo_MissingTitleOrYearNeverRulesAMovieOut(
        string? historyTitle,
        int? historyYear,
        int movieYear,
        bool expected)
    {
        var history = new UnresolvedMovieWatchHistory
        {
            Title = historyTitle,
            Year = historyYear,
        };

        Assert.Equal(expected, history.CouldBelongTo(Identity(603), ["The Matrix"], movieYear));
    }

    [Fact]
    public void Equality_TreatsRowsDescribingTheSameMovieAsOne()
    {
        UnresolvedMovieWatchHistory first = new()
        {
            Title = "The Matrix",
            Year = 1999,
        };

        UnresolvedMovieWatchHistory second = new()
        {
            Title = "The Matrix",
            Year = 1999,
        };

        Assert.Equal(first, second);
    }

    private static MovieIdentity Identity(int tmdbId, string? imdbId = null) =>
        new()
        {
            TmdbId = tmdbId,
            ImdbId = imdbId,
        };
}
