using Cleanarr.Domain.Television;

namespace Cleanarr.Domain.Tests.Television;

/// <summary>Design 06 section 6.3: the Season protection kind on series and season evaluation.</summary>
public sealed class SeasonProtectionRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 19, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Three ended, old, fully watched-out seasons of TVDb series 100, one file each.</summary>
    private static SeriesScoringInput ThreeSeasons() =>
        new()
        {
            Identity = new(1, 100, 200, "tt123"),
            Title = "Synthetic series",
            Year = 2000,
            Lifecycle = SeriesLifecycle.Ended,
            SeriesType = "standard",
            SeriesAddedUtc = Now.AddYears(-2),
            Episodes =
            [
                new(1, 1, 1, Now.AddYears(-1), 10),
                new(2, 2, 1, Now.AddYears(-1), 20),
                new(3, 3, 1, Now.AddYears(-1), 30),
            ],
            Files =
            [
                new(10, 100, Now.AddYears(-1)),
                new(20, 200, Now.AddYears(-1)),
                new(30, 300, Now.AddYears(-1)),
            ],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = Now,
            MetadataComplete = true,
            MetadataAsOfUtc = Now,
            AudienceRating = 2,
            AudienceVotes = 100,
            Watch = new(0, 0, null, Now.AddDays(-365), Now),
        };

    private static SeriesProtectionRule SeasonRule(int tvdbId, int? seasonNumber, string label = "Keep it") =>
        new(Guid.NewGuid(), SeriesProtectionKind.Season, tvdbId, null, label, seasonNumber);

    private static (SeriesEvaluation Series, IReadOnlyList<SeasonEvaluation> Seasons) Evaluate(
        SeriesScoringInput input,
        IReadOnlyList<SeriesProtectionRule> rules)
    {
        var policy = new SeriesPolicy();
        var series = new SeriesEvaluator().Evaluate(input, policy, rules, Now);
        var watch = new SeasonWatchAggregate(0, 0, null, Now.AddDays(-365), Now);

        var seasons = SeasonScoringInput
            .FromSeries(input,
                input
                    .Episodes
                    .Select(e => e.SeasonNumber)
                    .Distinct()
                    .ToDictionary(n => n, _ => watch),
                [])
            .Select(season => new SeasonEvaluator().Evaluate(season, series, policy, rules, Now))
            .OrderBy(s => s.Input.Key.SeasonNumber)
            .ToArray();

        return (series, seasons);
    }

    [Fact]
    public void SeasonRuleProtectsOnlyItsSeasonAndBlocksTheWholeSeries()
    {
        var (series, seasons) = Evaluate(ThreeSeasons(), [SeasonRule(100, 2)]);

        var finding = Assert.Single(series.ProtectionFindings);
        Assert.Equal(SeriesFindingCodes.SeriesHasProtectedSeason, finding.Code);
        Assert.Equal("A protected season blocks whole-series deletion: Keep it", finding.Message);
        Assert.True(series.IsProtected);
        Assert.False(series.CanRecommend);

        Assert.True(seasons[0].CanRecommend);
        Assert.Empty(seasons[0].ProtectionFindings);
        Assert.True(seasons[2].CanRecommend);
        Assert.Empty(seasons[2].ProtectionFindings);

        var protectedSeason = seasons[1];
        Assert.Equal([new SeriesFinding(SeasonFindingCodes.ProtectedSeason, "Keep it")],
            protectedSeason.ProtectionFindings);

        Assert.True(protectedSeason.IsProtected);
        Assert.False(protectedSeason.CanRecommend);
    }

    [Fact]
    public void SeasonFindingNeverUsesTheSeasonCodeOnTheSeriesRow()
    {
        Assert.Equal(SeriesFindingCodes.SeriesHasProtectedSeason,
            SeriesFindingCodes.ProtectedBy(SeriesProtectionKind.Season));

        Assert.DoesNotContain(SeasonFindingCodes.ProtectedSeason, SeriesFindingCodes.Protection);
        Assert.Contains(SeriesFindingCodes.SeriesHasProtectedSeason, SeriesFindingCodes.Protection);
        Assert.Contains(SeriesFindingCodes.SeriesHasProtectedSeason, SeasonInheritance.ExcludedProtectionCodes);
    }

    [Fact]
    public void SeasonRuleForAnotherSeriesMatchesNothing()
    {
        var (series, seasons) = Evaluate(ThreeSeasons(), [SeasonRule(101, 2)]);

        Assert.Empty(series.ProtectionFindings);
        Assert.All(seasons, s => Assert.True(s.CanRecommend));
    }

    [Fact]
    public void SeasonRuleNeverMatchesASeriesWithNoTvdbId()
    {
        var input = ThreeSeasons() with
        {
            Identity = new(1, null, 200, "tt123"),
        };

        var (series, seasons) = Evaluate(input, [SeasonRule(100, 2)]);

        Assert.DoesNotContain(series.ProtectionFindings, f => f.Code == SeriesFindingCodes.SeriesHasProtectedSeason);
        Assert.All(seasons, s => Assert.DoesNotContain(s.ProtectionFindings,
            f => f.Code == SeasonFindingCodes.ProtectedSeason));
    }

    [Fact]
    public void SeasonRuleWithNoSeasonNumberProtectsEverySeasonRatherThanNone()
    {
        var (series, seasons) = Evaluate(ThreeSeasons(), [SeasonRule(100, null)]);

        Assert.True(series.IsProtected);
        Assert.All(seasons, s => Assert.Contains(s.ProtectionFindings,
            f => f.Code == SeasonFindingCodes.ProtectedSeason));
    }

    [Fact]
    public void SeriesRulesStillProtectEverySeasonAlongsideSeasonRules()
    {
        var (_, seasons) = Evaluate(ThreeSeasons(),
            [
                SeasonRule(100, 2),
                new(Guid.NewGuid(), SeriesProtectionKind.Series, 100, null, "Whole series"),
            ]);

        Assert.All(seasons, s => Assert.Contains(s.ProtectionFindings,
            f => f.Code == "series-protected-series"));

        Assert.All(seasons, s => Assert.DoesNotContain(s.ProtectionFindings,
            f => f.Code == "series-" + SeriesFindingCodes.SeriesHasProtectedSeason));
    }

    [Fact]
    public void MatchesNeedsTheExactSeriesAndSeason()
    {
        var key = new SeasonKey(1, 100, 2);

        Assert.True(SeasonProtectionEvaluator.Matches(SeasonRule(100, 2), key));
        Assert.False(SeasonProtectionEvaluator.Matches(SeasonRule(100, 3), key));
        Assert.False(SeasonProtectionEvaluator.Matches(SeasonRule(101, 2), key));
        Assert.False(SeasonProtectionEvaluator.Matches(SeasonRule(100, 2) with
            {
                Kind = SeriesProtectionKind.Series,
            },
            key));

        Assert.False(SeasonProtectionEvaluator.Matches(SeasonRule(100, 2), key with
        {
            SeriesTvdbId = null,
        }));
    }
}
