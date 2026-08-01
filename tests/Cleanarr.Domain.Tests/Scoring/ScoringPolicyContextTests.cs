using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Scoring;

public sealed class ScoringPolicyContextTests
{
    private static ScoringPolicyContext CreateValid() =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(14),
            FreeSpaceBufferBytes = 1_000_000_000,
        };

    [Fact]
    public void Constructor_WithValidValues_Succeeds()
    {
        var policy = CreateValid();

        Assert.Equal(1, policy.PolicyVersion);
    }

    [Fact]
    public void Constructor_WithPolicyVersionBelowOne_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            PolicyVersion = 0,
        });

    [Fact]
    public void Constructor_WithNegativeGracePeriod_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            PostReleaseGracePeriod = TimeSpan.FromSeconds(-1),
        });

    [Fact]
    public void Constructor_WithZeroLookbackWindow_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            WatchLookbackWindow = TimeSpan.Zero,
        });

    [Fact]
    public void Constructor_WithZeroFreshnessThreshold_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            DataFreshnessThreshold = TimeSpan.Zero,
        });

    [Fact]
    public void Constructor_WithNegativeFreeSpaceBuffer_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            FreeSpaceBufferBytes = -1,
        });

    [Fact]
    public void Constructor_WithoutOptionalScoringFields_UsesDocumentedDefaults()
    {
        var policy = CreateValid();

        Assert.Equal(100, policy.MinimumVoteCountForRatingConfidence);
        Assert.Equal(1d, policy.NeverWatchedNormalizedValue);
        Assert.Equal(TimeSpan.FromDays(365), policy.MaxTimeSinceLastWatchedForNormalization);
        Assert.Equal(20, policy.TotalPlaysNormalizationCap);
        Assert.Equal(5, policy.DistinctViewersNormalizationCap);
        Assert.Equal(TimeSpan.FromDays(730), policy.MaxTimeSinceAddedForNormalization);
        Assert.Equal(50_000_000_000, policy.StorageImpactNormalizationCapBytes);
    }

    [Fact]
    public void Constructor_WithMinimumVoteCountBelowOne_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            MinimumVoteCountForRatingConfidence = 0,
        });

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void Constructor_WithNeverWatchedValueOutsideZeroOneRange_Throws(double value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            NeverWatchedNormalizedValue = value,
        });

    [Fact]
    public void Constructor_WithZeroMaxTimeSinceLastWatched_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            MaxTimeSinceLastWatchedForNormalization = TimeSpan.Zero,
        });

    [Fact]
    public void Constructor_WithTotalPlaysNormalizationCapBelowOne_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            TotalPlaysNormalizationCap = 0,
        });

    [Fact]
    public void Constructor_WithDistinctViewersNormalizationCapBelowOne_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            DistinctViewersNormalizationCap = 0,
        });

    [Fact]
    public void Constructor_WithZeroMaxTimeSinceAdded_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            MaxTimeSinceAddedForNormalization = TimeSpan.Zero,
        });

    [Fact]
    public void Constructor_WithStorageImpactCapBelowOne_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateValid() with
        {
            StorageImpactNormalizationCapBytes = 0,
        });
}
