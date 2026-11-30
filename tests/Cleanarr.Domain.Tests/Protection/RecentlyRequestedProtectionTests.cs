using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Protection;

public sealed class RecentlyRequestedProtectionTests
{
    private const string SyntheticRequester = "Synthetic Requester";
    private static readonly DateTimeOffset AsOfUtc = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromDays(90);

    private readonly ProtectionEvaluator _evaluator = new();

    private static ScoringPolicyContext Policy(bool enabled = true) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
            ProtectRecentlyRequestedMovies = enabled,
            RecentlyRequestedGracePeriod = Window,
        };

    private static MovieScoringInput Input(RequestHistorySummary? requests) =>
        new()
        {
            Identity = new()
            {
                TmdbId = 1,
            },
            Release = new()
            {
                DigitalReleaseUtc = AsOfUtc.AddYears(-2),
            },
            File = new()
            {
                HasFile = true,
                AddedUtc = AsOfUtc.AddYears(-1),
            },
            Watch = new(3, 2, AsOfUtc.AddDays(-5), AsOfUtc.AddDays(-365), AsOfUtc, AsOfUtc),
            Requests = requests,
        };

    private static RequestHistorySummary Requested(DateTimeOffset latestUtc, DateTimeOffset? asOfUtc = null) =>
        new(1, latestUtc, asOfUtc ?? AsOfUtc);

    private ProtectionResult Evaluate(RequestHistorySummary? requests, bool enabled = true) =>
        _evaluator.Evaluate(Input(requests), Policy(enabled), new(), AsOfUtc);

    [Fact]
    public void Defaults_AreOffWithA90DayWindow()
    {
        var policy = new ScoringPolicyContext
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.Zero,
            WatchLookbackWindow = TimeSpan.FromDays(1),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.Zero,
            FreeSpaceBufferBytes = 0,
        };

        Assert.False(policy.ProtectRecentlyRequestedMovies);
        Assert.Equal(TimeSpan.FromDays(90), policy.RecentlyRequestedGracePeriod);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Policy_WithNonPositiveWindow_Throws(int days) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Policy() with
        {
            RecentlyRequestedGracePeriod = TimeSpan.FromDays(days),
        });

    [Fact]
    public void FlagOff_NullSummary_GivesNoFinding()
    {
        var result = Evaluate(null, false);

        Assert.False(result.IsProtected);
    }

    [Fact]
    public void FlagOff_RecentRequest_GivesNoFinding()
    {
        var result = Evaluate(Requested(AsOfUtc.AddDays(-1)), false);

        Assert.False(result.IsProtected);
    }

    [Fact]
    public void FlagOn_NullSummary_GivesMissingRequiredData()
    {
        var finding = Assert.Single(Evaluate(null)
            .Findings);

        Assert.Equal(ProtectionReason.MissingRequiredData, finding.Reason);

        Assert.Equal(
            "Seerr request history is unavailable or incomplete, so request protection cannot be verified.",
            finding.Explanation);
    }

    [Fact]
    public void FlagOn_RequestOneTickInsideWindow_IsProtected()
    {
        var latest = AsOfUtc - Window + TimeSpan.FromTicks(1);

        var finding = Assert.Single(Evaluate(Requested(latest))
            .Findings);

        Assert.Equal(ProtectionReason.RecentlyRequested, finding.Reason);
    }

    [Fact]
    public void FlagOn_RequestExactlyAtWindowEdge_IsNotProtected()
    {
        var result = Evaluate(Requested(AsOfUtc - Window));

        Assert.False(result.IsProtected);
    }

    [Fact]
    public void FlagOn_RecentRequest_ExplainsDateAndWindow()
    {
        var finding = Assert.Single(Evaluate(Requested(new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)))
            .Findings);

        Assert.Equal(ProtectionReason.RecentlyRequested, finding.Reason);

        Assert.Equal("Requested in Seerr on 2026-11-20; protected until 2027-02-18 (90-day request window).",
            finding.Explanation);
    }

    [Fact]
    public void FlagOn_FutureDatedRequest_IsProtected()
    {
        var finding = Assert.Single(Evaluate(Requested(AsOfUtc.AddDays(1)))
            .Findings);

        Assert.Equal(ProtectionReason.RecentlyRequested, finding.Reason);

        Assert.Equal("Requested in Seerr with a future-dated request; protected until it can be verified.",
            finding.Explanation);
    }

    [Fact]
    public void FlagOn_StaleSummary_GivesMissingRequiredData()
    {
        var result = Evaluate(new(0, null, AsOfUtc.AddDays(-8)));

        var finding = Assert.Single(result.Findings);
        Assert.Equal(ProtectionReason.MissingRequiredData, finding.Reason);
        Assert.Contains("stale", finding.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void FlagOn_FutureDatedSummary_GivesMissingRequiredData()
    {
        var result = Evaluate(new(0, null, AsOfUtc.AddMinutes(1)));

        var finding = Assert.Single(result.Findings);
        Assert.Equal(ProtectionReason.MissingRequiredData, finding.Reason);
        Assert.Contains("future-dated", finding.Explanation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(1)]
    public void FlagOn_RecentRequestInAStaleOrFutureSummary_GivesOnlyMissingRequiredData(int asOfDays)
    {
        var result = Evaluate(Requested(AsOfUtc.AddDays(-9), AsOfUtc.AddDays(asOfDays)));

        Assert.Equal(ProtectionReason.MissingRequiredData,
            Assert.Single(result.Findings)
                .Reason);
    }

    [Fact]
    public void FlagOn_ZeroRequests_GivesNoFinding()
    {
        var result = Evaluate(new(0, null, AsOfUtc));

        Assert.False(result.IsProtected);
    }

    [Fact]
    public void FindingText_NeverContainsTheRequester()
    {
        // A summary built from data that carries a requester name, as Seerr's does.
        var rows = new[]
        {
            (Requester: SyntheticRequester, RequestedUtc: AsOfUtc.AddDays(-3)),
            (Requester: SyntheticRequester, RequestedUtc: AsOfUtc.AddDays(2)),
        };

        foreach (var row in rows)
        {
            var summary = new RequestHistorySummary(rows.Length, row.RequestedUtc, AsOfUtc);

            foreach (var finding in Evaluate(summary)
                         .Findings)
                Assert.DoesNotContain(SyntheticRequester, finding.Explanation, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var finding in Evaluate(new(rows.Length, rows[0].RequestedUtc, AsOfUtc.AddDays(-30)))
                     .Findings)
            Assert.DoesNotContain(SyntheticRequester, finding.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SameInput_EvaluatesDeterministically()
    {
        var summary = Requested(AsOfUtc.AddDays(-10));

        Assert.Equal(Evaluate(summary)
                .Findings,
            Evaluate(summary)
                .Findings);
    }
}
