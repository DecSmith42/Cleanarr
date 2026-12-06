using Cleanarr.Domain.Television;

namespace Cleanarr.Domain.Tests.Television;

public sealed class SeriesEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 19, 0, 0, 0, TimeSpan.Zero);

    private static SeriesScoringInput Input() =>
        new()
        {
            Identity = new(1, 100, 200, "tt123"),
            Title = "Synthetic series",
            Year = 2000,
            Lifecycle = SeriesLifecycle.Ended,
            SeriesAddedUtc = Now.AddYears(-2),
            Episodes = [new(1, 0, 1, Now.AddYears(-1), 10), new(2, 1, 1, Now.AddYears(-1), 10)],
            Files = [new(10, 100_000_000_000, Now.AddYears(-2))],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = Now,
            MetadataComplete = true,
            MetadataAsOfUtc = Now,
            AudienceRating = 2,
            AudienceVotes = 100,
            Watch = new(0, 0, null, Now.AddDays(-365), Now),
        };

    private static SeriesEvaluation Evaluate(
        SeriesScoringInput input,
        SeriesPolicy? policy = null,
        IReadOnlyList<SeriesProtectionRule>? rules = null) =>
        new SeriesEvaluator().Evaluate(input, policy ?? new(), rules ?? [], Now);

    [Fact]
    public void OneSeriesCountsMultiEpisodeFileOnceAndIncludesSpecials()
    {
        var result = Evaluate(Input());
        Assert.Equal(2, result.Input.StoredEpisodeCount);
        Assert.Equal(100_000_000_000, result.Input.StoredBytes);
        Assert.True(result.CanRecommend);
        Assert.Equal(6, result.Contributions.Count);

        Assert.DoesNotContain(result.Contributions,
            c => c.DisplayName.Contains("critic", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(result.TotalScore,
            Evaluate(Input())
                .TotalScore);

        Assert.Equal(result.Contributions,
            Evaluate(Input())
                .Contributions);
    }

    [Fact]
    public void ContinuingProtectedByDefaultButToggleIndependentOfEligibility()
    {
        var input = Input() with
        {
            Lifecycle = SeriesLifecycle.Continuing,
        };

        Assert.True(Evaluate(input)
            .IsProtected);

        Assert.False(Evaluate(input)
            .CanRecommend);

        Assert.True(Evaluate(input,
                new()
                {
                    ProtectContinuingSeries = false,
                })
            .CanRecommend);
    }

    [Theory]
    [InlineData(SeriesLifecycle.Unknown)]
    [InlineData(SeriesLifecycle.Upcoming)]
    [InlineData(SeriesLifecycle.Deleted)]
    public void UnprovenLifecycleCannotRecommend(SeriesLifecycle lifecycle) =>
        Assert.False(Evaluate(Input() with
            {
                Lifecycle = lifecycle,
            })
            .CanRecommend);

    [Fact]
    public void RecentEpisodeOrFileProtectsWholeOldSeriesAndScoringUsesLatestAddition()
    {
        var input = Input() with
        {
            Episodes = [new(1, 1, 1, Now.AddDays(-2), 10)],
            Files = [new(10, 100, Now.AddDays(-1))],
        };

        var result = Evaluate(input);
        Assert.Contains(result.ProtectionFindings, f => f.Code == "latest-airing-grace");
        Assert.Contains(result.ProtectionFindings, f => f.Code == "latest-addition-grace");

        Assert.Equal(1d / 730,
            result.Contributions.Single(c => c.RuleId == SeriesRuleIds.TimeSinceAdded)
                .NormalizedValue,
            10);
    }

    [Fact]
    public void MissingAndFutureTimestampsProduceExplicitFindings()
    {
        var missing = Evaluate(Input() with
        {
            Files = [new(10, 100, null)],
        });

        Assert.Contains(missing.EligibilityFindings, f => f.Code == "addition-unknown");
        Assert.Contains(missing.ScoringFindings, f => f.Code == $"scoring-{SeriesRuleIds.TimeSinceAdded}");

        var future = Evaluate(Input() with
        {
            Files = [new(10, 100, Now.AddDays(1))],
        });

        Assert.False(future.CanRecommend);

        Assert.False(Evaluate(Input() with
            {
                Episodes = [new(1, 1, 1, null, 10)],
            })
            .CanRecommend);

        Assert.False(Evaluate(Input() with
            {
                Episodes = [new(1, 1, 1, Now.AddDays(1), 10)],
            })
            .CanRecommend);
    }

    [Fact]
    public void MissingWatchNeverBecomesZeroAndDisabledRulesAreIndependent()
    {
        var input = Input() with
        {
            Watch = null,
        };

        var missing = Evaluate(input);
        Assert.Null(missing.TotalScore);
        Assert.Equal(3, missing.ScoringFindings.Count);

        var policy = new SeriesPolicy
        {
            RuleSettings = SeriesRuleIds
                .All
                .Select(id => new SeriesRuleSetting(id,
                    1,
                    id is not (SeriesRuleIds.EpisodePlays
                        or SeriesRuleIds.DistinctViewers
                        or SeriesRuleIds.WatchRecency
                        or SeriesRuleIds.RequesterUnwatched)))
                .ToArray(),
        };

        Assert.True(Evaluate(input, policy)
            .CanRecommend);
    }

    [Fact]
    public void AllSixRulesUseIndependentCapsAndWeights()
    {
        var input = Input() with
        {
            Watch = new(10, 2, Now.AddDays(-10), Now.AddDays(-365), Now),
            Files = [new(10, 1000, Now.AddDays(-100))],
        };

        var policy = new SeriesPolicy
        {
            EpisodePlaysNormalizationCap = 40,
            DistinctViewersNormalizationCap = 8,
            MaxTimeSinceLastWatchedForNormalization = TimeSpan.FromDays(100),
            MaxTimeSinceAddedForNormalization = TimeSpan.FromDays(200),
            StorageImpactNormalizationCapBytes = 2000,
            MinimumVoteCountForRatingConfidence = 200,
            RuleSettings = SeriesRuleIds
                .All
                .Select(id => new SeriesRuleSetting(id, 2, id != SeriesRuleIds.RequesterUnwatched))
                .ToArray(),
        };

        var result = Evaluate(input, policy);

        Assert.Equal([0.4, 0.75, 0.75, 0.1, 0.5, 0.5],
            result
                .Contributions
                .Select(c => c.NormalizedValue)
                .ToArray());

        Assert.Equal(6, result.TotalScore);
    }

    [Fact]
    public void MetadataMissingForPersonProtectionIsBlockerEvenWithRatingDisabled()
    {
        var policy = new SeriesPolicy
        {
            RuleSettings = SeriesRuleIds
                .All
                .Select(id => new SeriesRuleSetting(id, 1, id != SeriesRuleIds.AudienceRating))
                .ToArray(),
        };

        var result = Evaluate(Input() with
            {
                MetadataComplete = false,
            },
            policy,
            [new(Guid.NewGuid(), SeriesProtectionKind.Person, 5, SeriesCreditRole.Creator, "Creator protected")]);

        Assert.Contains(result.EligibilityFindings, f => f.Code == "protection-metadata-unavailable");
        Assert.False(result.CanRecommend);
    }

    [Theory]
    [InlineData(SeriesCreditRole.Creator)]
    [InlineData(SeriesCreditRole.Cast)]
    [InlineData(SeriesCreditRole.Director)]
    [InlineData(SeriesCreditRole.Writer)]
    [InlineData(SeriesCreditRole.OtherCrew)]
    public void EveryCreditRoleCanVetoWholeSeries(SeriesCreditRole role)
    {
        var input = Input() with
        {
            Credits = [new(8, "Synthetic person", role)],
        };

        Assert.True(Evaluate(input,
                rules: [new(Guid.NewGuid(), SeriesProtectionKind.Person, 8, role, "Protected person")])
            .IsProtected);
    }

    [Theory]
    [InlineData(SeriesProtectionKind.Series, 100, 1)]
    [InlineData(SeriesProtectionKind.Manual, 1, 100)]
    public void SeriesAndManualProtectionKeepTvdbAndSonarrNamespacesDistinct(
        SeriesProtectionKind kind,
        int matchingId,
        int otherNamespaceId)
    {
        Assert.True(Evaluate(Input(), rules: [new(Guid.NewGuid(), kind, matchingId, null, "Keep series")])
            .IsProtected);

        Assert.False(Evaluate(Input(), rules: [new(Guid.NewGuid(), kind, otherNamespaceId, null, "Different series")])
            .IsProtected);
    }

    [Fact]
    public void DuplicateIdenticalFilesCountOnceButConflictingFilesBlock()
    {
        var file = new SeriesFile(10, 100, Now.AddYears(-1));

        Assert.Equal(100,
            (Input() with
            {
                Files = [file, file],
            }).StoredBytes);

        Assert.False(Evaluate(Input() with
            {
                Files =
                [
                    file,
                    file with
                    {
                        SizeBytes = 200,
                    },
                ],
            })
            .CanRecommend);
    }

    [Fact]
    public void StorageSelectsWholeSeriesByScoreNotEpisodes()
    {
        var first = Evaluate(Input());

        var second = Evaluate(Input() with
        {
            Identity = new(2, 101, 201, null),
            AudienceRating = 10,
        });

        var selected = new SeriesRecommendationSelector().Select([second, first], 50_000_000_000);
        Assert.Single(selected);
        Assert.Equal(1, selected[0].Input.Identity.SonarrId);
    }

    [Fact]
    public void PolicyRejectsInvalidCapsWeightsAndMissingRules()
    {
        Assert.Throws<ArgumentException>(() => new SeriesPolicy
        {
            EpisodePlaysNormalizationCap = 0,
        }.Validate());

        Assert.Throws<ArgumentException>(() => new SeriesPolicy
        {
            NoPlaysNormalizedValue = double.NaN,
        }.Validate());

        Assert.Throws<ArgumentException>(() => new SeriesPolicy
        {
            RuleSettings = [],
        }.Validate());

        Assert.Throws<ArgumentException>(() => new SeriesPolicy
        {
            RuleSettings = SeriesRuleIds
                .All
                .Select(id => new SeriesRuleSetting(id, double.PositiveInfinity))
                .ToArray(),
        }.Validate());
    }
}
