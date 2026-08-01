using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Scoring;

public sealed class ScoringRuleWeightTests
{
    [Fact]
    public void Constructor_WithValidValues_Succeeds()
    {
        var weight = new ScoringRuleWeight
        {
            RuleId = "critic-rating",
            Weight = 5,
        };

        Assert.Equal("critic-rating", weight.RuleId);
        Assert.Equal(5, weight.Weight);
    }

    [Fact]
    public void Constructor_WithZeroWeight_Succeeds()
    {
        var weight = new ScoringRuleWeight
        {
            RuleId = "critic-rating",
            Weight = 0,
        };

        Assert.Equal(0, weight.Weight);
    }

    [Fact]
    public void Constructor_WithNegativeWeight_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScoringRuleWeight
        {
            RuleId = "critic-rating",
            Weight = -1,
        });

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_WithEmptyRuleId_Throws(string ruleId) =>
        Assert.Throws<ArgumentException>(() => new ScoringRuleWeight
        {
            RuleId = ruleId,
            Weight = 1,
        });
}
