using Cleanarr.Application.Ranking;

namespace Cleanarr.Application.Tests.Ranking;

public sealed class RankingProgressTests
{
    [Fact]
    public void Tracker_ReportsPhaseAndItemProgress()
    {
        var tracker = new RankingProgressTracker();

        tracker.Start();
        tracker.Report(RankingProgressPhase.EnrichingMetadata, 3, 10);

        var current = tracker.Current;
        Assert.NotNull(current);
        Assert.Equal(RankingProgressPhase.EnrichingMetadata, current.Phase);
        Assert.Equal(3, current.CurrentItem);
        Assert.Equal(10, current.TotalItems);
        Assert.Equal(7, current.TotalPhases);
        Assert.Equal("Enriching TMDb metadata", current.PhaseLabel);
    }

    [Fact]
    public void Tracker_Complete_ClearsCurrentProgress()
    {
        var tracker = new RankingProgressTracker();
        tracker.Start();

        tracker.Complete();

        Assert.Null(tracker.Current);
    }
}
