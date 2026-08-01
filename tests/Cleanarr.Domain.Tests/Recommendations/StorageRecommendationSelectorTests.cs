using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Recommendations;

public sealed class StorageRecommendationSelectorTests
{
    private static readonly DateTimeOffset GeneratedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly StorageRecommendationSelector _selector = new();

    private static ScoreBreakdown Breakdown(double normalizedValue) =>
        new()
        {
            Contributions =
            [
                new()
                {
                    RuleId = "test-rule",
                    DisplayName = "Test rule",
                    NormalizedValue = normalizedValue,
                    Weight = 1d,
                    Explanation = "Test.",
                },
            ],
            PolicyVersion = 1,
            CalculatedAtUtc = GeneratedAt,
        };

    private static RankingSnapshot RankableSnapshot(
        int tmdbId,
        double score,
        long reclaimableBytes,
        DateTimeOffset? lastWatchedUtc = null,
        int distinctViewers = 0,
        EligibilityResult? eligibility = null,
        ProtectionResult? protection = null,
        ScoreBreakdown? scoreBreakdown = null,
        bool includeReclaimableBytes = true,
        bool includeDistinctViewers = true) =>
        new()
        {
            RunId = Guid.NewGuid(),
            Movie = new()
            {
                TmdbId = tmdbId,
            },
            Eligibility = eligibility ?? EligibilityResult.Eligible(),
            Protection = protection ?? ProtectionResult.NotProtected(),
            Score = scoreBreakdown ?? Breakdown(score),
            ReclaimableBytes = includeReclaimableBytes
                ? reclaimableBytes
                : null,
            LastWatchedUtc = lastWatchedUtc,
            DistinctViewersInLookback = includeDistinctViewers
                ? distinctViewers
                : null,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = GeneratedAt,
        };

    // --- Exact stopping boundaries ---------------------------------------------------------

    [Fact]
    public void Select_WhenCurrentFreeBytesAlreadyMeetsBuffer_SelectsNothing()
    {
        var candidates = new[] { RankableSnapshot(1, 0.9, 1_000) };

        var result = _selector.Select(candidates, 1_000, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
        Assert.True(result.MeetsBuffer);
    }

    [Fact]
    public void Select_WhenCurrentFreeBytesExceedsBuffer_SelectsNothing()
    {
        var candidates = new[] { RankableSnapshot(1, 0.9, 1_000) };

        var result = _selector.Select(candidates, 2_000, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
        Assert.True(result.MeetsBuffer);
    }

    [Fact]
    public void Select_StopsAsSoonAsBufferIsExactlyMet_SelectingNoMoreThanNecessary()
    {
        var candidates = new[]
        {
            RankableSnapshot(1, 0.9, 400),
            RankableSnapshot(2, 0.8, 600),
            RankableSnapshot(3, 0.7, 1_000), // must not be selected: buffer already met after first two.
        };

        var result = _selector.Select(candidates, 0, 1_000, GeneratedAt);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal([1, 2], result.Items.Select(i => i.Movie.TmdbId));
        Assert.Equal(400, result.Items[0].CumulativeReclaimedBytes);
        Assert.Equal(1_000, result.Items[1].CumulativeReclaimedBytes);
        Assert.True(result.MeetsBuffer);
        Assert.Equal(1_000, result.ProjectedFreeBytes);
    }

    [Fact]
    public void Select_WhenOneItemOvershootsBuffer_StillStopsImmediatelyAfterThatItem()
    {
        var candidates = new[] { RankableSnapshot(1, 0.9, 5_000), RankableSnapshot(2, 0.8, 5_000) };

        var result = _selector.Select(candidates, 0, 1_000, GeneratedAt);

        Assert.Single(result.Items);
        Assert.Equal(1, result.Items[0].Movie.TmdbId);
        Assert.True(result.MeetsBuffer);
    }

    [Fact]
    public void Select_WhenEligibleBytesAreInsufficient_SelectsEveryEligibleCandidateAndDoesNotMeetBuffer()
    {
        var candidates = new[] { RankableSnapshot(1, 0.9, 100), RankableSnapshot(2, 0.8, 200) };

        var result = _selector.Select(candidates, 0, 10_000, GeneratedAt);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(300, result.ProjectedFreeBytes);
        Assert.False(result.MeetsBuffer);
    }

    [Fact]
    public void Select_WithNoCandidates_SelectsNothingAndDoesNotMeetBuffer()
    {
        var result = _selector.Select([], 0, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
        Assert.False(result.MeetsBuffer);
        Assert.Equal(0, result.ProjectedFreeBytes);
    }

    // --- Deterministic tie-breaking ---------------------------------------------------------

    [Fact]
    public void Select_OrdersByCleanupScoreDescendingFirst()
    {
        var candidates = new[]
        {
            RankableSnapshot(1, 0.5, 100), RankableSnapshot(2, 0.9, 100), RankableSnapshot(3, 0.7, 100),
        };

        var result = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);

        Assert.Equal([2, 3, 1], result.Items.Select(i => i.Movie.TmdbId));
    }

    [Fact]
    public void Select_WhenScoresTie_OrdersByOldestLastWatchedNext()
    {
        var older = GeneratedAt.AddDays(-400);
        var newer = GeneratedAt.AddDays(-10);

        var candidates = new[] { RankableSnapshot(1, 0.5, 100, newer), RankableSnapshot(2, 0.5, 100, older) };

        var result = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);

        Assert.Equal([2, 1], result.Items.Select(i => i.Movie.TmdbId));
    }

    [Fact]
    public void Select_WhenScoresTie_NeverWatchedSortsBeforeAnyActualLastWatchedDate()
    {
        var candidates = new[]
        {
            RankableSnapshot(1, 0.5, 100, GeneratedAt.AddDays(-9_000)), RankableSnapshot(2, 0.5, 100),
        };

        var result = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);

        Assert.Equal([2, 1], result.Items.Select(i => i.Movie.TmdbId));
    }

