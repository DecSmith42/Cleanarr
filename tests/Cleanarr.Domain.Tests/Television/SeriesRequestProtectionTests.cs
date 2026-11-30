using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Television;

namespace Cleanarr.Domain.Tests.Television;

public sealed class SeriesRequestProtectionTests
{
    private const string SyntheticRequester = "Synthetic Requester";
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Window = TimeSpan.FromDays(90);

    private static SeriesPolicy Policy(bool enabled = true) =>
        new()
        {
            ProtectRecentlyRequestedSeries = enabled,
            RecentlyRequestedGracePeriod = Window,
        };

    private static SeriesScoringInput Input(RequestHistorySummary? requests, bool conflict = false) =>
        new()
        {
            Identity = new(1, 100, 200, "tt123"),
            Title = "Synthetic series",
            Year = 2000,
            Lifecycle = SeriesLifecycle.Ended,
            SeriesAddedUtc = Now.AddYears(-2),
            Episodes = [new(1, 0, 1, Now.AddYears(-1), 10), new(2, 1, 1, Now.AddYears(-1), 10)],
            Files = [new(10, 100_000_000_000, Now.AddYears(-2))],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = Now,
            MetadataComplete = true,
            MetadataAsOfUtc = Now,
            AudienceRating = 2,
            AudienceVotes = 100,
            Watch = new(0, 0, null, Now.AddDays(-365), Now),
            Requests = requests,
            RequestIdentityConflict = conflict,
        };

    private static SeriesEvaluation Evaluate(SeriesScoringInput input, bool enabled = true) =>
        new SeriesEvaluator().Evaluate(input, Policy(enabled), [], Now);

    private static RequestHistorySummary Requested(DateTimeOffset latestUtc) =>
        new(1, latestUtc, Now);

    private static IEnumerable<SeriesFinding> AllFindings(SeriesEvaluation evaluation) =>
        evaluation
            .EligibilityFindings
            .Concat(evaluation.ProtectionFindings)
            .Concat(evaluation.ScoringFindings);

    [Fact]
    public void Defaults_AreOffWithA90DayWindow()
    {
        var policy = new SeriesPolicy();

        Assert.False(policy.ProtectRecentlyRequestedSeries);
        Assert.Equal(TimeSpan.FromDays(90), policy.RecentlyRequestedGracePeriod);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_RejectsNonPositiveWindow(int days) =>
        Assert.Throws<ArgumentException>(() => new SeriesPolicy
        {
            RecentlyRequestedGracePeriod = TimeSpan.FromDays(days),
        }.Validate());

    [Fact]
    public void FlagOff_NullSummaryOrConflict_GivesNoFinding()
    {
        var result = Evaluate(Input(null, true), false);

        Assert.True(result.CanRecommend);
    }

    [Fact]
    public void FlagOff_RecentRequest_GivesNoFinding()
    {
        var result = Evaluate(Input(Requested(Now.AddDays(-1))), false);

        Assert.True(result.CanRecommend);
    }

    [Fact]
    public void FlagOn_NullSummary_GivesRequestsUnavailable()
    {
        var result = Evaluate(Input(null));

        var finding = Assert.Single(result.EligibilityFindings);
        Assert.Equal("requests-unavailable", finding.Code);
        Assert.Equal("Seerr request history is unavailable, incomplete, or stale.", finding.Message);
        Assert.Empty(result.ProtectionFindings);
    }

    [Fact]
    public void FlagOn_StaleSummary_GivesRequestsUnavailable()
    {
        var result = Evaluate(Input(new(0, null, Now.AddDays(-8))));

        Assert.Equal("requests-unavailable",
            Assert.Single(result.EligibilityFindings)
                .Code);
    }

    [Fact]
    public void FlagOn_FutureDatedSummary_GivesRequestsUnavailable()
    {
        var result = Evaluate(Input(new(0, null, Now.AddMinutes(1))));

        Assert.Equal("requests-unavailable",
            Assert.Single(result.EligibilityFindings)
                .Code);
    }

    [Fact]
    public void FlagOn_IdentityConflict_GivesEligibilityBlocker()
    {
        var result = Evaluate(Input(new(0, null, Now), true));

        var finding = Assert.Single(result.EligibilityFindings);
        Assert.Equal("requests-identity-conflict", finding.Code);
        Assert.Equal("A Seerr request's TVDb and TMDb TV identities point at different series.", finding.Message);
    }

    [Fact]
    public void FlagOn_RequestOneTickInsideWindow_IsProtected()
    {
        var result = Evaluate(Input(Requested(Now - Window + TimeSpan.FromTicks(1))));

        Assert.Empty(result.EligibilityFindings);

        Assert.Equal("recently-requested",
            Assert.Single(result.ProtectionFindings)
                .Code);
    }

    [Fact]
    public void FlagOn_RequestExactlyAtWindowEdge_IsNotProtected()
    {
        var result = Evaluate(Input(Requested(Now - Window)));

        Assert.True(result.CanRecommend);
    }

    [Fact]
    public void FlagOn_RecentRequest_ExplainsDateAndWindow()
    {
        var result = Evaluate(Input(Requested(new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero))));

        Assert.Equal("Requested in Seerr on 2026-11-20; protected until 2027-02-18 (90-day request window).",
            Assert.Single(result.ProtectionFindings)
                .Message);
    }

    [Fact]
    public void FlagOn_FutureDatedRequest_IsProtected()
    {
        var finding = Assert.Single(Evaluate(Input(Requested(Now.AddDays(1))))
            .ProtectionFindings);

        Assert.Equal("recently-requested", finding.Code);
        Assert.Equal("Requested in Seerr with a future-dated request; protected until it can be verified.",
            finding.Message);
    }

    [Theory]
    [InlineData(-8)]
    [InlineData(1)]
    public void FlagOn_RecentRequestInAStaleOrFutureSummary_GivesOnlyRequestsUnavailable(int asOfDays)
    {
        var result = Evaluate(Input(new(1, Now.AddDays(-9), Now.AddDays(asOfDays))));

        Assert.Equal("requests-unavailable",
            Assert.Single(result.EligibilityFindings)
                .Code);

        Assert.Empty(result.ProtectionFindings);
    }

    [Fact]
    public void FlagOn_ZeroRequests_GivesNoFinding()
    {
        var result = Evaluate(Input(new(0, null, Now)));

        Assert.True(result.CanRecommend);
    }

    [Fact]
    public void RequestFindingCodes_AreNeverCarriedForwardAsWatchFindings()
    {
        var findings = AllFindings(Evaluate(Input(null, true)))
            .Concat(AllFindings(Evaluate(Input(Requested(Now.AddDays(-1))))));

        Assert.All(findings, f => Assert.False(f.Code.StartsWith("watch-", StringComparison.Ordinal)));
    }

    [Fact]
    public void FindingText_NeverContainsTheRequester()
    {
        var rows = new[]
        {
            (Requester: SyntheticRequester, RequestedUtc: Now.AddDays(-3)),
            (Requester: SyntheticRequester, RequestedUtc: Now.AddDays(2)),
        };

        foreach (var row in rows)
        foreach (var finding in AllFindings(Evaluate(Input(new(rows.Length, row.RequestedUtc, Now), true))))
            Assert.DoesNotContain(SyntheticRequester, finding.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SameInput_EvaluatesDeterministically()
    {
        var input = Input(Requested(Now.AddDays(-10)));

        Assert.Equal(Evaluate(input)
                .ProtectionFindings,
            Evaluate(input)
                .ProtectionFindings);
    }
}
