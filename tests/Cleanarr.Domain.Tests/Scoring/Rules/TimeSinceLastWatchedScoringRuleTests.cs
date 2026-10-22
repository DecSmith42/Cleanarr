using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring.Rules;

public sealed class TimeSinceLastWatchedScoringRuleTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly TimeSinceLastWatchedScoringRule _rule = new();

    private static ScoringPolicyContext CreatePolicy(TimeSpan? maxAge = null, double? neverWatchedValue = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
            MaxTimeSinceLastWatchedForNormalization = maxAge ?? TimeSpan.FromDays(100),
            NeverWatchedNormalizedValue = neverWatchedValue ?? 1d,
        };

    private static MovieWatchAggregate CreateWatch(DateTimeOffset? lastWatchedUtc) =>
        new(lastWatchedUtc is null
                ? 0
                : 3,
            lastWatchedUtc is null
                ? 0
                : 2,
            lastWatchedUtc,
            AsOfUtc.AddDays(-365),
            AsOfUtc,
            AsOfUtc);

    private static MovieScoringInput CreateInput(MovieWatchAggregate? watch) =>
        new()
        {
            Identity = new()
            {
                TmdbId = 1,
            },
            Release = new()
            {
                DigitalReleaseUtc = AsOfUtc.AddYears(-1),
            },
            File = new()
            {
                HasFile = true,
                AddedUtc = AsOfUtc.AddYears(-1),
            },
            Watch = watch,
        };

    [Fact]
    public void RuleId_IsStable() =>
        Assert.Equal(ScoringRuleIds.TimeSinceLastWatched, _rule.RuleId);

    [Fact]
    public void Evaluate_WithNullWatch_Throws()
    {
        var ex = Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(null), CreatePolicy(), AsOfUtc));

        Assert.Equal(ScoringRuleIds.TimeSinceLastWatched, ex.RuleId);
    }

    [Theory]
    [InlineData(1d)]
    [InlineData(0.5d)]
    [InlineData(0d)]
    public void Evaluate_NeverWatched_UsesConfiguredExplicitValue(double neverWatchedValue)
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(null)),
            CreatePolicy(neverWatchedValue: neverWatchedValue),
            AsOfUtc);

        Assert.Equal(neverWatchedValue, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_NoPlaysInLookback_ExplainsTheWindowRatherThanClaimingNeverWatched()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(null)), CreatePolicy(), AsOfUtc);

        Assert.StartsWith("No plays in the lookback window since 2023-06-16",
            contribution.Explanation,
            StringComparison.Ordinal);
        Assert.DoesNotContain("never", contribution.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Evaluate_WatchedJustNow_ContributesZero()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(AsOfUtc)), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WatchedAtNormalizationCap_ContributesMaximum()
    {
        var lastWatched = AsOfUtc - TimeSpan.FromDays(100);

        var contribution = _rule.Evaluate(CreateInput(CreateWatch(lastWatched)),
            CreatePolicy(TimeSpan.FromDays(100)),
            AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WatchedBeyondNormalizationCap_ContributionIsClampedToOne()
    {
        var lastWatched = AsOfUtc - TimeSpan.FromDays(400);

        var contribution = _rule.Evaluate(CreateInput(CreateWatch(lastWatched)),
            CreatePolicy(TimeSpan.FromDays(100)),
            AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WatchedHalfwayToCap_ContributesHalf()
    {
        var lastWatched = AsOfUtc - TimeSpan.FromDays(50);

        var contribution = _rule.Evaluate(CreateInput(CreateWatch(lastWatched)),
            CreatePolicy(TimeSpan.FromDays(100)),
            AsOfUtc);

        Assert.Equal(0.5d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WithLastWatchedInFuture_Throws()
    {
        var lastWatched = AsOfUtc.AddDays(1);

        var ex = Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(CreateWatch(lastWatched)), CreatePolicy(), AsOfUtc));

        Assert.Equal(ScoringRuleIds.TimeSinceLastWatched, ex.RuleId);
    }

    [Fact]
    public void Evaluate_AlwaysReturnsWeightOfOne()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(null)), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.Weight);
    }

    [Fact]
    public void Evaluate_IsDeterministic_ForSameInputs()
    {
        var input = CreateInput(CreateWatch(AsOfUtc.AddDays(-30)));
        var policy = CreatePolicy();

        var first = _rule.Evaluate(input, policy, AsOfUtc);
        var second = _rule.Evaluate(input, policy, AsOfUtc);

        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(null!, CreatePolicy(), AsOfUtc));
}
