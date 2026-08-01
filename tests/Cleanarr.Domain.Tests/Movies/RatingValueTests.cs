using Cleanarr.Domain.Movies;

namespace Cleanarr.Domain.Tests.Movies;

public sealed class RatingValueTests
{
    [Theory]
    [InlineData(0, RatingScale.ZeroToTen)]
    [InlineData(10, RatingScale.ZeroToTen)]
    [InlineData(7.5, RatingScale.ZeroToTen)]
    [InlineData(0, RatingScale.ZeroToHundred)]
    [InlineData(100, RatingScale.ZeroToHundred)]
    [InlineData(60, RatingScale.ZeroToHundred)]
    public void Constructor_WithScoreWithinScale_Succeeds(double score, RatingScale scale)
    {
        var rating = new RatingValue((decimal)score, scale);

        Assert.Equal((decimal)score, rating.Score);
    }

    [Theory]
    [InlineData(-1, RatingScale.ZeroToTen)]
    [InlineData(10.1, RatingScale.ZeroToTen)]
    [InlineData(-1, RatingScale.ZeroToHundred)]
    [InlineData(100.1, RatingScale.ZeroToHundred)]
    public void Constructor_WithScoreOutsideScale_Throws(double score, RatingScale scale) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingValue((decimal)score, scale));

    [Fact]
    public void Constructor_WithNegativeVoteCount_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RatingValue(5, RatingScale.ZeroToTen, -1));

    [Theory]
    [InlineData(5, RatingScale.ZeroToTen, 0.5)]
    [InlineData(60, RatingScale.ZeroToHundred, 0.6)]
    public void NormalizedScore_ScalesToZeroOneRange(double score, RatingScale scale, double expected)
    {
        var rating = new RatingValue((decimal)score, scale);

        Assert.Equal(expected, rating.NormalizedScore, 10);
    }

    [Fact]
    public void Equals_WithSameValues_AreEqual()
    {
        var asOf = DateTimeOffset.UtcNow;
        var a = new RatingValue(7, RatingScale.ZeroToTen, 100, asOf);
        var b = new RatingValue(7, RatingScale.ZeroToTen, 100, asOf);

        Assert.Equal(a, b);
    }
}
