using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;

namespace Cleanarr.Domain.Tests.Scoring;

public sealed class ScoreAggregatorTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private static ScoringPolicyContext CreatePolicy() =>
        new()
        {
            PolicyVersion = 3,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
        };

    private static MovieWatchAggregate CreateWatch(DateTimeOffset asOfUtc) =>
        new(3, 2, asOfUtc.AddDays(-10), asOfUtc.AddDays(-365), asOfUtc, asOfUtc);

    private static MovieScoringInput CreateInput(MovieWatchAggregate? watch = null) =>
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
                FileSizeBytes = 1_000_000,
                AddedUtc = AsOfUtc.AddYears(-1),
            },
            Watch = watch ?? CreateWatch(AsOfUtc),
            Ratings = new()
            {
                Critic = new(4, RatingScale.ZeroToTen),
                Audience = new(4, RatingScale.ZeroToTen, 200),
            },
        };

    private static ScoreAggregator CreateAggregator() =>
        new([
            new CriticRatingScoringRule(),
            new AudienceRatingScoringRule(),
            new TimeSinceLastWatchedScoringRule(),
            new TotalPlaysScoringRule(),
            new DistinctViewersScoringRule(),
            new TimeSinceAddedScoringRule(),
            new StorageImpactScoringRule(),
        ]);

    [Fact]
    public void Aggregate_WithNoEnabledRules_ProducesEmptyBreakdown()
    {
        var aggregator = CreateAggregator();

        var result = aggregator.Aggregate(CreateInput(), CreatePolicy(), [], AsOfUtc);

        Assert.True(result.CanScore);
        Assert.Empty(result.Breakdown!.Contributions);
        Assert.Equal(0d, result.Breakdown.TotalScore);
    }

    [Fact]
    public void Aggregate_AppliesConfiguredWeightPerRule()
    {
        var aggregator = CreateAggregator();

        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.CriticRating,
                Weight = 10,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.TotalPlays,
                Weight = 5,
            },
        };

        var result = aggregator.Aggregate(CreateInput(), CreatePolicy(), weights, AsOfUtc);

        Assert.True(result.CanScore);
        Assert.Equal(2, result.Breakdown!.Contributions.Count);
        Assert.Contains(result.Breakdown.Contributions, c => c.RuleId == ScoringRuleIds.CriticRating && c.Weight == 10);
        Assert.Contains(result.Breakdown.Contributions, c => c.RuleId == ScoringRuleIds.TotalPlays && c.Weight == 5);
    }

    [Fact]
    public void Aggregate_DisabledRuleIsNeverEvaluated_AndDoesNotAffectScore()
    {
        var aggregator = CreateAggregator();

        // Only enable critic rating; every other rule (including ones whose required data is missing)
        // must simply never run.
        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.CriticRating,
                Weight = 1,
            },
        };

        var input = CreateInput() with
        {
            Watch = null,
            File = new()
            {
                HasFile = true,
                AddedUtc = null,
            },
        };

        var result = aggregator.Aggregate(input, CreatePolicy(), weights, AsOfUtc);

        Assert.True(result.CanScore);
        Assert.Single(result.Breakdown!.Contributions);
    }

    [Fact]
    public void Aggregate_StampsPolicyVersionAndCalculatedAtFromInputs()
    {
        var aggregator = CreateAggregator();

        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.CriticRating,
                Weight = 1,
            },
        };

        var result = aggregator.Aggregate(CreateInput(), CreatePolicy(), weights, AsOfUtc);

        Assert.Equal(3, result.Breakdown!.PolicyVersion);
        Assert.Equal(AsOfUtc, result.Breakdown.CalculatedAtUtc);
    }

    [Fact]
    public void Aggregate_WhenEnabledRuleHasMissingRequiredData_ReturnsInsufficientData()
    {
        var aggregator = CreateAggregator();

        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.CriticRating,
                Weight = 1,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.TotalPlays,
                Weight = 1,
            },
        };

        var input = CreateInput() with
        {
            Watch = null,
        };

        var result = aggregator.Aggregate(input, CreatePolicy(), weights, AsOfUtc);

        Assert.False(result.CanScore);
        Assert.Null(result.Breakdown);
        Assert.Single(result.InsufficientDataReasons);
        Assert.Contains(ScoringRuleIds.TotalPlays, result.InsufficientDataReasons[0]);
    }

    [Fact]
    public void Aggregate_WithMultipleRulesMissingData_ReportsEveryReason_AndProducesNoPartialScore()
    {
        var aggregator = CreateAggregator();

        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.TotalPlays,
                Weight = 1,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.DistinctViewers,
                Weight = 1,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.TimeSinceAdded,
                Weight = 1,
            },
        };

        var input = CreateInput() with
        {
            Watch = null,
            File = new()
            {
                HasFile = true,
                AddedUtc = null,
            },
        };

        var result = aggregator.Aggregate(input, CreatePolicy(), weights, AsOfUtc);

        Assert.False(result.CanScore);
        Assert.Equal(3, result.InsufficientDataReasons.Count);
    }

    [Fact]
    public void Aggregate_WithDuplicateRuleWeights_Throws()
    {
        var aggregator = CreateAggregator();

        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.CriticRating,
                Weight = 1,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.CriticRating,
                Weight = 2,
            },
        };

        Assert.Throws<ArgumentException>(() => aggregator.Aggregate(CreateInput(), CreatePolicy(), weights, AsOfUtc));
    }

    [Fact]
    public void Aggregate_WithUnknownRuleId_Throws()
    {
        var aggregator = CreateAggregator();

        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = "not-a-real-rule",
                Weight = 1,
            },
        };

        Assert.Throws<ArgumentException>(() => aggregator.Aggregate(CreateInput(), CreatePolicy(), weights, AsOfUtc));
    }

    [Fact]
    public void Constructor_WithDuplicateRegisteredRuleIds_Throws() =>
        Assert.Throws<ArgumentException>(() => new ScoreAggregator(
            [new CriticRatingScoringRule(), new CriticRatingScoringRule()]));

    [Fact]
    public void Aggregate_IsDeterministic_ForSameInputs()
    {
        var aggregator = CreateAggregator();

        var weights = new[]
        {
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.CriticRating,
                Weight = 2,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.AudienceRating,
                Weight = 3,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.TimeSinceLastWatched,
                Weight = 4,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.TotalPlays,
                Weight = 1,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.DistinctViewers,
                Weight = 5,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.TimeSinceAdded,
                Weight = 1,
            },
            new ScoringRuleWeight
            {
                RuleId = ScoringRuleIds.StorageImpact,
                Weight = 1,
            },
        };

        var input = CreateInput();
        var policy = CreatePolicy();

        var first = aggregator.Aggregate(input, policy, weights, AsOfUtc);
        var second = aggregator.Aggregate(input, policy, weights, AsOfUtc);

        Assert.Equal(first.Breakdown!.TotalScore, second.Breakdown!.TotalScore);
    }

    [Fact]
    public void Aggregate_WithNullArguments_Throws()
    {
        var aggregator = CreateAggregator();

        Assert.Throws<ArgumentNullException>(() => aggregator.Aggregate(null!, CreatePolicy(), [], AsOfUtc));
        Assert.Throws<ArgumentNullException>(() => aggregator.Aggregate(CreateInput(), null!, [], AsOfUtc));
        Assert.Throws<ArgumentNullException>(() => aggregator.Aggregate(CreateInput(), CreatePolicy(), null!, AsOfUtc));
    }

    [Fact]
    public void Constructor_WithNullRules_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new ScoreAggregator(null!));
}
