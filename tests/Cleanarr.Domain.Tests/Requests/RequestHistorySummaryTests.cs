using Cleanarr.Domain.Requests;

namespace Cleanarr.Domain.Tests.Requests;

public sealed class RequestHistorySummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ZeroRequests_WithNoLatestDate_IsValid()
    {
        var summary = new RequestHistorySummary(0, null, Now);

        Assert.Equal(0, summary.RequestCount);
        Assert.Null(summary.LatestRequestedUtc);
        Assert.Equal(Now, summary.AsOfUtc);
    }

    [Fact]
    public void NegativeCount_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RequestHistorySummary(-1, null, Now));

    [Fact]
    public void ZeroRequests_WithLatestDate_Throws() =>
        Assert.Throws<ArgumentException>(() => new RequestHistorySummary(0, Now, Now));

    [Fact]
    public void PositiveCount_WithoutLatestDate_Throws() =>
        Assert.Throws<ArgumentException>(() => new RequestHistorySummary(2, null, Now));

    [Fact]
    public void With_ChangesOnlyTheReadTime()
    {
        var summary = new RequestHistorySummary(3, Now.AddDays(-1), Now.AddDays(-2)) with
        {
            AsOfUtc = Now,
        };

        Assert.Equal(new(3, Now.AddDays(-1), Now), summary);
    }
}
