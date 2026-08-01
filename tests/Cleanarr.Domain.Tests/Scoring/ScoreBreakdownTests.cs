using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Scoring;

public sealed class ScoreBreakdownTests
{
    [Fact]
    public void TotalScore_SumsEveryContribution()
    {
        var breakdown = new ScoreBreakdown
        {
            Contributions =
            [
                new()
                {
                    RuleId = "a",
                    DisplayName = "A",
                    NormalizedValue = 0.5,
                    Weight = 10,
                    Explanation = "x",
                },
                new()
                {
                    RuleId = "b",
                    DisplayName = "B",
                    NormalizedValue = 1.0,
                    Weight = 4,
                    Explanation = "y",
                },
            ],
            PolicyVersion = 1,
            CalculatedAtUtc = DateTimeOffset.UtcNow,
        };

        Assert.Equal(9, breakdown.TotalScore);
    }

    [Fact]
    public void TotalScore_WithNoContributions_IsZero()
    {
        var breakdown = new ScoreBreakdown
        {
            Contributions = [],
            PolicyVersion = 1,
            CalculatedAtUtc = DateTimeOffset.UtcNow,
        };

        Assert.Equal(0, breakdown.TotalScore);
    }

    [Fact]
    public void Constructor_WithPolicyVersionBelowOne_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScoreBreakdown
        {
            Contributions = [],
            PolicyVersion = 0,
            CalculatedAtUtc = DateTimeOffset.UtcNow,
        });
}
