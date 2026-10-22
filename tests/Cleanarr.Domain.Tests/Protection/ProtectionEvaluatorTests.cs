using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Protection;

public sealed class ProtectionEvaluatorTests
{
    private static readonly DateTimeOffset AsOfUtc = new(2024, 6, 15, 0, 0, 0, TimeSpan.Zero);

    private readonly ProtectionEvaluator _evaluator = new();

    private static ScoringPolicyContext CreatePolicy(
        TimeSpan? postReleaseGrace = null,
        TimeSpan? recentlyAddedGrace = null,
        TimeSpan? freshness = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = postReleaseGrace ?? TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = freshness ?? TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = recentlyAddedGrace ?? TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 0,
        };

    private static ProtectionPolicy EmptyProtectionPolicy() =>
        new();

    private static MovieWatchAggregate CreateFreshWatch(DateTimeOffset asOfUtc) =>
        new(3, 2, asOfUtc.AddDays(-5), asOfUtc.AddDays(-365), asOfUtc, asOfUtc);

    private static MovieScoringInput CreateBaselineInput(int tmdbId = 1) =>
        new()
        {
            Identity = new()
            {
                TmdbId = tmdbId,
            },
            Release = new()
            {
                DigitalReleaseUtc = AsOfUtc.AddYears(-2),
            },
            File = new()
            {
                HasFile = true,
                AddedUtc = AsOfUtc.AddYears(-1),
            },
            Watch = CreateFreshWatch(AsOfUtc),
        };

    [Fact]
    public void Evaluate_WithNoRulesTriggered_IsNotProtected()
    {
        var result = _evaluator.Evaluate(CreateBaselineInput(), CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.False(result.IsProtected);
        Assert.Empty(result.Findings);
    }

    [Theory]
    [InlineData(-1, true)] // one day left in grace period
    [InlineData(0, false)] // exactly at boundary: grace period has fully elapsed
    [InlineData(1, false)]
    public void Evaluate_PostReleaseGracePeriod_Boundary(int daysPastGraceEnd, bool expectedProtected)
    {
        var releaseUtc = AsOfUtc - TimeSpan.FromDays(30) - TimeSpan.FromDays(daysPastGraceEnd);

        var input = CreateBaselineInput() with
        {
            Release = new()
            {
                DigitalReleaseUtc = releaseUtc,
            },
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(TimeSpan.FromDays(30)), EmptyProtectionPolicy(), AsOfUtc);

        Assert.Equal(expectedProtected, result.IsProtected);

        if (expectedProtected)
            Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.PostReleaseGracePeriod);
    }

    [Fact]
    public void Evaluate_WithNoEffectiveReleaseDate_DoesNotApplyPostReleaseGracePeriod()
    {
        var input = CreateBaselineInput() with
        {
            Release = new(),
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.DoesNotContain(result.Findings, f => f.Reason == ProtectionReason.PostReleaseGracePeriod);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void Evaluate_RecentlyAddedGracePeriod_Boundary(int daysPastGraceEnd, bool expectedProtected)
    {
        var addedUtc = AsOfUtc - TimeSpan.FromDays(14) - TimeSpan.FromDays(daysPastGraceEnd);

        var input = CreateBaselineInput() with
        {
            File = new()
            {
                HasFile = true,
                AddedUtc = addedUtc,
            },
        };

        var result = _evaluator.Evaluate(input,
            CreatePolicy(recentlyAddedGrace: TimeSpan.FromDays(14)),
            EmptyProtectionPolicy(),
            AsOfUtc);

        Assert.Equal(expectedProtected, result.IsProtected);

        if (expectedProtected)
            Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.RecentlyAddedGracePeriod);
    }

    [Fact]
    public void Evaluate_WithAllowlistedMovieTmdbId_IsProtected()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            AllowlistedMovieTmdbIds = [42],
        };

