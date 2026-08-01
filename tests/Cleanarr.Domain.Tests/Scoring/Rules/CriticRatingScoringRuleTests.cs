using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring.Rules;

public sealed class CriticRatingScoringRuleTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly CriticRatingScoringRule _rule = new();

    private static ScoringPolicyContext CreatePolicy() =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
        };

    private static MovieScoringInput CreateInput(MovieRatings? ratings) =>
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
            Ratings = ratings,
        };

    [Fact]
    public void RuleId_IsStable() =>
        Assert.Equal(ScoringRuleIds.CriticRating, _rule.RuleId);

    [Fact]
    public void Evaluate_WithNoRatings_ContributesZero()
    {
        var contribution = _rule.Evaluate(CreateInput(null), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNoCriticRating_ContributesZero()
    {
        var ratings = new MovieRatings
        {
            Critic = null,
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Theory]
    [InlineData(10, 0d)] // perfect score: no cleanup pressure
    [InlineData(0, 1d)] // worst score: maximum cleanup pressure
    [InlineData(7, 0.3d)] // 70% favorable -> 30% pressure
    public void Evaluate_WithCriticRating_InvertsNormalizedScore(double score, double expectedNormalized)
    {
        var ratings = new MovieRatings
        {
            Critic = new((decimal)score, RatingScale.ZeroToTen),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(), AsOfUtc);

        Assert.Equal(expectedNormalized, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WithHundredScale_NormalizesCorrectly()
    {
        var ratings = new MovieRatings
        {
            Critic = new(80, RatingScale.ZeroToHundred),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(), AsOfUtc);

        Assert.Equal(0.2d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_AlwaysReturnsWeightOfOne()
    {
        var contribution = _rule.Evaluate(CreateInput(null), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.Weight);
    }

    [Fact]
    public void Evaluate_IsDeterministic_ForSameInputs()
    {
        var ratings = new MovieRatings
        {
            Critic = new(6, RatingScale.ZeroToTen),
        };

        var input = CreateInput(ratings);
        var policy = CreatePolicy();

        var first = _rule.Evaluate(input, policy, AsOfUtc);
        var second = _rule.Evaluate(input, policy, AsOfUtc);

        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
        Assert.Equal(first.Explanation, second.Explanation);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(null!, CreatePolicy(), AsOfUtc));

    [Fact]
    public void Evaluate_WithNullPolicy_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(CreateInput(null), null!, AsOfUtc));
}
