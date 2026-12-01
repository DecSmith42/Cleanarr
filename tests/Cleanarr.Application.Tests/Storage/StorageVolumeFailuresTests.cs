using System.Security;
using Cleanarr.Application.Storage;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Application.Tests.Storage;

public sealed class StorageVolumeFailuresTests
{
    private const string PathMessage = "Cannot read /media/disk_a/Sample Film (2020).";

    public static TheoryData<StorageVolumeFailureCategory> Categories() =>
        [.. Enum.GetValues<StorageVolumeFailureCategory>()];

    [Theory]
    [InlineData(StorageVolumeFailureCategory.MeasurementFailed, "Storage volume 'disk_a' could not be measured.")]
    [InlineData(StorageVolumeFailureCategory.NotReady, "Storage volume 'disk_a' is not ready.")]
    [InlineData(StorageVolumeFailureCategory.NotMounted, "Storage volume 'disk_a' is not on a mounted volume.")]
    [InlineData(StorageVolumeFailureCategory.IdentityUnknown,
        "Storage volume 'disk_a' has an unknown identity, so it cannot be told apart from other volumes.")]
    [InlineData(StorageVolumeFailureCategory.TimedOut,
        "Storage volume 'disk_a' did not respond within the measurement timeout.")]
    [InlineData(StorageVolumeFailureCategory.Stale,
        "Storage volume 'disk_a' has a measurement that is too old to use.")]
    [InlineData(StorageVolumeFailureCategory.Invalid, "Storage volume 'disk_a' reported an invalid measurement.")]
    public void VolumeMessage_IsFixedTextForEachCategory(StorageVolumeFailureCategory category, string expected) =>
        Assert.Equal(expected, StorageVolumeFailures.VolumeMessage(StorageVolumeName.Create("disk_a"), category));

    [Theory]
    [MemberData(nameof(Categories))]
    public void VolumeMessage_NamesOnlyTheLabel(StorageVolumeFailureCategory category)
    {
        var message = StorageVolumeFailures.VolumeMessage(StorageVolumeName.Create("disk_a"), category);

        Assert.Contains("'disk_a'", message);
        Assert.DoesNotContain("/", message);
        Assert.DoesNotContain("\\", message);
        Assert.DoesNotContain("media", message);

        // The label is the only part that varies.
        Assert.Equal(message.Replace("disk_a", "disk_b", StringComparison.Ordinal),
            StorageVolumeFailures.VolumeMessage(StorageVolumeName.Create("disk_b"), category));
    }

    [Fact]
    public void VolumeMessage_GivesEachCategoryItsOwnText() =>
        Assert.Equal(Enum.GetValues<StorageVolumeFailureCategory>().Length,
            Enum
                .GetValues<StorageVolumeFailureCategory>()
                .Select(category => StorageVolumeFailures.VolumeMessage(StorageVolumeName.Create("disk_a"), category))
                .Distinct(StringComparer.Ordinal)
                .Count());

    [Fact]
    public void VolumeMessage_RefusesANullVolume() =>
        Assert.Throws<ArgumentNullException>(() =>
            StorageVolumeFailures.VolumeMessage(null!, StorageVolumeFailureCategory.MeasurementFailed));

    [Theory]
    [InlineData(StorageVolumeFailureCategory.NotMounted, "The configured storage path is not on a mounted volume.")]
    [InlineData(StorageVolumeFailureCategory.NotReady, "The configured storage volume is not ready.")]
    [InlineData(StorageVolumeFailureCategory.MeasurementFailed, "The configured storage volume could not be measured.")]
    [InlineData(StorageVolumeFailureCategory.TimedOut, "The configured storage volume could not be measured.")]
    [InlineData(StorageVolumeFailureCategory.Invalid, "The configured storage volume could not be measured.")]
    public void LegacyMessage_IsFixedText(StorageVolumeFailureCategory category, string expected) =>
        Assert.Equal(expected, StorageVolumeFailures.LegacyMessage(category));

    [Theory]
    [MemberData(nameof(PathBearingFailures))]
    public void LegacyMessage_NeverContainsTheExceptionMessage(Type exceptionType)
    {
        var exception = PathBearing(exceptionType);
        var message = StorageVolumeFailures.LegacyMessage(StorageVolumeFailures.Categorize(exception));

        Assert.DoesNotContain(exception.Message, message);
        Assert.DoesNotContain("/media", message);
        Assert.DoesNotContain("Sample Film", message);
    }

    [Theory]
    [MemberData(nameof(PathBearingFailures))]
    public void VolumeMessage_NeverContainsTheExceptionMessage(Type exceptionType)
    {
        var exception = PathBearing(exceptionType);
        var message =
            StorageVolumeFailures.VolumeMessage(StorageVolumeName.Create("disk_a"),
                StorageVolumeFailures.Categorize(exception));

        Assert.DoesNotContain(exception.Message, message);
        Assert.DoesNotContain("Sample Film", message);
    }

    [Fact]
    public void Categorize_MapsTheTypedExceptions()
    {
        Assert.Equal(StorageVolumeFailureCategory.NotMounted,
            StorageVolumeFailures.Categorize(new StorageVolumeNotMountedException()));

        Assert.Equal(StorageVolumeFailureCategory.NotReady,
            StorageVolumeFailures.Categorize(new StorageVolumeNotReadyException()));

        Assert.Equal(StorageVolumeFailureCategory.TimedOut,
            StorageVolumeFailures.Categorize(new TimeoutException(PathMessage)));
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(DirectoryNotFoundException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(SecurityException))]
    [InlineData(typeof(NotSupportedException))]
    public void Categorize_FallsBackToMeasurementFailed(Type exceptionType) =>
        Assert.Equal(StorageVolumeFailureCategory.MeasurementFailed,
            StorageVolumeFailures.Categorize(PathBearing(exceptionType)));

    // Exceptions whose message can carry a configured path. The typed storage exceptions carry fixed text only.
    public static TheoryData<Type> PathBearingFailures() =>
    [
        typeof(IOException),
        typeof(UnauthorizedAccessException),
        typeof(InvalidOperationException),
        typeof(ArgumentException),
        typeof(TimeoutException),
    ];

    private static Exception PathBearing(Type exceptionType) =>
        (Exception)Activator.CreateInstance(exceptionType, PathMessage)!;
}
