using Cleanarr.Domain.Requests;
using Cleanarr.Domain.Television;

namespace Cleanarr.Domain.Tests.Television;

public sealed class SeasonEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 19, 0, 0, 0, TimeSpan.Zero);

    private static readonly SeasonWatchAggregate CleanWatch = new(0, 0, null, Now.AddDays(-365), Now);

    /// <summary>
    ///     Two seasons of two episodes each. Season 1 owns file 10 (100 bytes, shared by both episodes) and season 2 owns
    ///     file 20 (200 bytes). Nothing is recent, future-dated or missing.
    /// </summary>
    private static SeriesScoringInput BaseSeries() =>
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
                new(2, 1, 2, Now.AddYears(-1), 10),
                new(3, 2, 1, Now.AddYears(-1), 20),
                new(4, 2, 2, Now.AddYears(-1), 20),
            ],
            Files = [new(10, 100, Now.AddYears(-1)), new(20, 200, Now.AddYears(-1))],
            InventoryComplete = true,
            IdentityResolved = true,
            InventoryAsOfUtc = Now,
            MetadataComplete = true,
            MetadataAsOfUtc = Now,
            AudienceRating = 2,
            AudienceVotes = 100,
            Watch = new(0, 0, null, Now.AddDays(-365), Now),
        };

    private static SeriesScoringInput WithEpisodes(
        SeriesScoringInput input,
        Func<SeriesEpisode, SeriesEpisode> change,
        int season) =>
        input with
        {
            Episodes = input
                .Episodes.Select(e => e.SeasonNumber == season
                    ? change(e)
                    : e)
                .ToArray(),
        };

    private static IReadOnlyList<SeasonScoringInput> SeasonsOf(
        SeriesScoringInput input,
        IReadOnlyList<SeriesFinding>? findings = null,
        bool withWatch = true) =>
        SeasonScoringInput.FromSeries(input,
            withWatch
                ? input
                    .Episodes.Select(e => e.SeasonNumber)
                    .Distinct()
                    .ToDictionary(n => n, _ => CleanWatch)
                : null,
            findings ?? []);

    private static SeasonEvaluation EvaluateSeason(
        SeriesScoringInput input,
        int season,
        SeriesPolicy? policy = null,
        bool withWatch = true,
        IReadOnlyList<SeriesFinding>? findings = null)
    {
        policy ??= new();

        var series = new SeriesEvaluator().Evaluate(input, policy, [], Now);

        var seasonInput = SeasonsOf(input, findings, withWatch)
            .Single(s => s.Key.SeasonNumber == season);

        return new SeasonEvaluator().Evaluate(seasonInput, series, policy, [], Now);
    }

    /// <summary>A series evaluation with exactly the given findings, built directly so any code can be injected.</summary>
    private static SeriesEvaluation FakeSeriesEvaluation(
        SeriesScoringInput input,
        SeriesPolicy policy,
        IReadOnlyList<SeriesFinding>? eligibility = null,
        IReadOnlyList<SeriesFinding>? protection = null) =>
        new()
        {
            Input = input,
            PolicyVersion = policy.PolicyVersion,
            EvaluatedUtc = Now,
            EligibilityFindings = eligibility ?? [],
            ProtectionFindings = protection ?? [],
            ScoringFindings = [],
            Contributions = [],
        };

    private static string[] Codes(IEnumerable<SeriesFinding> findings) =>
        findings
            .Select(f => f.Code)
            .ToArray();

    private static SeriesPolicy PolicyWithSeasonRules(Func<string, SeriesRuleSetting> setting) =>
        new()
        {
            Season = new()
            {
                RuleSettings = SeasonRuleIds
                    .All
                    .Select(setting)
                    .ToArray(),
            },
        };

    // ---------------------------------------------------------------- ownership

    [Fact]
    public void MultiEpisodeFileWithinOneSeasonIsOwnedAndCountedOnce()
    {
        var seasons = SeasonsOf(BaseSeries());

        var one = seasons.Single(s => s.Key.SeasonNumber == 1);
        Assert.Equal([10], one.OwnedFiles.Select(f => f.FileId));
        Assert.Empty(one.SharedFileIds);
        Assert.Equal(100, one.StoredBytes);
        Assert.Equal(1, one.StoredFileCount);
        Assert.Equal(2, one.StoredEpisodeCount);
        Assert.True(one.StorageConsistent);

        var two = seasons.Single(s => s.Key.SeasonNumber == 2);
        Assert.Equal(200, two.StoredBytes);
        Assert.Equal(2, two.StoredEpisodeCount);

        var result = EvaluateSeason(BaseSeries(), 1);
        Assert.DoesNotContain(result.EligibilityFindings, f => f.Code == SeasonFindingCodes.FileSpansSeasons);
        Assert.DoesNotContain(result.EligibilityFindings, f => f.Code == SeasonFindingCodes.StorageUnknown);
    }

    [Fact]
    public void SeasonsAreDerivedInAscendingOrderWithKeysFromTheSeries()
    {
        var input = BaseSeries() with
        {
            Episodes =
            [
                new(4, 2, 1, Now.AddYears(-1), 20),
                new(1, 0, 1, Now.AddYears(-1), 5),
                new(2, 1, 1, Now.AddYears(-1), 10),
            ],
            Files = [new(5, 50, Now.AddYears(-1)), new(10, 100, Now.AddYears(-1)), new(20, 200, Now.AddYears(-1))],
        };

        var seasons = SeasonsOf(input);

        Assert.Equal([0, 1, 2],
            seasons
                .Select(s => s.Key.SeasonNumber)
                .ToArray());

        Assert.All(seasons, s => Assert.Equal(new SeasonKey(1, 100, s.Key.SeasonNumber), s.Key));
        Assert.All(seasons, s => Assert.Same(input, s.Series));
    }

    [Fact]
    public void CrossSeasonFileBlocksBothSeasonsIsInNeitherOwnedTotalAndCountsOnce()
    {
        var input = BaseSeries() with
        {
            Episodes =
            [
                new(1, 1, 1, Now.AddYears(-1), 10),
                new(2, 2, 1, Now.AddYears(-1), 10),
                new(3, 1, 2, Now.AddYears(-1), 11),
                new(4, 2, 2, Now.AddYears(-1), 21),
            ],
            Files =
            [
                new(10, 1000, Now.AddYears(-1)), new(11, 100, Now.AddYears(-1)), new(21, 200, Now.AddYears(-1)),
            ],
        };

        var seasons = SeasonsOf(input);
        var one = seasons.Single(s => s.Key.SeasonNumber == 1);
        var two = seasons.Single(s => s.Key.SeasonNumber == 2);

        Assert.Equal([11], one.OwnedFiles.Select(f => f.FileId));
        Assert.Equal([21], two.OwnedFiles.Select(f => f.FileId));
        Assert.Equal([10], one.SharedFileIds);
        Assert.Equal([10], two.SharedFileIds);
        Assert.Equal(100, one.StoredBytes);
        Assert.Equal(200, two.StoredBytes);

        foreach (var season in new[] { 1, 2 })
        {
            var result = EvaluateSeason(input, season);
            Assert.Contains(result.EligibilityFindings, f => f.Code == "season-file-spans-seasons");
            Assert.False(result.CanRecommend);
        }

        // 100 + 200 owned, plus the shared file once.
        Assert.Equal(1300, input.StoredBytes);
        Assert.Equal(1300, one.StoredBytes + two.StoredBytes + 1000);
    }

    [Fact]
    public void SeasonWithOnlyASharedFileHasNoOwnedBytesAndUnknownStorage()
    {
        var input = BaseSeries() with
        {
            Episodes = [new(1, 1, 1, Now.AddYears(-1), 10), new(2, 2, 1, Now.AddYears(-1), 10)],
            Files = [new(10, 100, Now.AddYears(-1))],
        };

        var result = EvaluateSeason(input, 1);

        Assert.Equal(0, result.Input.StoredBytes);
        Assert.Contains(result.EligibilityFindings, f => f.Code == "season-file-spans-seasons");
        Assert.Contains(result.EligibilityFindings, f => f.Code == "season-storage-unknown");
        Assert.False(result.CanRecommend);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    [InlineData(null, true)]
    public void FileWhoseSonarrSeasonDisagreesWithItsEpisodesIsSharedNotOwned(int? fileSeason, bool owned)
    {
        var input = BaseSeries() with
        {
            Files = [new(10, 100, Now.AddYears(-1), fileSeason), new(20, 200, Now.AddYears(-1))],
        };

        var one = SeasonsOf(input)
            .Single(s => s.Key.SeasonNumber == 1);

        Assert.Equal(owned, one.OwnedFiles.Any(f => f.FileId == 10));
        Assert.Equal(!owned, one.SharedFileIds.Contains(10));
        Assert.Equal(owned ? 100 : 0, one.StoredBytes);

        var result = EvaluateSeason(input, 1);

        Assert.Equal(!owned, result.EligibilityFindings.Any(f => f.Code == SeasonFindingCodes.FileSpansSeasons));
        Assert.Equal(owned, result.IsEligible);

        // The other season is unaffected by season 1's file.
        Assert.Empty(EvaluateSeason(input, 2).EligibilityFindings);
    }

    [Fact]
    public void EpisodeNamingAnUnlistedFileOrAConflictingFileMakesStorageInconsistent()
    {
        var missing = BaseSeries() with
        {
            Episodes = [new(1, 1, 1, Now.AddYears(-1), 10), new(3, 2, 1, Now.AddYears(-1), 99)],
        };

        var seasons = SeasonsOf(missing);
        Assert.True(seasons.Single(s => s.Key.SeasonNumber == 1).StorageConsistent);
        Assert.False(seasons.Single(s => s.Key.SeasonNumber == 2).StorageConsistent);

        Assert.Contains(EvaluateSeason(missing, 2)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.StorageUnknown);

        Assert.DoesNotContain(EvaluateSeason(missing, 1)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.StorageUnknown);

        var conflicting = BaseSeries() with
        {
            Files = [new(10, 100, Now.AddYears(-1)), new(10, 150, Now.AddYears(-1)), new(20, 200, Now.AddYears(-1))],
        };

        Assert.Contains(EvaluateSeason(conflicting, 1)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.StorageUnknown);

        Assert.DoesNotContain(EvaluateSeason(conflicting, 2)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.StorageUnknown);
    }

    [Fact]
    public void SeasonWithoutStoredFilesOrWithZeroSizedFileHasUnknownStorage()
    {
        var noFiles = WithEpisodes(BaseSeries(),
            e => e with
            {
                FileId = null,
            },
            2);

        var result = EvaluateSeason(noFiles, 2);
        Assert.Equal(0, result.Input.StoredEpisodeCount);
        Assert.Contains(result.EligibilityFindings, f => f.Code == SeasonFindingCodes.StorageUnknown);
        Assert.False(result.CanRecommend);

        var zero = BaseSeries() with
        {
            Files = [new(10, 100, Now.AddYears(-1)), new(20, 0, Now.AddYears(-1))],
        };

        Assert.Contains(EvaluateSeason(zero, 2)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.StorageUnknown);
    }

    // ---------------------------------------------------------------- byte invariant

    private static SeriesScoringInput InvariantCase(string name)
    {
        var old = Now.AddYears(-1);

        return name switch
        {
            "plain" => BaseSeries(),
            "single-season-multi-episode" => BaseSeries() with
            {
                Episodes = [new(1, 1, 1, old, 10), new(2, 1, 2, old, 10), new(3, 1, 3, old, 10)],
                Files = [new(10, 700, old)],
            },
            "cross-season" => BaseSeries() with
            {
                Episodes = [new(1, 1, 1, old, 10), new(2, 2, 1, old, 10), new(3, 1, 2, old, 11), new(4, 2, 2, old, 21)],
                Files = [new(10, 1000, old), new(11, 100, old), new(21, 200, old)],
            },
            "three-season-span" => BaseSeries() with
            {
                Episodes =
                [
                    new(1, 1, 1, old, 10),
                    new(2, 2, 1, old, 10),
                    new(3, 3, 1, old, 10),
                    new(4, 3, 2, old, 30),
                ],
                Files = [new(10, 900, old), new(30, 30, old)],
            },
            "file-season-mismatch" => BaseSeries() with
            {
                Files = [new(10, 100, old, 2), new(20, 200, old)],
            },
            "file-season-mismatch-both" => BaseSeries() with
            {
                Files = [new(10, 100, old, 2), new(20, 200, old, 1)],
            },
            "orphan-file" => BaseSeries() with
            {
                Files = [new(10, 100, old), new(20, 200, old), new(99, 5000, old)],
            },
            "duplicate-identical-file-entries" => BaseSeries() with
            {
                Files = [new(10, 100, old), new(10, 100, old), new(20, 200, old)],
            },
            "specials" => BaseSeries() with
            {
                Episodes = [new(1, 0, 1, old, 5), new(2, 1, 1, old, 10), new(3, 0, 2, old, 5)],
                Files = [new(5, 50, old), new(10, 100, old)],
            },
            "special-shared-with-season" => BaseSeries() with
            {
                Episodes = [new(1, 0, 1, old, 5), new(2, 1, 1, old, 5), new(3, 1, 2, old, 10)],
                Files = [new(5, 50, old), new(10, 100, old)],
            },
            "unlisted-file" => BaseSeries() with
            {
                Episodes = [new(1, 1, 1, old, 10), new(2, 2, 1, old, 99)],
                Files = [new(10, 100, old)],
            },
            "episodes-without-files" => BaseSeries() with
            {
                Episodes = [new(1, 1, 1, old, 10), new(2, 1, 2, old, null), new(3, 2, 1, old, null)],
                Files = [new(10, 100, old)],
            },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }

    public static TheoryData<string> InvariantCaseNames() =>
    [
        "plain",
        "single-season-multi-episode",
        "cross-season",
        "three-season-span",
        "file-season-mismatch",
        "file-season-mismatch-both",
        "orphan-file",
        "duplicate-identical-file-entries",
        "specials",
        "special-shared-with-season",
        "unlisted-file",
        "episodes-without-files",
    ];

    [Theory]
    [MemberData(nameof(InvariantCaseNames))]
    public void OwnedSeasonBytesPlusBytesOwnedByNoSeasonEqualSeriesBytes(string name)
    {
        var input = InvariantCase(name);
        var seasons = SeasonScoringInput.FromSeries(input, null, []);

        var ownedIds = seasons
            .SelectMany(s => s.OwnedFiles.Select(f => f.FileId))
            .ToArray();

        // No file is owned by two seasons.
        Assert.Equal(ownedIds.Length,
            ownedIds
                .Distinct()
                .Count());

        var unowned = input
            .Files
            .DistinctBy(f => f.FileId)
            .Where(f => !ownedIds.Contains(f.FileId))
            .Sum(f => f.SizeBytes);

        Assert.Equal(input.StoredBytes, seasons.Sum(s => s.StoredBytes) + unowned);
    }

    // ---------------------------------------------------------------- specials

    private static SeriesScoringInput SeriesWithSpecials() =>
        BaseSeries() with
        {
            Episodes = [new(1, 0, 1, Now.AddYears(-1), 5), new(2, 1, 1, Now.AddYears(-1), 10)],
            Files = [new(5, 50, Now.AddYears(-1)), new(10, 100, Now.AddYears(-1))],
        };

    [Fact]
    public void SpecialsAreProtectedByDefaultAndOtherSeasonsAreNot()
    {
        var specials = EvaluateSeason(SeriesWithSpecials(), 0);
        Assert.Contains(specials.ProtectionFindings, f => f.Code == "season-specials-protected");
        Assert.True(specials.IsProtected);
        Assert.False(specials.CanRecommend);

        var regular = EvaluateSeason(SeriesWithSpecials(), 1);
        Assert.DoesNotContain(regular.ProtectionFindings, f => f.Code == SeasonFindingCodes.SpecialsProtected);
        Assert.True(regular.CanRecommend);
    }

    [Fact]
    public void SpecialsAreNotProtectedWhenTheToggleIsOff()
    {
        var policy = new SeriesPolicy
        {
            Season = new()
            {
                ProtectSpecialsFromSeasonCleanup = false,
            },
        };

        var specials = EvaluateSeason(SeriesWithSpecials(), 0, policy);
        Assert.DoesNotContain(specials.ProtectionFindings, f => f.Code == SeasonFindingCodes.SpecialsProtected);
        Assert.Empty(specials.EligibilityFindings);
        Assert.True(specials.CanRecommend);
    }

    // ---------------------------------------------------------------- inheritance by exclusion

    public static TheoryData<string> EligibilityCodes()
    {
        var data = new TheoryData<string>();

        foreach (var code in SeriesFindingCodes.Eligibility.Append("future-series-finding"))
            data.Add(code);

        return data;
    }

    public static TheoryData<string> ProtectionCodes()
    {
        var data = new TheoryData<string>();

        foreach (var code in SeriesFindingCodes
                     .Protection
                     .Concat(SeasonInheritance.ExcludedProtectionCodes)
                     .Append("future-series-finding")
                     .Distinct())
            data.Add(code);

        return data;
    }

    [Fact]
    public void BaselineSeasonHasNoFindingsSoInheritanceTestsStartClean()
    {
        foreach (var season in new[] { 1, 2 })
        {
            var result = EvaluateSeason(BaseSeries(), season);
            Assert.Empty(result.EligibilityFindings);
            Assert.Empty(result.ProtectionFindings);
            Assert.Empty(result.ScoringFindings);
            Assert.NotNull(result.TotalScore);
            Assert.True(result.CanRecommend);
        }
    }

    [Theory]
    [MemberData(nameof(EligibilityCodes))]
    public void SeriesEligibilityFindingReachesEverySeasonUnlessExcluded(string code)
    {
        var policy = new SeriesPolicy();
        var input = BaseSeries();
        var finding = new SeriesFinding(code, $"Message for {code}");
        var series = FakeSeriesEvaluation(input, policy, [finding]);
        var excluded = SeasonInheritance.ExcludedEligibilityCodes.Contains(code);

        foreach (var season in SeasonsOf(input))
        {
            var result = new SeasonEvaluator().Evaluate(season, series, policy, [], Now);

            if (excluded)
            {
                // The season conditions do not hold, so nothing replaces the raw series finding either.
                Assert.Empty(result.EligibilityFindings);
                Assert.True(result.IsEligible);
            }
            else
            {
                Assert.Equal([finding], result.EligibilityFindings);
                Assert.False(result.IsEligible);
            }
        }
    }

    private static readonly Dictionary<string, (string SeasonCode, Func<SeriesScoringInput, SeriesScoringInput> Break)>
        Replacements = new()
        {
            [SeriesFindingCodes.StorageUnknown] = (SeasonFindingCodes.StorageUnknown,
                i => WithEpisodes(i,
                    e => e with
                    {
                        FileId = null,
                    },
                    2)),
            [SeriesFindingCodes.AiringUnknown] = (SeasonFindingCodes.AiringUnknown,
                i => WithEpisodes(i,
                    e => e with
                    {
                        AirDateUtc = null,
                    },
                    2)),
            [SeriesFindingCodes.AiringFuture] = (SeasonFindingCodes.AiringFuture,
                i => WithEpisodes(i,
                    e => e with
                    {
                        AirDateUtc = Now.AddDays(10),
                    },
                    2)),
            [SeriesFindingCodes.AdditionUnknown] = (SeasonFindingCodes.AdditionUnknown,
                i => i with
                {
                    Files = [i.Files[0], i.Files[1] with
                    {
                        AddedUtc = null,
                    }],
                }),
        };

    public static TheoryData<string> ReplacedEligibilityCodes()
    {
        var data = new TheoryData<string>();

        foreach (var code in Replacements.Keys)
            data.Add(code);

        return data;
    }

    [Fact]
    public void EveryExcludedEligibilityCodeHasAReplacementCase() =>
        Assert.Equal(SeasonInheritance
                .ExcludedEligibilityCodes.Order(StringComparer.Ordinal)
                .ToArray(),
            Replacements
                .Keys.Order(StringComparer.Ordinal)
                .ToArray());

    [Fact]
    public void ExcludedEligibilityCodesAreRealSeriesCodes() =>
        Assert.All(SeasonInheritance.ExcludedEligibilityCodes, c => Assert.Contains(c, SeriesFindingCodes.Eligibility));

    [Theory]
    [MemberData(nameof(ReplacedEligibilityCodes))]
    public void ExcludedEligibilityCodeIsReplacedByTheSeasonScopedFindingOnlyWhereItHolds(string code)
    {
        var (seasonCode, makeBroken) = Replacements[code];
        var policy = new SeriesPolicy();
        var input = makeBroken(BaseSeries());
        var series = FakeSeriesEvaluation(input, policy, [new(code, "raw series finding")]);
        var seasons = SeasonsOf(input);

        var broken = new SeasonEvaluator().Evaluate(seasons.Single(s => s.Key.SeasonNumber == 2), series, policy, [], Now);
        Assert.Contains(seasonCode, Codes(broken.EligibilityFindings));
        Assert.DoesNotContain(code, Codes(broken.EligibilityFindings));

        var clean = new SeasonEvaluator().Evaluate(seasons.Single(s => s.Key.SeasonNumber == 1), series, policy, [], Now);
        Assert.DoesNotContain(seasonCode, Codes(clean.EligibilityFindings));
        Assert.DoesNotContain(code, Codes(clean.EligibilityFindings));
        Assert.True(clean.IsEligible);
    }

    [Theory]
    [MemberData(nameof(ProtectionCodes))]
    public void SeriesProtectionFindingReachesEverySeasonPrefixedUnlessExcluded(string code)
    {
        var policy = new SeriesPolicy();
        var input = BaseSeries();
        var finding = new SeriesFinding(code, $"Message for {code}");
        var series = FakeSeriesEvaluation(input, policy, protection: [finding]);
        var excluded = SeasonInheritance.ExcludedProtectionCodes.Contains(code);

        foreach (var season in SeasonsOf(input))
        {
            var result = new SeasonEvaluator().Evaluate(season, series, policy, [], Now);

            if (excluded)
            {
                Assert.Empty(result.ProtectionFindings);
                Assert.False(result.IsProtected);
            }
            else
            {
                Assert.Equal([finding with
                    {
                        Code = $"series-{code}",
                    }],
                    result.ProtectionFindings);

                Assert.True(result.IsProtected);
                Assert.False(result.CanRecommend);
            }
        }
    }

    [Fact]
    public void SeasonSourceFindingsReachTheSeasonButNotTheSeries()
    {
        var finding = new SeriesFinding("watch-season-unresolved", "A history row could not be attributed.");
        var input = BaseSeries();
        var series = new SeriesEvaluator().Evaluate(input, new(), [], Now);

        Assert.DoesNotContain(series.EligibilityFindings, f => f.Code == finding.Code);

        var result = EvaluateSeason(input, 1, findings: [finding]);
        Assert.Contains(finding, result.EligibilityFindings);
        Assert.False(result.CanRecommend);
    }

    private static (SeriesScoringInput Input, SeriesPolicy Policy, IReadOnlyList<SeriesProtectionRule> Rules)[]
        RealSeriesCases()
    {
        var requests = new SeriesPolicy
        {
            ProtectRecentlyRequestedSeries = true,
        };

        var recent = Now.AddDays(-1);

        return
        [
            (BaseSeries(), new(), []),
            (BaseSeries(), requests, []),
            (BaseSeries() with
            {
                Requests = new RequestHistorySummary(1, Now.AddDays(-5), Now),
                RequestIdentityConflict = true,
            }, requests, []),
            (BaseSeries() with
            {
                Lifecycle = SeriesLifecycle.Continuing,
                Episodes = [new(1, 1, 1, recent, 10)],
                Files = [new(10, 100, recent)],
            }, new(), []),
            (BaseSeries() with
            {
                InventoryComplete = false,
                IdentityResolved = false,
                Identity = new(0, null, null, null),
                Lifecycle = SeriesLifecycle.Unknown,
                InventoryAsOfUtc = Now.AddDays(-30),
                Episodes = [],
                Files = [],
            }, new(), []),
            (BaseSeries() with
            {
                SeriesAddedUtc = null,
                Episodes = [new(1, 1, 1, Now.AddDays(10), 10), new(2, 1, 2, null, 10)],
                Files = [new(10, 100, null)],
            }, new(), []),
            (BaseSeries() with
            {
                MetadataComplete = false,
                Credits = [new(8, "Synthetic person", SeriesCreditRole.Cast)],
                Companies = [new(9, "Synthetic company")],
                Tags = [7],
                SourceFindings = [new("source-tmdb-failure", "TMDb was unavailable.")],
            }, new(),
            [
                new(Guid.NewGuid(), SeriesProtectionKind.Series, 100, null, "Series"),
                new(Guid.NewGuid(), SeriesProtectionKind.Manual, 1, null, "Manual"),
                new(Guid.NewGuid(), SeriesProtectionKind.Person, 8, SeriesCreditRole.Cast, "Person"),
                new(Guid.NewGuid(), SeriesProtectionKind.Company, 9, null, "Company"),
                new(Guid.NewGuid(), SeriesProtectionKind.SonarrTag, 7, null, "Tag"),
                new(Guid.NewGuid(), SeriesProtectionKind.Season, 100, null, "Season", 1),
            ]),
        ];
    }

    [Fact]
    public void RealSeriesEvaluatorOnlyProducesCodesTheCatalogueListsAndTheCatalogueIsComplete()
    {
        HashSet<string> eligibility = [];
        HashSet<string> protection = [];

        foreach (var (input, policy, rules) in RealSeriesCases())
        {
            var result = new SeriesEvaluator().Evaluate(input, policy, rules, Now);
            var sourceCodes = input.SourceFindings.Select(f => f.Code);

            Assert.All(result.EligibilityFindings,
                f => Assert.Contains(f.Code, SeriesFindingCodes.Eligibility.Concat(sourceCodes)));

            Assert.All(result.ProtectionFindings, f => Assert.Contains(f.Code, SeriesFindingCodes.Protection));

            eligibility.UnionWith(Codes(result.EligibilityFindings));
            protection.UnionWith(Codes(result.ProtectionFindings));
        }

        // Every listed code is producible, so the lists do not drift ahead of the evaluators either.
        Assert.Empty(SeriesFindingCodes
            .Eligibility
            .Except(eligibility));

        Assert.Empty(SeriesFindingCodes
            .Protection
            .Except(protection));
    }

    [Fact]
    public void RealSeriesFindingsReachSeasonsWithTheExpectedShape()
    {
        foreach (var (input, policy, rules) in RealSeriesCases())
        {
            var series = new SeriesEvaluator().Evaluate(input, policy, rules, Now);

            foreach (var season in SeasonsOf(input))
            {
                var result = new SeasonEvaluator().Evaluate(season, series, policy, [], Now);

                // Every non-excluded series eligibility finding is present in the season, unchanged.
                foreach (var finding in series.EligibilityFindings)
                    if (!SeasonInheritance.ExcludedEligibilityCodes.Contains(finding.Code))
                        Assert.Contains(finding, result.EligibilityFindings);
                    else
                        Assert.DoesNotContain(result.EligibilityFindings, f => f.Code == finding.Code);

                foreach (var finding in series.ProtectionFindings)
                    if (!SeasonInheritance.ExcludedProtectionCodes.Contains(finding.Code))
                        Assert.Contains(finding with
                            {
                                Code = $"series-{finding.Code}",
                            },
                            result.ProtectionFindings);
                    else
                        Assert.DoesNotContain(result.ProtectionFindings, f => f.Code.EndsWith(finding.Code, StringComparison.Ordinal));
            }
        }
    }

    // ---------------------------------------------------------------- season-scoped airing and addition

    [Fact]
    public void FutureAiringEpisodeBlocksOnlyItsSeasonEvenThoughTheSeriesHasAiringFuture()
    {
        var input = WithEpisodes(BaseSeries(),
            e => e.EpisodeNumber == 2
                ? e with
                {
                    AirDateUtc = Now.AddDays(10),
                }
                : e,
            2);

        var series = new SeriesEvaluator().Evaluate(input, new(), [], Now);
        Assert.Contains(series.EligibilityFindings, f => f.Code == SeriesFindingCodes.AiringFuture);

        var one = EvaluateSeason(input, 1);
        Assert.DoesNotContain(one.EligibilityFindings, f => f.Code is "season-airing-future" or "airing-future");
        Assert.True(one.IsEligible);
        Assert.True(one.CanRecommend);

        var two = EvaluateSeason(input, 2);
        Assert.Contains(two.EligibilityFindings, f => f.Code == "season-airing-future");
        Assert.DoesNotContain(two.EligibilityFindings, f => f.Code == "airing-future");
        Assert.False(two.CanRecommend);
    }

    [Fact]
    public void MissingAirDateBlocksOnlyItsSeason()
    {
        var input = WithEpisodes(BaseSeries(),
            e => e.EpisodeNumber == 1
                ? e with
                {
                    AirDateUtc = null,
                }
                : e,
            2);

        var series = new SeriesEvaluator().Evaluate(input, new(), [], Now);
        Assert.Contains(series.EligibilityFindings, f => f.Code == SeriesFindingCodes.AiringUnknown);

        var one = EvaluateSeason(input, 1);
        Assert.True(one.IsEligible);
        Assert.True(one.CanRecommend);

        var two = EvaluateSeason(input, 2);
        Assert.Contains(two.EligibilityFindings, f => f.Code == "season-airing-unknown");
        Assert.DoesNotContain(two.EligibilityFindings, f => f.Code == "airing-unknown");
        Assert.False(two.CanRecommend);
    }

    [Fact]
    public void UnknownAddedTimeOfASeasonFileBlocksOnlyThatSeason()
    {
        var input = BaseSeries() with
        {
            Files = [new(10, 100, Now.AddYears(-1)), new(20, 200, null)],
        };

        var series = new SeriesEvaluator().Evaluate(input, new(), [], Now);
        Assert.Contains(series.EligibilityFindings, f => f.Code == SeriesFindingCodes.AdditionUnknown);

        var one = EvaluateSeason(input, 1);
        Assert.True(one.IsEligible);
        Assert.True(one.CanRecommend);
        Assert.NotNull(one.Input.EffectiveAddedUtc);

        var two = EvaluateSeason(input, 2);
        Assert.Contains(two.EligibilityFindings, f => f.Code == "season-addition-unknown");
        Assert.DoesNotContain(two.EligibilityFindings, f => f.Code == "addition-unknown");
        Assert.Null(two.Input.EffectiveAddedUtc);
        Assert.Contains(two.ScoringFindings, f => f.Code == $"scoring-{SeasonRuleIds.TimeSinceAdded}");
        Assert.False(two.CanRecommend);
    }

    [Fact]
    public void UnknownSeriesAddedTimeBlocksEverySeasonAndFutureFileAddedTimeBlocksItsSeason()
    {
        var noSeriesAdded = BaseSeries() with
        {
            SeriesAddedUtc = null,
        };

        Assert.All([1, 2], s => Assert.Contains(EvaluateSeason(noSeriesAdded, s)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.AdditionUnknown));

        var future = BaseSeries() with
        {
            Files = [new(10, 100, Now.AddYears(-1)), new(20, 200, Now.AddDays(3))],
        };

        Assert.DoesNotContain(EvaluateSeason(future, 1)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.AdditionUnknown);

        Assert.Contains(EvaluateSeason(future, 2)
                .EligibilityFindings,
            f => f.Code == SeasonFindingCodes.AdditionUnknown);
    }

    [Fact]
    public void RecentlyAiredEpisodeProtectsOnlyItsSeasonButTheSeriesGraceIsInherited()
    {
        var input = WithEpisodes(BaseSeries(),
            e => e.EpisodeNumber == 2
                ? e with
                {
                    AirDateUtc = Now.AddDays(-2),
                }
                : e,
            2);

        var one = EvaluateSeason(input, 1);
        Assert.DoesNotContain(one.ProtectionFindings, f => f.Code == "season-airing-grace");
        Assert.Contains(one.ProtectionFindings, f => f.Code == "series-latest-airing-grace");
        Assert.DoesNotContain(one.ProtectionFindings, f => f.Code == SeasonFindingCodes.AdditionGrace);

        var two = EvaluateSeason(input, 2);
        Assert.Contains(two.ProtectionFindings, f => f.Code == "season-airing-grace");
        Assert.Contains(two.ProtectionFindings, f => f.Code == "series-latest-airing-grace");
        Assert.False(two.CanRecommend);
    }

    [Fact]
    public void SeasonAiringGraceWithoutSeriesGraceCannotHappenButGraceLengthFollowsPolicy()
    {
        var input = WithEpisodes(BaseSeries(),
            e => e with
            {
                AirDateUtc = Now.AddDays(-40),
            },
            2);

        var policy = new SeriesPolicy
        {
            LatestAiringGracePeriod = TimeSpan.FromDays(60),
        };

        Assert.Contains(EvaluateSeason(input, 2, policy)
                .ProtectionFindings,
            f => f.Code == SeasonFindingCodes.AiringGrace);

        Assert.DoesNotContain(EvaluateSeason(input, 2)
                .ProtectionFindings,
            f => f.Code == SeasonFindingCodes.AiringGrace);
    }

    [Fact]
    public void RecentlyAddedFileProtectsOnlyItsSeason()
    {
        var input = BaseSeries() with
        {
            Files = [new(10, 100, Now.AddYears(-1)), new(20, 200, Now.AddDays(-1))],
        };

        var one = EvaluateSeason(input, 1);
        Assert.DoesNotContain(one.ProtectionFindings, f => f.Code == "season-addition-grace");
        Assert.Contains(one.ProtectionFindings, f => f.Code == "series-latest-addition-grace");

        var two = EvaluateSeason(input, 2);
        Assert.Contains(two.ProtectionFindings, f => f.Code == "season-addition-grace");
        Assert.Contains(two.ProtectionFindings, f => f.Code == "series-latest-addition-grace");
        Assert.False(two.CanRecommend);
    }

    // ---------------------------------------------------------------- series type and identity

    [Theory]
    [InlineData("anime")]
    [InlineData("ANIME")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void AnimeMissingAndUnknownSeriesTypesAreUnsupported(string? type)
    {
        var result = EvaluateSeason(BaseSeries() with
        {
            SeriesType = type,
        }, 1);

        Assert.Contains(result.EligibilityFindings, f => f.Code == "season-series-type-unsupported");
        Assert.False(result.CanRecommend);
    }

    [Theory]
    [InlineData("standard")]
    [InlineData("daily")]
    [InlineData("STANDARD")]
    [InlineData("Daily")]
    [InlineData(" daily ")]
    public void StandardAndDailySeriesTypesAreSupportedInAnyCase(string type)
    {
        var result = EvaluateSeason(BaseSeries() with
        {
            SeriesType = type,
        }, 1);

        Assert.DoesNotContain(result.EligibilityFindings, f => f.Code == SeasonFindingCodes.SeriesTypeUnsupported);
        Assert.True(result.CanRecommend);
    }

    [Fact]
    public void SupportedSeriesTypesAreStandardAndDailyOnly() =>
        Assert.Equal(["standard", "daily"], SeasonEligibilityEvaluator.SupportedSeriesTypes);

    [Fact]
    public void MissingTvdbIdMakesEverySeasonIdentityUnavailable()
    {
        var input = BaseSeries() with
        {
            Identity = new(1, null, 200, "tt123"),
        };

        foreach (var season in new[] { 1, 2 })
        {
            var result = EvaluateSeason(input, season);
            Assert.Contains(result.EligibilityFindings, f => f.Code == "season-identity-unavailable");
            Assert.Null(result.Input.Key.SeriesTvdbId);
            Assert.False(result.Input.Key.IsValid);
            Assert.False(result.CanRecommend);
        }
    }

    [Theory]
    [InlineData(0, 100, 1)]
    [InlineData(1, 0, 1)]
    [InlineData(1, 100, -1)]
    public void SeasonKeysWithAnInvalidPartAreNotValid(int sonarrId, int tvdbId, int seasonNumber) =>
        Assert.False(new SeasonKey(sonarrId, tvdbId, seasonNumber).IsValid);

    [Fact]
    public void ValidSeasonKeyIncludingSpecialsIsValid()
    {
        Assert.True(new SeasonKey(1, 100, 0).IsValid);
        Assert.True(new SeasonKey(1, 100, 3).IsValid);
        Assert.Equal(new SeasonKey(1, 100, 1), new SeasonKey(1, 100, 1));
    }

    // ---------------------------------------------------------------- scoring guard

    private static readonly string[] WatchRuleIds =
    [
        SeasonRuleIds.EpisodePlays, SeasonRuleIds.DistinctViewers, SeasonRuleIds.WatchRecency,
    ];

    [Fact]
    public void MissingSeasonWatchIsAnEligibilityFindingAndNeverZeroPlays()
    {
        var result = EvaluateSeason(BaseSeries(), 1, withWatch: false);

        Assert.Null(result.Input.Watch);
        Assert.Contains(result.EligibilityFindings, f => f.Code == "season-watch-unavailable");
        Assert.Null(result.TotalScore);
        Assert.False(result.CanRecommend);

        Assert.Equal(WatchRuleIds.Select(id => $"scoring-{id}"),
            result
                .ScoringFindings.Select(f => f.Code)
                .Where(c => WatchRuleIds.Any(id => c == $"scoring-{id}")));

        Assert.Equal(3, result.ScoringFindings.Count);

        // The three non-watch rules still explain themselves.
        Assert.DoesNotContain(result.Contributions, c => WatchRuleIds.Contains(c.RuleId));
        Assert.Equal(3, result.Contributions.Count);
    }

    [Fact]
    public void DisabledWatchRulesAreNotScoringFindingsButTheEligibilityFindingStillBlocks()
    {
        var policy = PolicyWithSeasonRules(id => new(id, 1, !WatchRuleIds.Contains(id)));

        var result = EvaluateSeason(BaseSeries(), 1, policy, false);

        Assert.Empty(result.ScoringFindings);
        Assert.NotNull(result.TotalScore);
        Assert.Contains(result.EligibilityFindings, f => f.Code == SeasonFindingCodes.WatchUnavailable);
        Assert.False(result.CanRecommend);
    }

    private static SeasonWatchAggregate InconsistentWatch(string name) =>
        name switch
        {
            "viewers-exceed-plays" => new(1, 2, Now.AddDays(-10), Now.AddDays(-365), Now),
            "zero-plays-with-last-watched" => new(0, 0, Now.AddDays(-10), Now.AddDays(-365), Now),
            "plays-without-last-watched" => new(3, 1, null, Now.AddDays(-365), Now),
            "stale-as-of" => new(0, 0, null, Now.AddDays(-380), Now.AddDays(-8)),
            "future-as-of" => new(0, 0, null, Now.AddDays(-365), Now.AddDays(1)),
            "window-shorter-than-lookback" => new(0, 0, null, Now.AddDays(-100), Now),
            "negative-plays" => new(-1, 0, null, Now.AddDays(-365), Now),
            "negative-viewers" => new(1, -1, Now.AddDays(-10), Now.AddDays(-365), Now),
            "last-watched-in-future" => new(1, 1, Now.AddDays(1), Now.AddDays(-365), Now),
            "last-watched-before-window" => new(1, 1, Now.AddDays(-400), Now.AddDays(-365), Now),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

    [Theory]
    [InlineData("viewers-exceed-plays")]
    [InlineData("zero-plays-with-last-watched")]
    [InlineData("plays-without-last-watched")]
    [InlineData("stale-as-of")]
    [InlineData("future-as-of")]
    [InlineData("window-shorter-than-lookback")]
    [InlineData("negative-plays")]
    [InlineData("negative-viewers")]
    [InlineData("last-watched-in-future")]
    [InlineData("last-watched-before-window")]
    public void InconsistentSeasonWatchIsAScoringFindingForEveryWatchRuleAndNullsTheTotal(string name)
    {
        var input = BaseSeries();
        var policy = new SeriesPolicy();
        var series = new SeriesEvaluator().Evaluate(input, policy, [], Now);

        var season = SeasonsOf(input)
            .Single(s => s.Key.SeasonNumber == 1) with
        {
            Watch = InconsistentWatch(name),
        };

        var result = new SeasonEvaluator().Evaluate(season, series, policy, [], Now);

        foreach (var id in WatchRuleIds)
            Assert.Contains(result.ScoringFindings, f => f.Code == $"scoring-{id}");

        Assert.Null(result.TotalScore);
        Assert.False(result.CanRecommend);
        Assert.DoesNotContain(result.EligibilityFindings, f => f.Code == SeasonFindingCodes.WatchUnavailable);
        Assert.DoesNotContain(result.Contributions, c => WatchRuleIds.Contains(c.RuleId));
    }

    [Fact]
    public void ConsistentWatchScoresAndPlaysWithLastWatchedAreAccepted()
    {
        var input = BaseSeries();
        var policy = new SeriesPolicy();
        var series = new SeriesEvaluator().Evaluate(input, policy, [], Now);

        var season = SeasonsOf(input)
            .Single(s => s.Key.SeasonNumber == 1) with
        {
            Watch = new(4, 2, Now.AddDays(-30), Now.AddDays(-365), Now.AddDays(-1)),
        };

        var result = new SeasonEvaluator().Evaluate(season, series, policy, [], Now);

        Assert.Empty(result.ScoringFindings);
        Assert.NotNull(result.TotalScore);
        Assert.Equal(6, result.Contributions.Count);
    }

    [Fact]
    public void ScoringRulesUseIndependentSeasonCapsAndWeights()
    {
        var input = BaseSeries() with
        {
            Episodes = [new(1, 1, 1, Now.AddYears(-1), 10)],
            Files = [new(10, 1000, Now.AddDays(-100))],
        };

        var policy = new SeriesPolicy
        {
            MaxTimeSinceLastWatchedForNormalization = TimeSpan.FromDays(100),
            MaxTimeSinceAddedForNormalization = TimeSpan.FromDays(200),
            MinimumVoteCountForRatingConfidence = 200,
            Season = new()
            {
                SeasonEpisodePlaysNormalizationCap = 40,
                SeasonDistinctViewersNormalizationCap = 8,
                SeasonStorageImpactNormalizationCapBytes = 2000,
                RuleSettings = SeasonRuleIds
                    .All
                    .Select(id => new SeriesRuleSetting(id, 2))
                    .ToArray(),
            },
        };

        var series = new SeriesEvaluator().Evaluate(input, policy, [], Now);

        var season = SeasonsOf(input)
            .Single() with
        {
            Watch = new(10, 2, Now.AddDays(-10), Now.AddDays(-365), Now),
        };

        var result = new SeasonEvaluator().Evaluate(season, series, policy, [], Now);

        Assert.Equal([
                SeasonRuleIds.EpisodePlays,
                SeasonRuleIds.DistinctViewers,
                SeasonRuleIds.WatchRecency,
                SeasonRuleIds.TimeSinceAdded,
                SeasonRuleIds.StorageImpact,
                SeasonRuleIds.AudienceRating,
            ],
            result
                .Contributions.Select(c => c.RuleId)
                .ToArray());

        var expected = new[] { 0.75, 0.75, 0.1, 0.5, 0.5, 0.4 };
        var actual = result
            .Contributions.Select(c => c.NormalizedValue)
            .ToArray();

        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], actual[i], 9);

        Assert.All(result.Contributions, c => Assert.Equal(2, c.Weight));
        Assert.Equal(6, result.TotalScore!.Value, 9);
        Assert.Empty(result.ScoringFindings);
    }

    [Fact]
    public void SeasonRulesDoNotDependOnTheSeriesRuleSettings()
    {
        var policy = new SeriesPolicy
        {
            RuleSettings = SeriesRuleIds
                .All
                .Select(id => new SeriesRuleSetting(id, 1, false))
                .ToArray(),
        };

        var result = EvaluateSeason(BaseSeries(), 1, policy);

        Assert.Equal(6, result.Contributions.Count);
        Assert.NotNull(result.TotalScore);
    }

    [Fact]
    public void ADisabledSeasonRuleProducesNeitherContributionNorFinding()
    {
        var policy = PolicyWithSeasonRules(id => new(id, 1, id != SeasonRuleIds.AudienceRating));

        var result = EvaluateSeason(BaseSeries() with
        {
            MetadataComplete = false,
        }, 1, policy);

        Assert.Equal(5, result.Contributions.Count);
        Assert.Empty(result.ScoringFindings);
        Assert.NotNull(result.TotalScore);
    }

    [Fact]
    public void MissingSeriesMetadataIsASeasonScoringFinding()
    {
        var result = EvaluateSeason(BaseSeries() with
        {
            AudienceRating = null,
        }, 1);

        Assert.Contains(result.ScoringFindings, f => f.Code == $"scoring-{SeasonRuleIds.AudienceRating}");
        Assert.Null(result.TotalScore);
        Assert.False(result.CanRecommend);
    }

    [Fact]
    public void AudienceRatingRuleReadsTheSeriesRatingAndSaysSo()
    {
        var result = EvaluateSeason(BaseSeries(), 1);

        var rating = result.Contributions.Single(c => c.RuleId == SeasonRuleIds.AudienceRating);
        Assert.Equal("Series audience rating", rating.DisplayName);
        Assert.Equal(0.8, rating.NormalizedValue, 9);
        Assert.Contains("Series audience rating", rating.Explanation);

        // The same value for every season, and it follows the series input.
        Assert.Equal(rating.NormalizedValue,
            EvaluateSeason(BaseSeries(), 2)
                .Contributions.Single(c => c.RuleId == SeasonRuleIds.AudienceRating)
                .NormalizedValue);

        Assert.Equal(0,
            EvaluateSeason(BaseSeries() with
                {
                    AudienceRating = 10,
                },
                    1)
                .Contributions.Single(c => c.RuleId == SeasonRuleIds.AudienceRating)
                .NormalizedValue);
    }

    [Fact]
    public void SeasonStorageImpactUsesOnlyOwnedBytes()
    {
        var result = EvaluateSeason(BaseSeries(), 2);

        // 200 owned bytes of the 20 GB default cap, not the 300-byte series.
        Assert.Equal(200d / 20_000_000_000,
            result.Contributions.Single(c => c.RuleId == SeasonRuleIds.StorageImpact)
                .NormalizedValue,
            15);
    }

    // ---------------------------------------------------------------- policy validation

    [Fact]
    public void DefaultSeasonPolicyValidatesAndHasTheDocumentedDefaults()
    {
        var policy = new SeasonPolicy();
        policy.Validate();

        Assert.False(policy.EnableSeasonCandidates);
        Assert.True(policy.ProtectSpecialsFromSeasonCleanup);
        Assert.Equal(10, policy.SeasonEpisodePlaysNormalizationCap);
        Assert.Equal(5, policy.SeasonDistinctViewersNormalizationCap);
        Assert.Equal(20_000_000_000, policy.SeasonStorageImpactNormalizationCapBytes);
        Assert.Equal(SeasonRuleIds.All, policy.RuleSettings.Select(s => s.RuleId));
        Assert.Equal(6, SeasonRuleIds.All.Count);

        Assert.Empty(SeasonRuleIds
            .All
            .Intersect(SeriesRuleIds.All));

        new SeriesPolicy().Validate();
    }

    private static SeasonPolicy InvalidSeasonPolicy(string name) =>
        name switch
        {
            "missing-rule" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Skip(1)
                    .Select(id => new SeriesRuleSetting(id))
                    .ToArray(),
            },
            "no-rules" => new()
            {
                RuleSettings = [],
            },
            "duplicate-rule" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Skip(1)
                    .Append(SeasonRuleIds.All[1])
                    .Select(id => new SeriesRuleSetting(id))
                    .ToArray(),
            },
            "extra-rule" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Append(SeasonRuleIds.All[0])
                    .Select(id => new SeriesRuleSetting(id))
                    .ToArray(),
            },
            "unknown-rule-id" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Skip(1)
                    .Append("tv-season-future-rule")
                    .Select(id => new SeriesRuleSetting(id))
                    .ToArray(),
            },
            "series-rule-id" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Skip(1)
                    .Append(SeriesRuleIds.EpisodePlays)
                    .Select(id => new SeriesRuleSetting(id))
                    .ToArray(),
            },
            "negative-weight" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Select((id, i) => new SeriesRuleSetting(id,
                        i == 2
                            ? -0.5
                            : 1))
                    .ToArray(),
            },
            "infinite-weight" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Select(id => new SeriesRuleSetting(id, double.PositiveInfinity))
                    .ToArray(),
            },
            "nan-weight" => new()
            {
                RuleSettings = SeasonRuleIds
                    .All.Select(id => new SeriesRuleSetting(id, double.NaN))
                    .ToArray(),
            },
            "zero-plays-cap" => new()
            {
                SeasonEpisodePlaysNormalizationCap = 0,
            },
            "zero-viewers-cap" => new()
            {
                SeasonDistinctViewersNormalizationCap = 0,
            },
            "zero-storage-cap" => new()
            {
                SeasonStorageImpactNormalizationCapBytes = 0,
            },
            "negative-cap" => new()
            {
                SeasonEpisodePlaysNormalizationCap = -3,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

    public static TheoryData<string> InvalidSeasonPolicyNames() =>
    [
        "missing-rule",
        "no-rules",
        "duplicate-rule",
        "extra-rule",
        "unknown-rule-id",
        "series-rule-id",
        "negative-weight",
        "infinite-weight",
        "nan-weight",
        "zero-plays-cap",
        "zero-viewers-cap",
        "zero-storage-cap",
        "negative-cap",
    ];

    [Theory]
    [MemberData(nameof(InvalidSeasonPolicyNames))]
    public void InvalidSeasonPolicyThrowsAndInvalidatesTheSeriesPolicy(string name)
    {
        var season = InvalidSeasonPolicy(name);

        Assert.Throws<ArgumentException>(season.Validate);

        Assert.Throws<ArgumentException>(new SeriesPolicy
        {
            Season = season,
        }.Validate);

        Assert.Throws<ArgumentException>(() => new SeasonEvaluator().Evaluate(
            SeasonsOf(BaseSeries())[0],
            new SeriesEvaluator().Evaluate(BaseSeries(), new(), [], Now),
            new()
            {
                Season = season,
            },
            [],
            Now));
    }

    [Fact]
    public void ZeroWeightSeasonRulesAreValid() =>
        PolicyWithSeasonRules(id => new(id, 0))
            .Validate();

    // ---------------------------------------------------------------- evaluate guards

    [Fact]
    public void EvaluateRejectsAnotherSeriesEvaluationAPolicyVersionOrATimeThatDiffers()
    {
        var input = BaseSeries();
        var policy = new SeriesPolicy();
        var series = new SeriesEvaluator().Evaluate(input, policy, [], Now);
        var season = SeasonsOf(input)[0];
        var evaluator = new SeasonEvaluator();

        // Sanity: the matching call succeeds.
        Assert.NotNull(evaluator.Evaluate(season, series, policy, [], Now));

        var other = BaseSeries() with
        {
            Identity = new(2, 101, 201, null),
        };

        var otherEvaluation = new SeriesEvaluator().Evaluate(other, policy, [], Now);

        var wrongSeries = Assert.Throws<ArgumentException>(() => evaluator.Evaluate(season, otherEvaluation, policy, [], Now));
        Assert.Equal("series", wrongSeries.ParamName);

        // An equal-valued copy is still another object: a season is bound to the evaluation it was built beside.
        var copyEvaluation = new SeriesEvaluator().Evaluate(input with
            {
                Title = input.Title,
            },
            policy,
            [],
            Now);

        Assert.Throws<ArgumentException>(() => evaluator.Evaluate(season, copyEvaluation, policy, [], Now));

        Assert.Throws<ArgumentException>(() => evaluator.Evaluate(season,
            series,
            policy with
            {
                PolicyVersion = policy.PolicyVersion + 1,
            },
            [],
            Now));

        Assert.Throws<ArgumentException>(() => evaluator.Evaluate(season, series, policy, [], Now.AddMinutes(1)));
    }

    [Fact]
    public void EvaluateRejectsNullArguments()
    {
        var input = BaseSeries();
        var policy = new SeriesPolicy();
        var series = new SeriesEvaluator().Evaluate(input, policy, [], Now);
        var season = SeasonsOf(input)[0];
        var evaluator = new SeasonEvaluator();

        Assert.Throws<ArgumentNullException>(() => evaluator.Evaluate(null!, series, policy, [], Now));
        Assert.Throws<ArgumentNullException>(() => evaluator.Evaluate(season, null!, policy, [], Now));
        Assert.Throws<ArgumentNullException>(() => evaluator.Evaluate(season, series, null!, [], Now));
    }

    [Fact]
    public void SeriesPolicyWithANullSeasonIsRejected() =>
        Assert.ThrowsAny<ArgumentException>(new SeriesPolicy
        {
            Season = null!,
        }.Validate);

    // ---------------------------------------------------------------- determinism and shape

    [Fact]
    public void IdenticalInputsGiveEqualFindingsContributionsAndTotal()
    {
        var watch = new SeasonWatchAggregate(7, 2, Now.AddDays(-20), Now.AddDays(-365), Now);

        SeasonEvaluation Run()
        {
            var input = BaseSeries() with
            {
                Lifecycle = SeriesLifecycle.Continuing,
                Episodes =
                [
                    new(1, 1, 1, Now.AddYears(-1), 10),
                    new(2, 2, 1, Now.AddDays(-3), 20),
                ],
            };

            var policy = new SeriesPolicy();
            var series = new SeriesEvaluator().Evaluate(input, policy, [], Now);

            var season = SeasonScoringInput
                .FromSeries(input,
                    new Dictionary<int, SeasonWatchAggregate>
                    {
                        [1] = watch,
                        [2] = watch,
                    },
                    [])
                .Single(s => s.Key.SeasonNumber == 2);

            return new SeasonEvaluator().Evaluate(season, series, policy, [], Now);
        }

        var first = Run();
        var second = Run();

        Assert.NotEmpty(first.ProtectionFindings);
        Assert.NotEmpty(first.Contributions);
        Assert.Equal(first.EligibilityFindings, second.EligibilityFindings);
        Assert.Equal(first.ProtectionFindings, second.ProtectionFindings);
        Assert.Equal(first.ScoringFindings, second.ScoringFindings);
        Assert.Equal(first.Contributions, second.Contributions);
        Assert.Equal(first.TotalScore, second.TotalScore);
        Assert.Equal(first.PolicyVersion, second.PolicyVersion);
        Assert.Equal(first.EvaluatedUtc, second.EvaluatedUtc);
    }

    [Fact]
    public void EvaluationRecordsPolicyVersionTimeAndKey()
    {
        var policy = new SeriesPolicy
        {
            PolicyVersion = 7,
        };

        var result = EvaluateSeason(BaseSeries(), 2, policy);

        Assert.Equal(7, result.PolicyVersion);
        Assert.Equal(Now, result.EvaluatedUtc);
        Assert.Equal(new SeasonKey(1, 100, 2), result.Input.Key);
        Assert.Equal(200, result.Input.StoredBytes);
        Assert.True(result.CanRecommend);
    }
}
