using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring.Rules;

public sealed class AudienceRatingScoringRuleTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly AudienceRatingScoringRule _rule = new();

    private static ScoringPolicyContext CreatePolicy(int? minimumVoteCount = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
            MinimumVoteCountForRatingConfidence = minimumVoteCount ?? 100,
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
        Assert.Equal(ScoringRuleIds.AudienceRating, _rule.RuleId);

    [Fact]
    public void Evaluate_WithNoRatings_ContributesZero()
    {
        var contribution = _rule.Evaluate(CreateInput(null), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNoAudienceRating_ContributesZero()
    {
        var ratings = new MovieRatings
        {
            Audience = null,
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNullVoteCount_ContributesZero()
    {
        var ratings = new MovieRatings
        {
            Audience = new(2, RatingScale.ZeroToTen),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithZeroVoteCount_ContributesZero()
    {
        var ratings = new MovieRatings
        {
            Audience = new(2, RatingScale.ZeroToTen, 0),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithVoteCountAtOrAboveThreshold_UsesFullConfidence()
    {
        // Low rating (2/10 = 20% favorable -> 80% raw pressure) with ample votes: full confidence applied.
        var ratings = new MovieRatings
        {
            Audience = new(2, RatingScale.ZeroToTen, 500),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(100), AsOfUtc);

        Assert.Equal(0.8d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WithVoteCountBelowThreshold_ScalesDownContribution()
    {
        // Same 2/10 rating, but only 10 of the required 100 votes: confidence is 10%.
        var ratings = new MovieRatings
        {
            Audience = new(2, RatingScale.ZeroToTen, 10),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(100), AsOfUtc);

        Assert.Equal(0.08d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_WithVoteCountExactlyAtThreshold_UsesFullConfidence()
    {
        var ratings = new MovieRatings
        {
            Audience = new(0, RatingScale.ZeroToTen, 100),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(100), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
    }

    [Fact]
    public void Evaluate_ConfidenceIsCappedAtOneEvenWithExcessVotes()
    {
        var ratings = new MovieRatings
        {
            Audience = new(0, RatingScale.ZeroToTen, 1_000_000),
        };

        var contribution = _rule.Evaluate(CreateInput(ratings), CreatePolicy(100), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue, 10);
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
            Audience = new(4, RatingScale.ZeroToTen, 40),
        };

        var input = CreateInput(ratings);
        var policy = CreatePolicy();

        var first = _rule.Evaluate(input, policy, AsOfUtc);
        var second = _rule.Evaluate(input, policy, AsOfUtc);

        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(null!, CreatePolicy(), AsOfUtc));
}
