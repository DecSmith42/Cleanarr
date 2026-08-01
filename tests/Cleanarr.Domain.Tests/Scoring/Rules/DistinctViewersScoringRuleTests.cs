using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring.Rules;

public sealed class DistinctViewersScoringRuleTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly DistinctViewersScoringRule _rule = new();
    private readonly TotalPlaysScoringRule _totalPlaysRule = new();

    private static ScoringPolicyContext CreatePolicy(int? cap = null, int? totalPlaysCap = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
            DistinctViewersNormalizationCap = cap ?? 5,
            TotalPlaysNormalizationCap = totalPlaysCap ?? 20,
        };

    private static MovieWatchAggregate CreateWatch(int totalPlays, int distinctViewers) =>
        new(totalPlays,
            distinctViewers,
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
        Assert.Equal(ScoringRuleIds.DistinctViewers, _rule.RuleId);

    [Fact]
    public void Evaluate_WithNullWatch_Throws()
    {
        var ex = Assert.Throws<ScoringDataUnavailableException>(() =>
            _rule.Evaluate(CreateInput(null), CreatePolicy(), AsOfUtc));

        Assert.Equal(ScoringRuleIds.DistinctViewers, ex.RuleId);
    }

    [Fact]
    public void Evaluate_WithZeroViewers_ContributesMaximum()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(0, 0)), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithViewersAtCap_ContributesZero()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(5, 5)), CreatePolicy(5), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithViewersBeyondCap_ContributionIsClampedToZero()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(20, 20)), CreatePolicy(5), AsOfUtc);

        Assert.Equal(0d, contribution.NormalizedValue);
    }

    [Fact]
    public void Evaluate_AlwaysReturnsWeightOfOne()
    {
        var contribution = _rule.Evaluate(CreateInput(CreateWatch(3, 2)), CreatePolicy(), AsOfUtc);

        Assert.Equal(1d, contribution.Weight);
    }

    [Fact]
    public void Evaluate_IsDeterministic_ForSameInputs()
    {
        var input = CreateInput(CreateWatch(4, 2));
        var policy = CreatePolicy();

        var first = _rule.Evaluate(input, policy, AsOfUtc);
        var second = _rule.Evaluate(input, policy, AsOfUtc);

        Assert.Equal(first.NormalizedValue, second.NormalizedValue);
    }

    [Fact]
    public void Evaluate_WithNullInput_Throws() =>
        Assert.Throws<ArgumentNullException>(() => _rule.Evaluate(null!, CreatePolicy(), AsOfUtc));

    [Fact]
    public void Evaluate_WeighsDistinctViewersMoreStronglyThanRepeatPlays_UnderDefaultPolicy()
    {
        // Going from 1 to 2 distinct viewers (still 2 total plays) should move the distinct-viewers
        // normalized value more than going from 1 to 2 total plays by the same single viewer moves the
        // total-plays normalized value, given the default policy caps.
        var policy = CreatePolicy();

        var oneViewerOnePlay = CreateWatch(1, 1);
        var twoViewersTwoPlays = CreateWatch(2, 2);
        var oneViewerTwoPlays = CreateWatch(2, 1);

        var distinctViewersDelta = _rule.Evaluate(CreateInput(oneViewerOnePlay), policy, AsOfUtc)
                                       .NormalizedValue -
                                   _rule.Evaluate(CreateInput(twoViewersTwoPlays), policy, AsOfUtc)
                                       .NormalizedValue;

        var totalPlaysDelta = _totalPlaysRule.Evaluate(CreateInput(oneViewerOnePlay), policy, AsOfUtc)
                                  .NormalizedValue -
                              _totalPlaysRule.Evaluate(CreateInput(oneViewerTwoPlays), policy, AsOfUtc)
                                  .NormalizedValue;

        Assert.True(distinctViewersDelta > totalPlaysDelta,
            $"Expected distinct-viewers delta ({distinctViewersDelta}) to exceed total-plays delta ({totalPlaysDelta}).");
    }
}
