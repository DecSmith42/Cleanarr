using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring.Rules;

public sealed class TimeSinceAddedScoringRuleTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly TimeSinceAddedScoringRule _rule = new();

    private static ScoringPolicyContext CreatePolicy(TimeSpan? maxAge = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
            MaxTimeSinceAddedForNormalization = maxAge ?? TimeSpan.FromDays(200),
        };

    private static MovieScoringInput CreateInput(DateTimeOffset? addedUtc) =>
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
                AddedUtc = addedUtc,
            },
        };

    [Fact]
    public void RuleId_IsStable() =>
        Assert.Equal(ScoringRuleIds.TimeSinceAdded, _rule.RuleId);

    [Fact]
    public void Evaluate_WithNullAddedDate_Throws()
    {
        var ex = Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(null), CreatePolicy(), AsOfUtc));

        Assert.Equal(ScoringRuleIds.TimeSinceAdded, ex.RuleId);
    }

    [Fact]
    public void Evaluate_AddedJustNow_ContributesZero()
    {
        var contribution = _rule.Evaluate(CreateInput(AsOfUtc), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_AddedAtNormalizationCap_ContributesMaximum()
    {
        var addedUtc = AsOfUtc - TimeSpan.FromDays(200);

        var contribution = _rule.Evaluate(CreateInput(addedUtc), CreatePolicy(TimeSpan.FromDays(200)), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_AddedBeyondNormalizationCap_ContributionIsClampedToOne()
    {
        var addedUtc = AsOfUtc - TimeSpan.FromDays(1000);

        var contribution = _rule.Evaluate(CreateInput(addedUtc), CreatePolicy(TimeSpan.FromDays(200)), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_AddedHalfwayToCap_ContributesHalf()
    {
        var addedUtc = AsOfUtc - TimeSpan.FromDays(100);

        var contribution = _rule.Evaluate(CreateInput(addedUtc), CreatePolicy(TimeSpan.FromDays(200)), AsOfUtc);

        Assert.Equal(0.5d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WithAddedDateInFuture_Throws()
    {
        var ex = Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(AsOfUtc.AddDays(1)), CreatePolicy(), AsOfUtc));

        Assert.Equal(ScoringRuleIds.TimeSinceAdded, ex.RuleId);
    }

    [Fact]
    public void Evaluate_AlwaysReturnsWeightOfOne()
    {
        var contribution = _rule.Evaluate(CreateInput(AsOfUtc.AddDays(-10)), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.Weight);
    }

    [Fact]
    public void Evaluate_IsDeterministic_ForSameInputs()
    {
        var input = CreateInput(AsOfUtc.AddDays(-50));
        var policy = CreatePolicy();

        var first = _rule.Evaluate(input, policy, AsOfUtc);
        var second = _rule.Evaluate(input, policy, AsOfUtc);

        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(null!, CreatePolicy(), AsOfUtc));
}
