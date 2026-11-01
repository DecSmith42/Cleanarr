using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;

namespace Cleanarr.Domain.Tests.Recommendations;

public sealed class StorageRecommendationSetTests
{
    private static ScoreBreakdown CreateBreakdown() =>
        new()
        {
            Contributions = [],
            PolicyVersion = 1,
            CalculatedAtUtc = DateTimeOffset.UtcNow,
        };

    private static StorageRecommendationItem CreateItem(long reclaimable, long cumulative) =>
        new()
        {
            Movie = new()
            {
                TmdbId = 1,
            },
            ReclaimableBytes = reclaimable,
            CumulativeReclaimedBytes = cumulative,
            Score = CreateBreakdown(),
        };

    [Fact]
    public void ProjectedFreeBytes_WithNoItems_EqualsCurrentFreeBytes()
    {
        var set = new StorageRecommendationSet
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            CurrentFreeBytes = 500,
            FreeSpaceBufferBytes = 1000,
            Items = [],
        };

        Assert.Equal(500, set.ProjectedFreeBytes);
        Assert.False(set.MeetsBuffer);
    }

    [Fact]
    public void ProjectedFreeBytes_WithItems_UsesLastItemCumulativeBytes()
    {
        var set = new StorageRecommendationSet
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            CurrentFreeBytes = 500,
            FreeSpaceBufferBytes = 1000,
            Items = [CreateItem(200, 200), CreateItem(300, 500)],
        };

        Assert.Equal(1000, set.ProjectedFreeBytes);
        Assert.True(set.MeetsBuffer);
    }

    [Fact]
    public void Constructor_WithNegativeCurrentFreeBytes_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new StorageRecommendationSet
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            CurrentFreeBytes = -1,
            FreeSpaceBufferBytes = 0,
            Items = [],
        });

    [Fact]
    public void Constructor_WithNegativeReclaimableBytes_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateItem(-1, 0));
}

public sealed class StorageRecommendationOutcomeTests
{
    [Fact]
    public void Available_CarriesTheRecommendationSet()
    {
        var set = new StorageRecommendationSet
        {
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            CurrentFreeBytes = 0,
            FreeSpaceBufferBytes = 0,
            Items = [],
        };

        var outcome = StorageRecommendationOutcome.Available(set);

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.Same(set, outcome.Recommendations);
    }

    [Fact]
    public void Unavailable_HasNoRecommendations()
    {
        var outcome = StorageRecommendationOutcome.Unavailable();

        Assert.Equal(StorageMeasurementStatus.Unavailable, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }

    [Fact]
    public void RankingOutdated_HasNoRecommendationsAndKeepsItsReason()
    {
        var outcome = StorageRecommendationOutcome.RankingOutdated("Policy changed.");

        Assert.Equal(StorageMeasurementStatus.RankingOutdated, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
        Assert.Equal("Policy changed.", outcome.WithheldReason);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void RankingOutdated_RequiresAReason(string reason) =>
        Assert.Throws<ArgumentException>(() => StorageRecommendationOutcome.RankingOutdated(reason));

    [Fact]
    public void Stale_HasNoRecommendations()
    {
        var outcome = StorageRecommendationOutcome.Stale();

        Assert.Equal(StorageMeasurementStatus.Stale, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }

    [Fact]
    public void Failed_HasNoRecommendations()
    {
        var outcome = StorageRecommendationOutcome.Failed();

        Assert.Equal(StorageMeasurementStatus.Failed, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }
}
