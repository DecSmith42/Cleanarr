using Cleanarr.Domain.Movies;

namespace Cleanarr.Domain.Tests.Movies;

public sealed class MovieWatchAggregateTests
{
    private static readonly DateTimeOffset WindowStart = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowEnd = new(2025, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_WithNeverWatched_ReportsHasEverWatchedFalse()
    {
        var aggregate = new MovieWatchAggregate(0, 0, null, WindowStart, WindowEnd, WindowEnd);

        Assert.False(aggregate.HasEverWatched);
        Assert.Null(aggregate.LastWatchedUtc);
        Assert.Equal(0, aggregate.TotalPlaysInLookback);
    }

    [Fact]
    public void Constructor_WithWatchHistory_ReportsHasEverWatchedTrue()
    {
        var lastWatched = WindowStart.AddDays(10);
        var aggregate = new MovieWatchAggregate(3, 2, lastWatched, WindowStart, WindowEnd, WindowEnd);

        Assert.True(aggregate.HasEverWatched);
        Assert.Equal(lastWatched, aggregate.LastWatchedUtc);
    }

    [Fact]
    public void Constructor_WithNegativeTotalPlays_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MovieWatchAggregate(-1, 0, null, WindowStart, WindowEnd, null));

    [Fact]
    public void Constructor_WithNegativeDistinctViewers_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MovieWatchAggregate(1, -1, null, WindowStart, WindowEnd, null));

    [Fact]
    public void Constructor_WithMoreDistinctViewersThanPlays_Throws() =>
        Assert.Throws<ArgumentException>(() => new MovieWatchAggregate(1, 2, null, WindowStart, WindowEnd, null));

    [Fact]
    public void Constructor_WithWindowEndBeforeStart_Throws() =>
        Assert.Throws<ArgumentException>(() => new MovieWatchAggregate(0, 0, null, WindowEnd, WindowStart, null));

    [Fact]
    public void Constructor_WithNullDataAsOf_AllowsUnknownFreshness()
    {
        var aggregate = new MovieWatchAggregate(0, 0, null, WindowStart, WindowEnd, null);

        Assert.Null(aggregate.DataAsOfUtc);
    }

    [Fact]
    public void Equals_WithSameValues_AreEqual()
    {
        var a = new MovieWatchAggregate(1, 1, WindowStart, WindowStart, WindowEnd, WindowEnd);
        var b = new MovieWatchAggregate(1, 1, WindowStart, WindowStart, WindowEnd, WindowEnd);

        Assert.Equal(a, b);
    }
}
