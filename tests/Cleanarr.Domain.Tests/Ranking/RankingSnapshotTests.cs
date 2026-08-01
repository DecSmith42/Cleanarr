using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Ranking;

public sealed class RankingSnapshotTests
{
    private static RankingSnapshot CreateSnapshot(
        EligibilityResult? eligibility = null,
        ProtectionResult? protection = null,
        ScoreBreakdown? score = null) =>
        new()
        {
            RunId = Guid.NewGuid(),
            Movie = new()
            {
                TmdbId = 1,
            },
            Eligibility = eligibility ?? EligibilityResult.Eligible(),
            Protection = protection ?? ProtectionResult.NotProtected(),
            Score = score,
            ReclaimableBytes = 100,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = DateTimeOffset.UtcNow,
        };

    private static ScoreBreakdown CreateBreakdown() =>
        new()
        {
            Contributions = [],
            PolicyVersion = 1,
            CalculatedAtUtc = DateTimeOffset.UtcNow,
        };

    [Fact]
    public void IsRankable_WhenEligibleUnprotectedAndScored_IsTrue()
    {
        var snapshot = CreateSnapshot(score: CreateBreakdown());

        Assert.True(snapshot.IsRankable);
    }

    [Fact]
    public void IsRankable_WhenIneligible_IsFalse()
    {
        var ineligible = EligibilityResult.Ineligible(new EligibilityFinding
        {
            Reason = EligibilityReason.NoFile,
            Explanation = "No file.",
        });

        var snapshot = CreateSnapshot(ineligible, score: CreateBreakdown());

        Assert.False(snapshot.IsRankable);
    }

    [Fact]
    public void IsRankable_WhenProtected_IsFalse()
    {
        var protection = ProtectionResult.Protect(new ProtectionFinding
        {
            Reason = ProtectionReason.Manual,
            Explanation = "Manually protected.",
        });

        var snapshot = CreateSnapshot(protection: protection, score: CreateBreakdown());

        Assert.False(snapshot.IsRankable);
    }

    [Fact]
    public void IsRankable_WhenNotScored_IsFalse()
    {
        var snapshot = CreateSnapshot();

        Assert.False(snapshot.IsRankable);
    }

    [Fact]
    public void Constructor_WithNegativeReclaimableBytes_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateSnapshot() with
        {
            ReclaimableBytes = -1,
        });

    [Fact]
    public void Constructor_WithPolicyVersionBelowOne_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateSnapshot() with
        {
            PolicyVersion = 0,
        });
}
