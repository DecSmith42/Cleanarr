using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Domain.Tests.Recommendations;

public sealed class PerVolumeOutcomeTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static StorageRecommendationSet EmptySet() =>
        new()
        {
            GeneratedAtUtc = Now,
            CurrentFreeBytes = 100,
            FreeSpaceBufferBytes = 50,
            Items = [],
        };

    private static VolumeGroupRecommendation AvailableGroup(string name, StorageRecommendationSet? set) =>
        new()
        {
            GroupName = name,
            Members = [StorageVolumeName.Create(name)],
            Status = StorageVolumeStatus.Available,
            FreeBytes = 100,
            TotalBytes = 1_000,
            AsOfUtc = Now,
            Set = set,
        };

    private static VolumeGroupRecommendation WithheldGroup(
        string name,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category,
        StorageRecommendationSet? set = null) =>
        new()
        {
            GroupName = name,
            Members = [StorageVolumeName.Create(name)],
            Status = status,
            FailureCategory = category,
            Set = set,
        };

    [Fact]
    public void PerVolume_HasPerVolumeStatus_NoSingleSet_AndNoReason()
    {
        var outcome = StorageRecommendationOutcome.PerVolume(
            [AvailableGroup("disk_a", EmptySet())],
            [new(1, StorageAllocationCode.Unmapped)]);

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
        Assert.Null(outcome.WithheldReason);
    }

    [Fact]
    public void PerVolume_CopiesTheLists()
    {
        var available = AvailableGroup("disk_a", EmptySet());

        var withheld = WithheldGroup("disk_b",
            StorageVolumeStatus.Failed,
            StorageVolumeFailureCategory.MeasurementFailed);

        var unallocated = new UnallocatedItem(1, StorageAllocationCode.Unmapped);
        var onWithheld = new UnallocatedItem(2, StorageAllocationCode.Allocated);

        List<VolumeGroupRecommendation> volumes = [available, withheld];
        List<UnallocatedItem> items = [unallocated, onWithheld];

        var outcome = StorageRecommendationOutcome.PerVolume(volumes, items);

        volumes.Clear();
        items.Add(new(3, StorageAllocationCode.PathMissing));

        Assert.Equal([available, withheld], outcome.Volumes);
        Assert.Equal([unallocated, onWithheld], outcome.Unallocated);
    }

    [Fact]
    public void PerVolume_AcceptsEmptyLists()
    {
        var outcome = StorageRecommendationOutcome.PerVolume([], []);

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Empty(outcome.Volumes);
        Assert.Empty(outcome.Unallocated);
    }

    [Fact]
    public void PerVolume_ThrowsWhenAnAvailableGroupHasNoSet()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            StorageRecommendationOutcome.PerVolume([AvailableGroup("disk_a", null)], []));

        Assert.Equal("volumes", exception.ParamName);
    }

    [Theory]
    [InlineData(StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady)]
    [InlineData(StorageVolumeStatus.Stale, StorageVolumeFailureCategory.Stale)]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed)]
    [InlineData(StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid)]
    [InlineData(StorageVolumeStatus.IdentityUnknown, StorageVolumeFailureCategory.IdentityUnknown)]
    public void PerVolume_ThrowsWhenAWithheldGroupHasASet(
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category)
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            StorageRecommendationOutcome.PerVolume([WithheldGroup("disk_a", status, category, EmptySet())], []));

        Assert.Equal("volumes", exception.ParamName);
    }

    [Fact]
    public void PerVolume_ThrowsOnANullEntry()
    {
        Assert.Throws<ArgumentException>(() => StorageRecommendationOutcome.PerVolume([null!], []));
    }

    [Fact]
    public void PerVolume_ThrowsOnNullLists()
    {
        Assert.Throws<ArgumentNullException>(() => StorageRecommendationOutcome.PerVolume(null!, []));
        Assert.Throws<ArgumentNullException>(() => StorageRecommendationOutcome.PerVolume([], null!));
    }

    public static TheoryData<string> OtherOutcomes =>
        ["Available", "Unavailable", "UnavailableWithReason", "Stale", "Failed", "RankingOutdated"];

    [Theory]
    [MemberData(nameof(OtherOutcomes))]
    public void OtherStatuses_HaveEmptyVolumesAndUnallocated(string kind)
    {
        var outcome = kind switch
        {
            "Available" => StorageRecommendationOutcome.Available(EmptySet()),
            "Unavailable" => StorageRecommendationOutcome.Unavailable(),
            "UnavailableWithReason" => StorageRecommendationOutcome.Unavailable("Not available in this test."),
            "Stale" => StorageRecommendationOutcome.Stale(),
            "Failed" => StorageRecommendationOutcome.Failed(),
            "RankingOutdated" => StorageRecommendationOutcome.RankingOutdated("Outdated in this test."),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        Assert.NotEqual(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Empty(outcome.Volumes);
        Assert.Empty(outcome.Unallocated);
    }
}
