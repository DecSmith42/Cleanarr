using Cleanarr.Application.Storage;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Application.Tests.Storage;

public sealed class StorageVolumeDisplayTests
{
    public static TheoryData<StorageVolumeFailureCategory> Categories() =>
        [.. Enum.GetValues<StorageVolumeFailureCategory>()];

    public static TheoryData<StorageAllocationCode> UnallocatedCodes() =>
        [.. Enum.GetValues<StorageAllocationCode>().Where(code => code != StorageAllocationCode.Allocated)];

    [Fact]
    public void WithheldMessage_GivesEachCategoryItsOwnText() =>
        Assert.Equal(Enum.GetValues<StorageVolumeFailureCategory>().Length,
            Enum
                .GetValues<StorageVolumeFailureCategory>()
                .Select(category => StorageVolumeDisplay.WithheldMessage(StorageVolumeStatus.Failed, category))
                .Distinct(StringComparer.Ordinal)
                .Count());

    [Theory]
    [MemberData(nameof(Categories))]
    public void WithheldMessage_NamesNoPath(StorageVolumeFailureCategory category)
    {
        var message = StorageVolumeDisplay.WithheldMessage(StorageVolumeStatus.Failed, category);

        Assert.DoesNotContain('/', message);
        Assert.DoesNotContain('\\', message);
        Assert.Contains("withheld", message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithheldMessage_RefusesAnAvailableGroup() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StorageVolumeDisplay.WithheldMessage(StorageVolumeStatus.Available, null));

    [Fact]
    public void StatusLabel_GivesEachStatusItsOwnLabel() =>
        Assert.Equal(Enum.GetValues<StorageVolumeStatus>().Length,
            Enum
                .GetValues<StorageVolumeStatus>()
                .Select(StorageVolumeDisplay.StatusLabel)
                .Distinct(StringComparer.Ordinal)
                .Count());

    [Theory]
    [MemberData(nameof(UnallocatedCodes))]
    public void NotCountedMessage_StartsWithTheFindingCodeAndNamesNoPath(StorageAllocationCode code)
    {
        var allocation = StorageAllocation.NotAllocated(code);

        var message = StorageVolumeDisplay.NotCountedMessage(allocation);

        Assert.StartsWith($"{allocation.FindingCode}: ", message, StringComparison.Ordinal);
        Assert.DoesNotContain('/', message);
        Assert.DoesNotContain('\\', message);
    }

    [Fact]
    public void NotCountedMessage_ForAWithheldVolume_NamesTheVolume() =>
        Assert.Equal("On volume disk_b, whose recommendations are withheld.",
            StorageVolumeDisplay.NotCountedMessage(StorageAllocation.Allocated(StorageVolumeName.Create("disk_b"))));

    [Fact]
    public void NotCountedMessage_WithNoStoredAllocation_IsPathMissing() =>
        Assert.StartsWith("storage-path-missing: ", StorageVolumeDisplay.NotCountedMessage(null), StringComparison.Ordinal);

    [Theory]
    [InlineData(StorageVolumeMode.LayoutChangedReason, true)]
    [InlineData(StorageVolumeMode.RankingPredatesLayoutReason, true)]
    [InlineData(StorageVolumeMode.MixedRunsReason, false)]
    [InlineData(StorageVolumeMode.NoRadarrMappingsReason, false)]
    [InlineData(null, false)]
    public void IsLayoutMismatch_IsTrueOnlyForTheLayoutReasons(string? reason, bool expected) =>
        Assert.Equal(expected, StorageVolumeDisplay.IsLayoutMismatch(reason));
}
