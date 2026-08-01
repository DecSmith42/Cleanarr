using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Scoring;

public sealed class ScoreContributionTests
{
    [Fact]
    public void WeightedContribution_MultipliesNormalizedValueByWeight()
    {
        var contribution = new ScoreContribution
        {
            RuleId = "critic-rating",
            DisplayName = "Critic rating",
            NormalizedValue = 0.5,
            Weight = 10,
            Explanation = "Below-average critic score.",
        };

        Assert.Equal(5, contribution.WeightedContribution);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void Constructor_WithNormalizedValueOutsideZeroOne_Throws(double normalizedValue) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScoreContribution
        {
            RuleId = "r",
            DisplayName = "R",
            NormalizedValue = normalizedValue,
            Weight = 1,
            Explanation = "x",
        });

    [Fact]
    public void Constructor_WithNegativeWeight_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScoreContribution
        {
            RuleId = "r",
            DisplayName = "R",
            NormalizedValue = 0.5,
            Weight = -1,
            Explanation = "x",
        });
}
