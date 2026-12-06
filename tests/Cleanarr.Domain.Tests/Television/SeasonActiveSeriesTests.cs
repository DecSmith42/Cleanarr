using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Television;

namespace Cleanarr.Domain.Tests.Television;

/// <summary>
///     Design 06 D14 (<see cref="SeasonPolicy.SeasonCandidatesInActiveSeries" />): for seasons only, the continuing veto
///     and the series-wide graces are replaced by season-scoped graces, <c>season-latest</c> and
///     <c>season-has-unaired</c>. Explicit protection rules and every other series finding still reach every season.
/// </summary>
public sealed class SeasonActiveSeriesTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 19, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Old = Now.AddYears(-1);

    private static readonly DateTimeOffset Recent = Now.AddDays(-5);

    private static readonly SeasonWatchAggregate CleanWatch = new(0, 0, null, Now.AddDays(-365), Now);

    private static readonly SeriesPolicy Off = new();

    private static readonly SeriesPolicy On = new()
    {
        Season = new()
        {
            SeasonCandidatesInActiveSeries = true,
        },
    };

    /// <summary>
    ///     A continuing series with three regular seasons and specials. Seasons 0, 1 and 2 aired and were added a year
    ///     ago; season 3 aired and was added five days ago, so the series carries <c>continuing-series</c>,
    ///     <c>latest-airing-grace</c> and <c>latest-addition-grace</c>.
    /// </summary>
    private static SeriesScoringInput ActiveSeries() =>
        new()
        {
            Identity = new(1, 100, 200, "tt123"),
            Title = "Synthetic series",
            Year = 2000,
            Lifecycle = SeriesLifecycle.Continuing,
            SeriesType = "standard",
            SeriesAddedUtc = Now.AddYears(-2),
            Episodes =
            [
                new(1, 0, 1, Old, 5),
                new(2, 1, 1, Old, 10),
                new(3, 2, 1, Old, 20),
                new(4, 3, 1, Recent, 30),
            ],
            Files =
            [
                new(5, 50, Old), new(10, 100, Old), new(20, 200, Old), new(30, 300, Recent),
            ],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = Now,
            MetadataComplete = true,
            MetadataAsOfUtc = Now,
            AudienceRating = 2,
            AudienceVotes = 100,
            Watch = new(0, 0, null, Now.AddDays(-365), Now),
            Credits = [new(8, "Synthetic person", SeriesCreditRole.Cast)],
            Companies = [new(9, "Synthetic company")],
            Tags = [7],
        };

    private static Dictionary<int, SeasonEvaluation> Evaluate(
        SeriesScoringInput input,
        SeriesPolicy policy,
        IReadOnlyList<SeriesProtectionRule>? rules = null)
    {
        rules ??= [];
        var series = new SeriesEvaluator().Evaluate(input, policy, rules, Now);

        return SeasonScoringInput
            .FromSeries(input,
                input
                    .Episodes
                    .Select(e => e.SeasonNumber)
                    .Distinct()
                    .ToDictionary(n => n, _ => CleanWatch),
                [])
            .ToDictionary(s => s.Key.SeasonNumber, s => new SeasonEvaluator().Evaluate(s, series, policy, rules, Now));
    }

    private static string[] Codes(IEnumerable<SeriesFinding> findings) =>
        findings
            .Select(f => f.Code)
            .Order(StringComparer.Ordinal)
            .ToArray();

    // ---------------------------------------------------------------- default off

    [Fact]
    public void ModeIsOffByDefault()
    {
        Assert.False(new SeasonPolicy().SeasonCandidatesInActiveSeries);
        Assert.False(new SeriesPolicy().Season.SeasonCandidatesInActiveSeries);
    }

    [Fact]
    public void WithTheModeOffEverySeasonOfAnActiveSeriesInheritsTheContinuingVetoAndBothGraces()
    {
        var seasons = Evaluate(ActiveSeries(), Off);

        foreach (var number in new[] { 1, 2, 3 })
        {
            var codes = Codes(seasons[number].ProtectionFindings);
            Assert.Contains("series-continuing-series", codes);
            Assert.Contains("series-latest-airing-grace", codes);
            Assert.Contains("series-latest-addition-grace", codes);
            Assert.DoesNotContain(SeasonFindingCodes.Latest, codes);
            Assert.DoesNotContain(SeasonFindingCodes.HasUnaired, codes);
            Assert.False(seasons[number].CanRecommend);
        }
    }

    // ---------------------------------------------------------------- replaced vetoes

    [Fact]
    public void WithTheModeOnOldSeasonsOfAnActiveSeriesCanBeRecommended()
    {
        var seasons = Evaluate(ActiveSeries(), On);

        foreach (var number in new[] { 1, 2 })
        {
            Assert.Empty(seasons[number].EligibilityFindings);
            Assert.Empty(seasons[number].ProtectionFindings);
            Assert.True(seasons[number].CanRecommend);
        }
    }

    [Fact]
    public void WithTheModeOnTheSeasonGracesReplaceTheSeriesWideGraces()
    {
        var latest = Evaluate(ActiveSeries(), On)[3];

        Assert.Equal(
            Codes([
                new(SeasonFindingCodes.AiringGrace, ""), new(SeasonFindingCodes.AdditionGrace, ""),
                new(SeasonFindingCodes.Latest, ""),
            ]),
            Codes(latest.ProtectionFindings));

        Assert.False(latest.CanRecommend);
    }

    [Fact]
    public void WithTheModeOnARecentlyAiredOrAddedSeasonThatIsNotTheLatestKeepsItsOwnGrace()
    {
        var input = ActiveSeries() with
        {
            Episodes =
            [
                new(1, 0, 1, Old, 5),
                new(2, 1, 1, Old, 10),
                new(3, 2, 1, Recent, 20),
                new(4, 3, 1, Old, 30),
            ],
            Files = [new(5, 50, Old), new(10, 100, Recent), new(20, 200, Old), new(30, 300, Old)],
        };

        var seasons = Evaluate(input, On);

        Assert.Equal([SeasonFindingCodes.AdditionGrace], Codes(seasons[1].ProtectionFindings));
        Assert.Equal([SeasonFindingCodes.AiringGrace], Codes(seasons[2].ProtectionFindings));
        Assert.Equal([SeasonFindingCodes.Latest], Codes(seasons[3].ProtectionFindings));
    }

    [Fact]
    public void WholeSeriesEvaluationIgnoresTheMode()
    {
        var input = ActiveSeries();
        var off = new SeriesEvaluator().Evaluate(input, Off, [], Now);
        var on = new SeriesEvaluator().Evaluate(input, On, [], Now);

        Assert.Equal(off.EligibilityFindings, on.EligibilityFindings);
        Assert.Equal(off.ProtectionFindings, on.ProtectionFindings);
        Assert.Equal(off.TotalScore, on.TotalScore);
        Assert.Contains(on.ProtectionFindings, f => f.Code == SeriesFindingCodes.ContinuingSeries);
        Assert.Contains(on.ProtectionFindings, f => f.Code == SeriesFindingCodes.LatestAiringGrace);
        Assert.Contains(on.ProtectionFindings, f => f.Code == SeriesFindingCodes.LatestAdditionGrace);
        Assert.False(on.CanRecommend);
    }

    // ---------------------------------------------------------------- season-latest

    [Fact]
    public void SeasonLatestProtectsOnlyTheHighestRegularSeasonAndNeverSpecials()
    {
        var input = ActiveSeries() with
        {
            Lifecycle = SeriesLifecycle.Ended,
            Episodes =
            [
                new(1, 0, 1, Old, 5),
                new(2, 1, 1, Old, 10),
                new(3, 2, 1, Old, 20),
                new(4, 3, 1, Old, 30),
            ],
            Files = [new(5, 50, Old), new(10, 100, Old), new(20, 200, Old), new(30, 300, Old)],
        };

        var seasons = Evaluate(input, On with
        {
            Season = On.Season with
            {
                ProtectSpecialsFromSeasonCleanup = false,
            },
        });

        // It applies whatever the lifecycle: an ended series' last season is protected too.
        Assert.Equal([SeasonFindingCodes.Latest], Codes(seasons[3].ProtectionFindings));
        Assert.Empty(seasons[0].ProtectionFindings);
        Assert.Empty(seasons[1].ProtectionFindings);
        Assert.Empty(seasons[2].ProtectionFindings);
    }

    [Fact]
    public void SeasonLatestCountsEpisodesWithoutFiles()
    {
        // An announced, undated season 4 with no files moves season-latest onto it; season 3 keeps its own graces.
        var input = ActiveSeries() with
        {
            Episodes = [.. ActiveSeries().Episodes, new(5, 4, 1, null, null)],
        };

        var seasons = Evaluate(input, On);

        Assert.DoesNotContain(SeasonFindingCodes.Latest, Codes(seasons[3].ProtectionFindings));
        Assert.Contains(SeasonFindingCodes.AiringGrace, Codes(seasons[3].ProtectionFindings));
        Assert.Contains(SeasonFindingCodes.Latest, Codes(seasons[4].ProtectionFindings));
        Assert.Contains(SeasonFindingCodes.HasUnaired, Codes(seasons[4].ProtectionFindings));
    }

    [Fact]
    public void ASeriesWithOnlySpecialsHasNoLatestSeason()
    {
        var input = ActiveSeries() with
        {
            Episodes = [new(1, 0, 1, Old, 5)],
            Files = [new(5, 50, Old)],
        };

        var specials = Evaluate(input, On)[0];

        Assert.DoesNotContain(SeasonFindingCodes.Latest, Codes(specials.ProtectionFindings));
        Assert.Contains(SeasonFindingCodes.SpecialsProtected, Codes(specials.ProtectionFindings));
    }

    // ---------------------------------------------------------------- season-has-unaired

    public static TheoryData<string> UnairedCases() => ["future", "undated"];

    [Theory]
    [MemberData(nameof(UnairedCases))]
    public void SeasonHasUnairedProtectsASeasonWithAFutureOrUndatedEpisode(string kind)
    {
        DateTimeOffset? airDate = kind == "future"
            ? Now.AddDays(10)
            : null;

        var input = ActiveSeries() with
        {
            Episodes = [.. ActiveSeries().Episodes, new(5, 2, 2, airDate, null)],
        };

        var on = Evaluate(input, On);
        Assert.Contains(SeasonFindingCodes.HasUnaired, Codes(on[2].ProtectionFindings));
        Assert.DoesNotContain(SeasonFindingCodes.HasUnaired, Codes(on[1].ProtectionFindings));
        Assert.False(on[2].CanRecommend);

        var off = Evaluate(input, Off);
        Assert.DoesNotContain(SeasonFindingCodes.HasUnaired, Codes(off[2].ProtectionFindings));
    }

    // ---------------------------------------------------------------- explicit rules are never relaxed

    public static TheoryData<SeriesProtectionKind> ExplicitKinds()
    {
        var data = new TheoryData<SeriesProtectionKind>();

        foreach (var kind in Enum
                     .GetValues<SeriesProtectionKind>()
                     .Where(k => k != SeriesProtectionKind.Season))
            data.Add(kind);

        return data;
    }

    private static SeriesProtectionRule RuleFor(SeriesProtectionKind kind) =>
        kind switch
        {
            SeriesProtectionKind.Series => new(Guid.NewGuid(), kind, 100, null, "Series rule"),
            SeriesProtectionKind.Manual => new(Guid.NewGuid(), kind, 1, null, "Manual rule"),
            SeriesProtectionKind.Person => new(Guid.NewGuid(), kind, 8, SeriesCreditRole.Cast, "Person rule"),
            SeriesProtectionKind.Company => new(Guid.NewGuid(), kind, 9, null, "Company rule"),
            SeriesProtectionKind.SonarrTag => new(Guid.NewGuid(), kind, 7, null, "Tag rule"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

    [Theory]
    [MemberData(nameof(ExplicitKinds))]
    public void WithTheModeOnEveryExplicitSeriesRuleStillVetoesEverySeason(SeriesProtectionKind kind)
    {
        var rule = RuleFor(kind);
        var seasons = Evaluate(ActiveSeries(), On, [rule]);

        foreach (var season in seasons.Values)
        {
            Assert.Contains(new SeriesFinding($"series-{SeriesFindingCodes.ProtectedBy(kind)}", rule.Label),
                season.ProtectionFindings);

            Assert.False(season.CanRecommend);
        }
    }

    [Fact]
    public void ExplicitSeriesRuleKindsAreAllCovered() =>
        Assert.Equal(Enum.GetValues<SeriesProtectionKind>().Length - 1, ExplicitKinds().Count);

    [Fact]
    public void WithTheModeOnASeasonRuleStillVetoesItsSeasonAndTheWholeSeries()
    {
        SeriesProtectionRule rule = new(Guid.NewGuid(), SeriesProtectionKind.Season, 100, null, "Season rule", 1);
        var input = ActiveSeries();
        var seasons = Evaluate(input, On, [rule]);

        Assert.Equal([SeasonFindingCodes.ProtectedSeason], Codes(seasons[1].ProtectionFindings));
        Assert.False(seasons[1].CanRecommend);
        Assert.True(seasons[2].CanRecommend);

        var series = new SeriesEvaluator().Evaluate(input, On, [rule], Now);
        Assert.Contains(series.ProtectionFindings, f => f.Code == SeriesFindingCodes.SeriesHasProtectedSeason);
    }

    [Fact]
    public void WithTheModeOnARecentSeerrRequestStillVetoesEverySeason()
    {
        var policy = On with
        {
            ProtectRecentlyRequestedSeries = true,
        };

        var input = ActiveSeries() with
        {
            Requests = new RequestHistorySummary(1, Now.AddDays(-5), Now),
        };

        foreach (var season in Evaluate(input, policy).Values)
        {
            Assert.Contains($"series-{SeriesFindingCodes.RecentlyRequested}", Codes(season.ProtectionFindings));
            Assert.False(season.CanRecommend);
        }
    }

    [Fact]
    public void WithTheModeOnUnavailableSeerrDataStillBlocksEverySeason()
    {
        var policy = On with
        {
            ProtectRecentlyRequestedSeries = true,
        };

        // Requests is null: the request history was unavailable for the series.
        foreach (var season in Evaluate(ActiveSeries(), policy).Values)
        {
            Assert.Contains(SeriesFindingCodes.RequestsUnavailable, Codes(season.EligibilityFindings));
            Assert.False(season.CanRecommend);
        }
    }

    // ---------------------------------------------------------------- the exclusion list

    public static TheoryData<string> ProtectionCodes()
    {
        var data = new TheoryData<string>();

        foreach (var code in SeriesFindingCodes
                     .Protection
                     .Append("future-series-finding")
                     .Distinct())
            data.Add(code);

        return data;
    }

    [Theory]
    [MemberData(nameof(ProtectionCodes))]
    public void WithTheModeOnOnlyTheD14CodesJoinTheProtectionExclusions(string code)
    {
        var input = ActiveSeries() with
        {
            Lifecycle = SeriesLifecycle.Ended,
            Episodes = [new(2, 1, 1, Old, 10), new(3, 2, 1, Old, 20)],
            Files = [new(10, 100, Old), new(20, 200, Old)],
        };

        var finding = new SeriesFinding(code, $"Message for {code}");

        var series = new SeriesEvaluation
        {
            Input = input,
            PolicyVersion = On.PolicyVersion,
            EvaluatedUtc = Now,
            EligibilityFindings = [],
            ProtectionFindings = [finding],
            ScoringFindings = [],
            Contributions = [],
        };

        var excluded = code is SeriesFindingCodes.SeriesHasProtectedSeason or SeriesFindingCodes.ContinuingSeries
            or SeriesFindingCodes.LatestAiringGrace or SeriesFindingCodes.LatestAdditionGrace;

        Assert.Equal(!excluded, SeasonInheritance.Inherits(code, On.Season));

        // Season 1 is not the latest season, so it gains no season veto of its own.
        var season = SeasonScoringInput
            .FromSeries(input, new Dictionary<int, SeasonWatchAggregate> { [1] = CleanWatch, [2] = CleanWatch }, [])
            .Single(s => s.Key.SeasonNumber == 1);

        var result = new SeasonEvaluator().Evaluate(season, series, On, [], Now);

        if (excluded)
            Assert.Empty(result.ProtectionFindings);
        else
            Assert.Equal([finding with
                {
                    Code = $"series-{code}",
                }],
                result.ProtectionFindings);
    }

    [Fact]
    public void TheD14ExclusionsAreRealSeriesCodesAndNeverAnExplicitRuleMatch()
    {
        Assert.Equal(
            [SeriesFindingCodes.ContinuingSeries, SeriesFindingCodes.LatestAiringGrace, SeriesFindingCodes.LatestAdditionGrace],
            SeasonInheritance.ActiveSeriesExcludedProtectionCodes);

        Assert.All(SeasonInheritance.ActiveSeriesExcludedProtectionCodes,
            c => Assert.Contains(c, SeriesFindingCodes.Protection));

        var explicitCodes = Enum
            .GetValues<SeriesProtectionKind>()
            .Select(SeriesFindingCodes.ProtectedBy)
            .Append(SeriesFindingCodes.RecentlyRequested);

        Assert.Empty(SeasonInheritance.ActiveSeriesExcludedProtectionCodes.Intersect(explicitCodes));
    }

    [Fact]
    public void TheExclusionListDependsOnTheMode()
    {
        Assert.Equal(SeasonInheritance.ExcludedProtectionCodes, SeasonInheritance.ExcludedProtectionCodesFor(Off.Season));

        Assert.Equal(
            [.. SeasonInheritance.ExcludedProtectionCodes, .. SeasonInheritance.ActiveSeriesExcludedProtectionCodes],
            SeasonInheritance.ExcludedProtectionCodesFor(On.Season));

        Assert.True(SeasonInheritance.Inherits(SeriesFindingCodes.ContinuingSeries, Off.Season));
        Assert.False(SeasonInheritance.Inherits(SeriesFindingCodes.ContinuingSeries, On.Season));

        // Eligibility exclusions are the same in both modes.
        foreach (var code in SeasonInheritance.ExcludedEligibilityCodes)
        {
            Assert.False(SeasonInheritance.Inherits(code, Off.Season));
            Assert.False(SeasonInheritance.Inherits(code, On.Season));
        }

        Assert.True(SeasonInheritance.Inherits(SeriesFindingCodes.InventoryIncomplete, On.Season));
    }
}
