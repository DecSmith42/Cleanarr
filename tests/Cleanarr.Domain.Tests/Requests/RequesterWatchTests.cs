using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Scoring.Rules;
using Cleanarr.Domain.Television;

namespace Cleanarr.Domain.Tests.Requests;

/// <summary>Design 09 §5 and §12.2: the requester rules' value, explanations, unavailable data and defaults.</summary>
public sealed class RequesterWatchTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2026, 9, 19, 0, 0, 0, TimeSpan.Zero);

    // Value

    [Fact]
    public void NoRequesters_ScoresZero_WithTheNotRequestedText()
    {
        var contribution = Movie(RequesterWatchSummary.NotRequested);

        Assert.Equal(0d, contribution.NormalizedValue);
        Assert.Equal(RequesterWatchText.NotRequested, contribution.Explanation);
        Assert.Equal("Requester has not watched", contribution.DisplayName);
        Assert.Equal(ScoringRuleIds.RequesterUnwatched, contribution.RuleId);
    }

    [Theory]
    [InlineData(1, 1, 0, 0, 0, 0, 1d)]
    [InlineData(4, 1, 1, 1, 1, 0, 0.25d)]
    [InlineData(2, 1, 0, 0, 0, 1, 0.5d)]
    [InlineData(3, 0, 3, 0, 0, 0, 0d)]
    [InlineData(2, 0, 0, 0, 0, 2, 0d)] // Every requester unmatched: denominator only, so no pressure (O2).
    [InlineData(2, 0, 0, 2, 0, 0, 0d)]
    [InlineData(2, 0, 0, 0, 2, 0, 0d)]
    public void Value_IsNotWatchedOverRequesters(
        int requesters,
        int notWatched,
        int watched,
        int tooRecent,
        int beforeLookback,
        int unmatched,
        double expected)
    {
        var summary = Summary(requesters, notWatched, watched, tooRecent, beforeLookback, unmatched);

        Assert.Equal(expected, Movie(summary).NormalizedValue, 10);
        Assert.Equal(expected, Series(summary).NormalizedValue, 10);
    }

    [Fact]
    public void Value_IsTheSameForIdenticalInputs()
    {
        var summary = Summary(3, 1, 1, 0, 0, 1);

        Assert.Equal(Movie(summary), Movie(summary));
        Assert.Equal(Series(summary), Series(summary));
    }

    // Unavailable data

    [Fact]
    public void NullSummary_MakesTheMovieInsufficientData()
    {
        var aggregator = new ScoreAggregator([new RequesterUnwatchedScoringRule()]);

        var result = aggregator.Aggregate(MovieInput(null),
            Policy(),
            [new() { RuleId = ScoringRuleIds.RequesterUnwatched, Weight = 2 }],
            AsOfUtc);

        Assert.False(result.CanScore);
        var reason = Assert.Single(result.InsufficientDataReasons);
        Assert.Contains("(requester-unwatched)", reason, StringComparison.Ordinal);
        Assert.Contains(RequesterWatchText.Unavailable, reason, StringComparison.Ordinal);
    }

    [Fact]
    public void InconsistentSummary_ThrowsScoringDataUnavailable()
    {
        var inconsistent = Summary(3, 1, 0, 0, 0, 0);

        Assert.False(inconsistent.IsConsistent);

        var exception = Assert.Throws<ScoringDataUnavailableException>(() => Movie(inconsistent));
        Assert.Equal(ScoringRuleIds.RequesterUnwatched, exception.RuleId);
        Assert.False(Summary(-1, -1, 0, 0, 0, 0).IsConsistent);
    }

    [Fact]
    public void ZeroRequests_ScoresZero_WithoutAnyUserList()
    {
        // The gatherer gives an unrequested item the zero summary even when a user list failed (design 09 §5.2).
        var aggregator = new ScoreAggregator([new RequesterUnwatchedScoringRule()]);

        var result = aggregator.Aggregate(MovieInput(RequesterWatchSummary.NotRequested),
            Policy(),
            [new() { RuleId = ScoringRuleIds.RequesterUnwatched, Weight = 3 }],
            AsOfUtc);

        Assert.True(result.CanScore);
        Assert.Equal(0d, result.Breakdown!.TotalScore);
    }

    [Fact]
    public void SeriesRule_NullSummary_IsAScoringFinding_NeverAThrow()
    {
        var policy = SeriesPolicyWithRequesterRule();

        var evaluation = new SeriesEvaluator().Evaluate(SeriesInput(null), policy, [], AsOfUtc);

        Assert.Null(evaluation.TotalScore);
        var finding = Assert.Single(evaluation.ScoringFindings);
        Assert.Equal("scoring-tv-requester-unwatched", finding.Code);
        Assert.Equal(RequesterWatchText.Unavailable, finding.Message);
        Assert.Empty(evaluation.EligibilityFindings);
        Assert.Empty(evaluation.ProtectionFindings);
    }

    [Fact]
    public void SeriesRule_Scored_AddsItsWeightedValue()
    {
        var policy = SeriesPolicyWithRequesterRule(3);

        var evaluation = new SeriesEvaluator().Evaluate(SeriesInput(Summary(2, 1, 1, 0, 0, 0)), policy, [], AsOfUtc);

        var contribution = Assert.Single(evaluation.Contributions);
        Assert.Equal(0.5, contribution.NormalizedValue);
        Assert.Equal(1.5, evaluation.TotalScore);
        Assert.Equal(RequesterWatchText.SomeNotWatched, contribution.Explanation);
    }

    // Explanations (§5.3)

    public static TheoryData<RequesterWatchSummary, string> Explanations() =>
        new()
        {
            { RequesterWatchSummary.NotRequested, RequesterWatchText.NotRequested },
            { Summary(2, 2, 0, 0, 0, 0), RequesterWatchText.NoneWatched },
            { Summary(2, 1, 1, 0, 0, 0), RequesterWatchText.SomeNotWatched },
            { Summary(2, 0, 1, 0, 0, 1), RequesterWatchText.Unmatched },
            { Summary(2, 0, 1, 0, 1, 0), RequesterWatchText.RequestBeforeLookback },
            { Summary(2, 0, 1, 1, 0, 0), RequesterWatchText.TooRecent },
            { Summary(2, 0, 2, 0, 0, 0), RequesterWatchText.AllWatched },
            { Summary(3, 0, 0, 1, 1, 1), RequesterWatchText.Unmatched },
            { Summary(2, 0, 0, 1, 1, 0), RequesterWatchText.RequestBeforeLookback },

            // NotWatched > 0 with another non-empty bucket: the first qualifier that applies is appended.
            { Summary(2, 1, 0, 0, 0, 1), RequesterWatchText.SomeNotWatched + " " + RequesterWatchText.Unmatched },
            {
                Summary(2, 1, 0, 0, 1, 0),
                RequesterWatchText.SomeNotWatched + " " + RequesterWatchText.RequestBeforeLookback
            },
            { Summary(2, 1, 0, 1, 0, 0), RequesterWatchText.SomeNotWatched + " " + RequesterWatchText.TooRecent },
            { Summary(4, 1, 0, 1, 1, 1), RequesterWatchText.SomeNotWatched + " " + RequesterWatchText.Unmatched },
        };

    [Theory]
    [MemberData(nameof(Explanations))]
    public void Explanation_IsTheFirstTextThatApplies(RequesterWatchSummary summary, string expected)
    {
        Assert.Equal(expected, RequesterWatchText.For(summary));
        Assert.Equal(expected, Movie(summary).Explanation);
    }

    [Fact]
    public void Texts_ContainNoDigits()
    {
        Assert.All(RequesterWatchText.All.Append(RequesterWatchText.Unavailable),
            text => Assert.DoesNotContain(text, char.IsAsciiDigit));
    }

    // Policy defaults and limits

    [Fact]
    public void RuleIds_AreKnownAndTheSeriesRuleIsAppendedLast()
    {
        Assert.Contains(ScoringRuleIds.RequesterUnwatched, ScoringRuleIds.All);
        Assert.Equal(SeriesRuleIds.RequesterUnwatched, SeriesRuleIds.All[^1]);
        Assert.Equal("requester-unwatched", ScoringRuleIds.RequesterUnwatched);
        Assert.Equal("tv-requester-unwatched", SeriesRuleIds.RequesterUnwatched);
        Assert.Equal(ScoringRuleIds.All.Count, ScoringRuleIds.All.Distinct().Count());
    }

    [Fact]
    public void NewSeriesPolicy_HasTheRequesterRuleDisabledAndThirtyDays()
    {
        var policy = new SeriesPolicy();

        policy.Validate();
        Assert.False(policy.RuleSettings.Single(s => s.RuleId == SeriesRuleIds.RequesterUnwatched).IsEnabled);
        Assert.All(policy.RuleSettings.Where(s => s.RuleId != SeriesRuleIds.RequesterUnwatched),
            s => Assert.True(s.IsEnabled));
        Assert.Equal(TimeSpan.FromDays(30), policy.RequesterWatchMinimumRequestAge);
        Assert.Equal(TimeSpan.FromDays(30), Policy().RequesterWatchMinimumRequestAge);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3650, true)]
    [InlineData(3651, false)]
    [InlineData(-1, false)]
    public void MinimumRequestAge_IsFromZeroTo3650Days(int days, bool valid)
    {
        var age = TimeSpan.FromDays(days);
        var series = new SeriesPolicy { RequesterWatchMinimumRequestAge = age };

        if (valid)
        {
            series.Validate();
            Assert.Equal(age, (Policy() with { RequesterWatchMinimumRequestAge = age }).RequesterWatchMinimumRequestAge);
        }
        else
        {
            Assert.Throws<ArgumentException>(series.Validate);
            Assert.Throws<ArgumentOutOfRangeException>(() => Policy() with { RequesterWatchMinimumRequestAge = age });
        }
    }

    private static RequesterWatchSummary Summary(
        int requesters,
        int notWatched,
        int watched,
        int tooRecent,
        int beforeLookback,
        int unmatched) =>
        new()
        {
            Requesters = requesters,
            NotWatched = notWatched,
            Watched = watched,
            TooRecent = tooRecent,
            RequestBeforeLookback = beforeLookback,
            Unmatched = unmatched,
        };

    private static ScoreContribution Movie(RequesterWatchSummary summary) =>
        new RequesterUnwatchedScoringRule().Evaluate(MovieInput(summary), Policy(), AsOfUtc);

    private static ScoreContribution Series(RequesterWatchSummary summary) =>
        new SeriesRequesterUnwatchedRule().Evaluate(SeriesInput(summary), new(), AsOfUtc);

    private static ScoringPolicyContext Policy() =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.Zero,
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.Zero,
            FreeSpaceBufferBytes = 0,
        };

    private static SeriesPolicy SeriesPolicyWithRequesterRule(double weight = 1) =>
        new()
        {
            RuleSettings = SeriesRuleIds
                .All
                .Select(id => new SeriesRuleSetting(id, weight, id == SeriesRuleIds.RequesterUnwatched))
                .ToArray(),
        };

    private static MovieScoringInput MovieInput(RequesterWatchSummary? summary) =>
        new()
        {
            Identity = new()
            {
                TmdbId = 1,
            },
            Release = new(),
            File = new()
            {
                HasFile = true,
                FileSizeBytes = 1,
                AddedUtc = AsOfUtc.AddYears(-1),
            },
            RequesterWatch = summary,
        };

    private static SeriesScoringInput SeriesInput(RequesterWatchSummary? summary) =>
        new()
        {
            Identity = new(1, 101, 201, null),
            Title = "Synthetic series",
            Lifecycle = SeriesLifecycle.Ended,
            SeriesAddedUtc = AsOfUtc.AddYears(-2),
            Episodes = [new(1, 1, 1, AsOfUtc.AddYears(-1), 10)],
            Files = [new(10, 1000, AsOfUtc.AddYears(-1))],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = AsOfUtc,
            Watch = new(0, 0, null, AsOfUtc.AddDays(-365), AsOfUtc),
            RequesterWatch = summary,
        };
}
