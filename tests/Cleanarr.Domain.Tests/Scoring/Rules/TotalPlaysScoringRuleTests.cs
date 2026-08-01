using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring.Rules;

public sealed class TotalPlaysScoringRuleTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly TotalPlaysScoringRule _rule = new();

    private static ScoringPolicyContext CreatePolicy(int? cap = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
            TotalPlaysNormalizationCap = cap ?? 20,
        };

    private static MovieWatchAggregate CreateWatch(int totalPlays) =>
        new(totalPlays,
            Math.Min(totalPlays, 1),
            totalPlays > 0
                ? AsOfUtc.AddDays(-5)
                : null,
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
        Assert.Equal(ScoringRuleIds.TotalPlays, _rule.RuleId);

    [Fact]
    public void Evaluate_WithNullWatch_Throws()
    {
        var ex = Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(null), CreatePolicy(), AsOfUtc));

        Assert.Equal(ScoringRuleIds.TotalPlays, ex.RuleId);
    }

    [Fact]
    public void Evaluate_WithZeroPlays_ContributesMaximum()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(0)), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithPlaysAtCap_ContributesZero()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(20)), CreatePolicy(20), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithPlaysBeyondCap_ContributionIsClampedToZero()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(100)), CreatePolicy(20), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithHalfOfCapPlays_ContributesHalf()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(10)), CreatePolicy(20), AsOfUtc);

        Assert.Equal(0.5d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_AlwaysReturnsWeightOfOne()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(5)), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.Weight);
    }

    [Fact]
    public void Evaluate_IsDeterministic_ForSameInputs()
    {
        var input = CreateInput(CreateWatch(7));
        var policy = CreatePolicy();

        var first = _rule.Evaluate(input, policy, AsOfUtc);
        var second = _rule.Evaluate(input, policy, AsOfUtc);

        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(null!, CreatePolicy(), AsOfUtc));
}
