using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring.Rules;

public sealed class StorageImpactScoringRuleTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly StorageImpactScoringRule _rule = new();

    private static ScoringPolicyContext CreatePolicy(long? capBytes = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
            StorageImpactNormalizationCapBytes = capBytes ?? 10_000_000_000,
        };

    private static MovieScoringInput CreateInput(bool hasFile, long? fileSizeBytes) =>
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
                HasFile = hasFile,
                FileSizeBytes = fileSizeBytes,
                AddedUtc = AsOfUtc.AddYears(-1),
            },
        };

    [Fact]
    public void RuleId_IsStable() =>
        Assert.Equal(ScoringRuleIds.StorageImpact, _rule.RuleId);

    [Fact]
    public void Evaluate_WithNoFile_Throws()
    {
        var ex = Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(false, null), CreatePolicy(), AsOfUtc));

        Assert.Equal(ScoringRuleIds.StorageImpact, ex.RuleId);
    }

    [Fact]
    public void Evaluate_WithFileButNoKnownSize_Throws() =>
        Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(true, null), CreatePolicy(), AsOfUtc));

    [Fact]
    public void Evaluate_WithZeroBytes_ContributesZero()
    {
        var contribution = _rule.Evaluate(CreateInput(true, 0), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithSizeAtCap_ContributesMaximum()
    {
        var contribution = _rule.Evaluate(CreateInput(true, 10_000_000_000), CreatePolicy(10_000_000_000), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WithSizeBeyondCap_ContributionIsClampedToOne()
    {
        var contribution = _rule.Evaluate(CreateInput(true, 100_000_000_000), CreatePolicy(10_000_000_000), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WithHalfOfCapSize_ContributesHalf()
    {
        var contribution = _rule.Evaluate(CreateInput(true, 5_000_000_000), CreatePolicy(10_000_000_000), AsOfUtc);

        Assert.Equal(0.5d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_AlwaysReturnsWeightOfOne()
    {
        var contribution = _rule.Evaluate(CreateInput(true, 1_000), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.Weight);
    }

    [Fact]
    public void Evaluate_IsDeterministic_ForSameInputs()
    {
        var input = CreateInput(true, 2_500_000_000);
        var policy = CreatePolicy();

        var first = _rule.Evaluate(input, policy, AsOfUtc);
        var second = _rule.Evaluate(input, policy, AsOfUtc);

        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(null!, CreatePolicy(), AsOfUtc));
}
