using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Scoring;

public sealed class ScoreAggregationResultTests
{
    [Fact]
    public void Scored_ReturnsBreakdownAndCanScore()
    {
        var breakdown = new ScoreBreakdown
        {
            Contributions = [],
            PolicyVersion = 1,
            CalculatedAtUtc = DateTimeOffset.UtcNow,
        };

        var result = ScoreAggregationResult.Scored(breakdown);

        Assert.True(result.CanScore);
        Assert.Same(breakdown, result.Breakdown);
        Assert.Empty(result.InsufficientDataReasons);
    }

    [Fact]
    public void Scored_WithNullBreakdown_Throws() =>
        Assert.Throws<ArgumentNullException>(() => ScoreAggregationResult.Scored(null!));

    [Fact]
    public void InsufficientData_ReturnsNoBreakdownAndCannotScore()
    {
        var result = ScoreAggregationResult.InsufficientData("watch data missing");

        Assert.False(result.CanScore);
        Assert.Null(result.Breakdown);
        Assert.Single(result.InsufficientDataReasons);
    }

    [Fact]
    public void InsufficientData_WithNoReasons_Throws() =>
        Assert.Throws<ArgumentException>(() => ScoreAggregationResult.InsufficientData());
}