    [Fact]
    public void Select_WhenScoreAndLastWatchedTie_OrdersByFewerDistinctViewersNext()
    {
        var sameLastWatched = GeneratedAt.AddDays(-100);

        var candidates = new[]
        {
            RankableSnapshot(1, 0.5, 100, sameLastWatched, 5), RankableSnapshot(2, 0.5, 100, sameLastWatched, 1),
        };

        var result = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);

        Assert.Equal([2, 1], result.Items.Select(i => i.Movie.TmdbId));
    }

    [Fact]
    public void Select_WhenScoreLastWatchedAndViewersTie_OrdersByLargerReclaimableBytesNext()
    {
        var sameLastWatched = GeneratedAt.AddDays(-100);

        var candidates = new[]
        {
            RankableSnapshot(1, 0.5, 100, sameLastWatched, 2), RankableSnapshot(2, 0.5, 500, sameLastWatched, 2),
        };

        var result = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);

        Assert.Equal([2, 1], result.Items.Select(i => i.Movie.TmdbId));
    }

    [Fact]
    public void Select_WhenEverythingElseTies_OrdersByTmdbIdAscendingAsFinalTieBreak()
    {
        var sameLastWatched = GeneratedAt.AddDays(-100);

        var candidates = new[]
        {
            RankableSnapshot(30, 0.5, 100, sameLastWatched, 2),
            RankableSnapshot(10, 0.5, 100, sameLastWatched, 2),
            RankableSnapshot(20, 0.5, 100, sameLastWatched, 2),
        };

        var result = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);

        Assert.Equal([10, 20, 30], result.Items.Select(i => i.Movie.TmdbId));
    }

    [Fact]
    public void Select_IsDeterministicRegardlessOfInputOrder()
    {
        var sameLastWatched = GeneratedAt.AddDays(-100);

        var candidates = new[]
        {
            RankableSnapshot(30, 0.5, 100, sameLastWatched, 2),
            RankableSnapshot(10, 0.9, 100, sameLastWatched, 2),
            RankableSnapshot(20, 0.7, 100, sameLastWatched, 2),
        };

        var forward = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);
        var reversed = _selector.Select([.. candidates.Reverse()], 0, long.MaxValue, GeneratedAt);

        Assert.Equal(forward.Items.Select(i => i.Movie.TmdbId), reversed.Items.Select(i => i.Movie.TmdbId));
        Assert.Equal([10, 20, 30], forward.Items.Select(i => i.Movie.TmdbId));
    }

    // --- Overflow-safe byte math -------------------------------------------------------------

    [Fact]
    public void Select_WithReclaimableBytesNearLongMax_SaturatesInsteadOfOverflowing()
    {
        var candidates = new[]
        {
            RankableSnapshot(1, 0.9, long.MaxValue - 10), RankableSnapshot(2, 0.8, long.MaxValue - 10),
        };

        var result = _selector.Select(candidates, 0, long.MaxValue, GeneratedAt);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(long.MaxValue - 10, result.Items[0].CumulativeReclaimedBytes);
        // Adding a second huge value would overflow a plain `long` addition; it must saturate instead.
        Assert.Equal(long.MaxValue, result.Items[1].CumulativeReclaimedBytes);
        Assert.True(result.Items[1].CumulativeReclaimedBytes >= 0);
        Assert.True(result.MeetsBuffer);
        Assert.Equal(long.MaxValue, result.ProjectedFreeBytes);
    }

    [Fact]
    public void Select_WithCurrentFreeBytesNearLongMaxAndLargeReclaimable_ProjectedFreeBytesSaturates()
    {
        var candidates = new[] { RankableSnapshot(1, 0.9, 100) };

        var result = _selector.Select(candidates, long.MaxValue - 50, long.MaxValue, GeneratedAt);

        Assert.Single(result.Items);
        Assert.Equal(long.MaxValue, result.ProjectedFreeBytes);
        Assert.True(result.MeetsBuffer);
    }

    // --- Never selects protected/incomplete movies ------------------------------------------

    [Fact]
    public void Select_ExcludesIneligibleCandidates()
    {
        var ineligible = EligibilityResult.Ineligible(new EligibilityFinding
        {
            Reason = EligibilityReason.NoFile,
            Explanation = "No file.",
        });

        var candidates = new[] { RankableSnapshot(1, 0.9, 1_000, eligibility: ineligible) };

        var result = _selector.Select(candidates, 0, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
    }

    [Fact]
    public void Select_ExcludesProtectedCandidates()
    {
        var protection = ProtectionResult.Protect(new ProtectionFinding
        {
            Reason = ProtectionReason.AllowlistedMovie,
            Explanation = "Allowlisted.",
        });

        var candidates = new[] { RankableSnapshot(1, 0.9, 1_000, protection: protection) };

        var result = _selector.Select(candidates, 0, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
    }

    [Fact]
    public void Select_ExcludesUnscoredCandidates()
    {
        var candidates = new[]
        {
            RankableSnapshot(1, 0.9, 1_000) with
            {
                Score = null,
            },
        };

        var result = _selector.Select(candidates, 0, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
    }

    [Fact]
    public void Select_ExcludesCandidatesMissingReclaimableBytes()
    {
        var candidates = new[] { RankableSnapshot(1, 0.9, 1_000, includeReclaimableBytes: false) };

        var result = _selector.Select(candidates, 0, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
    }

    [Fact]
    public void Select_ExcludesCandidatesMissingDistinctViewerData()
    {
        var candidates = new[] { RankableSnapshot(1, 0.9, 1_000, includeDistinctViewers: false) };

        var result = _selector.Select(candidates, 0, 1_000, GeneratedAt);

        Assert.Empty(result.Items);
    }

    [Fact]
    public void Select_MixOfEligibleAndIneligible_OnlySelectsEligible()
    {
        var ineligible = EligibilityResult.Ineligible(new EligibilityFinding
        {
            Reason = EligibilityReason.Unreleased,
            Explanation = "Not released.",
        });

        var protection = ProtectionResult.Protect(new ProtectionFinding
        {
            Reason = ProtectionReason.Manual,
            Explanation = "Manual.",
        });

        var candidates = new[]
        {
            RankableSnapshot(1, 0.9, 500),
            RankableSnapshot(2, 0.8, 500, eligibility: ineligible),
            RankableSnapshot(3, 0.7, 500, protection: protection),
            RankableSnapshot(4, 0.6, 500, includeReclaimableBytes: false),
        };

        var result = _selector.Select(candidates, 0, 10_000, GeneratedAt);

        Assert.Single(result.Items);
        Assert.Equal(1, result.Items[0].Movie.TmdbId);
    }

    [Fact]
    public void Select_ThrowsOnNullCandidates() =>
        Assert.Throws<ArgumentNullException>(() => _selector.Select(null!, 0, 0, GeneratedAt));
}