        var input = CreateBaselineInput(42);

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.AllowlistedMovie);
    }

    [Fact]
    public void Evaluate_WithNonMatchingAllowlistedMovieTmdbId_IsNotProtectedByAllowlist()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            AllowlistedMovieTmdbIds = [999],
        };

        var input = CreateBaselineInput(42);

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.DoesNotContain(result.Findings, f => f.Reason == ProtectionReason.AllowlistedMovie);
    }

    [Fact]
    public void Evaluate_WithAllowlistedPersonMatchingRole_IsProtected()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            AllowlistedPeople =
            [
                new()
                {
                    TmdbPersonId = 7,
                    Role = CreditRole.Director,
                },
            ],
        };

        var input = CreateBaselineInput() with
        {
            Credits = new()
            {
                People =
                [
                    new()
                    {
                        TmdbPersonId = 7,
                        DisplayName = "Synthetic director",
                        Role = CreditRole.Director,
                    },
                ],
                ProductionCompanyTmdbIds = [],
            },
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.AllowlistedPerson);
    }

    [Fact]
    public void Evaluate_WithAllowlistedPersonInDifferentRole_IsNotProtectedByPersonAllowlist()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            AllowlistedPeople =
            [
                new()
                {
                    TmdbPersonId = 7,
                    Role = CreditRole.Director,
                },
            ],
        };

        var input = CreateBaselineInput() with
        {
            Credits = new()
            {
                People =
                [
                    new()
                    {
                        TmdbPersonId = 7,
                        DisplayName = "Synthetic cast member",
                        Role = CreditRole.Cast,
                    },
                ],
                ProductionCompanyTmdbIds = [],
            },
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.DoesNotContain(result.Findings, f => f.Reason == ProtectionReason.AllowlistedPerson);
    }

    [Fact]
    public void Evaluate_WithAllowlistedCompany_IsProtected()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            AllowlistedCompanyTmdbIds = [55],
        };

        var input = CreateBaselineInput() with
        {
            Credits = new()
            {
                People = [],
                ProductionCompanyTmdbIds = [55],
            },
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.AllowlistedCompany);
    }

    [Fact]
    public void Evaluate_WithMatchingRadarrProtectionTag_IsProtected()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            ProtectionRadarrTagIds = [3],
        };

        var input = CreateBaselineInput() with
        {
            RadarrTagIds = [1, 3],
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.RadarrTag);
    }

    [Fact]
    public void Evaluate_WithNonMatchingRadarrTag_IsNotProtectedByTag()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            ProtectionRadarrTagIds = [3],
        };

        var input = CreateBaselineInput() with
        {
            RadarrTagIds = [1, 2],
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.DoesNotContain(result.Findings, f => f.Reason == ProtectionReason.RadarrTag);
    }

    [Fact]
    public void Evaluate_WithRadarrListMembership_IsProtected()
    {
        var input = CreateBaselineInput() with
        {
            IsOnRadarrImportList = true,
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.RadarrList);
    }

    [Fact]
    public void Evaluate_WithUnknownRadarrListMembership_IsProtectedForMissingData()
    {
        var input = CreateBaselineInput() with
        {
            IsOnRadarrImportList = null,
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.True(result.IsProtected);

        Assert.Contains(result.Findings,
            f => f.Reason == ProtectionReason.MissingRequiredData &&
                 f.Explanation.Contains("import-list membership", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Evaluate_WithRadarrListProtectionDisabled_IgnoresMembership(bool? membership)
    {
        var input = CreateBaselineInput() with
        {
            IsOnRadarrImportList = membership,
        };

        var policy = CreatePolicy() with
        {
            ProtectRadarrListMovies = false,
        };

        var result = _evaluator.Evaluate(input, policy, EmptyProtectionPolicy(), AsOfUtc);

        Assert.False(result.IsProtected);
        Assert.DoesNotContain(result.Findings, f => f.Reason == ProtectionReason.RadarrList);
    }

    [Fact]
    public void Evaluate_WithMissingAddedDate_IsProtectedWithMissingRequiredData()
    {
        var input = CreateBaselineInput() with
        {
            File = new()
            {
                HasFile = true,
                AddedUtc = null,
            },
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.MissingRequiredData);
    }

    [Fact]
    public void Evaluate_WithNullWatchData_IsProtectedWithMissingRequiredData()
    {
        var input = CreateBaselineInput() with
        {
            Watch = null,
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.MissingRequiredData);
    }

    [Fact]
    public void Evaluate_WithFreshZeroPlayWatchData_IsNotProtected()
    {
        // Zero plays is a known result for a complete lookback window, unlike unavailable (null) watch data.
        var input = CreateBaselineInput() with
        {
            Watch = new(0, 0, null, AsOfUtc.AddDays(-365), AsOfUtc, AsOfUtc),
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.False(result.IsProtected);
    }

    [Fact]
    public void Evaluate_WithUnknownWatchFreshness_IsProtectedWithMissingRequiredData()
    {
        var watch = new MovieWatchAggregate(1, 1, AsOfUtc.AddDays(-2), AsOfUtc.AddDays(-365), AsOfUtc, null);

        var input = CreateBaselineInput() with
        {
            Watch = watch,
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.MissingRequiredData);
    }

    [Theory]
    [InlineData(6, false)] // within freshness threshold
    [InlineData(7, false)] // exactly at boundary: not yet stale
    [InlineData(8, true)] // exceeds freshness threshold
    public void Evaluate_StaleWatchData_Boundary(int ageInDays, bool expectedProtected)
    {
        var watch = new MovieWatchAggregate(1,
            1,
            AsOfUtc.AddDays(-30),
            AsOfUtc.AddDays(-365),
            AsOfUtc,
            AsOfUtc.AddDays(-ageInDays));

        var input = CreateBaselineInput() with
        {
            Watch = watch,
        };

        var result = _evaluator.Evaluate(input,
            CreatePolicy(freshness: TimeSpan.FromDays(7)),
            EmptyProtectionPolicy(),
            AsOfUtc);

        Assert.Equal(expectedProtected, result.Findings.Any(f => f.Reason == ProtectionReason.MissingRequiredData));
    }

    [Fact]
    public void Evaluate_WithPersonAllowlistConfiguredButCreditsUnavailable_IsProtectedWithMissingRequiredData()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            AllowlistedPeople =
            [
                new()
                {
                    TmdbPersonId = 7,
                    Role = CreditRole.Director,
                },
            ],
        };

        var input = CreateBaselineInput() with
        {
            Credits = null,
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.MissingRequiredData);
    }

    [Fact]
    public void Evaluate_WithNoAllowlistsConfiguredAndCreditsUnavailable_IsNotProtected()
    {
        // No person/company allowlists are configured, so missing credits data has nothing to verify and
        // must not itself trigger protection.
        var input = CreateBaselineInput() with
        {
            Credits = null,
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc);

        Assert.False(result.IsProtected);
    }

    [Fact]
    public void Evaluate_WithMultipleTriggeredRules_ReturnsAllFindings()
    {
        var protectionPolicy = EmptyProtectionPolicy() with
        {
            AllowlistedMovieTmdbIds = [42],
        };

        var input = CreateBaselineInput(42) with
        {
            Watch = null,
        };

        var result = _evaluator.Evaluate(input, CreatePolicy(), protectionPolicy, AsOfUtc);

        Assert.True(result.IsProtected);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.AllowlistedMovie);
        Assert.Contains(result.Findings, f => f.Reason == ProtectionReason.MissingRequiredData);
    }

    [Fact]
    public void Evaluate_WithNullArguments_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            _evaluator.Evaluate(null!, CreatePolicy(), EmptyProtectionPolicy(), AsOfUtc));

        Assert.Throws<ArgumentNullException>(() =>
            _evaluator.Evaluate(CreateBaselineInput(), null!, EmptyProtectionPolicy(), AsOfUtc));

        Assert.Throws<ArgumentNullException>(() =>
            _evaluator.Evaluate(CreateBaselineInput(), CreatePolicy(), null!, AsOfUtc));
    }
}
