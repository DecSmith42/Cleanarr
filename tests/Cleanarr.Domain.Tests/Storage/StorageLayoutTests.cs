using Cleanarr.Domain.Storage;
using static Cleanarr.Domain.Tests.Storage.StorageLayoutTestData;

namespace Cleanarr.Domain.Tests.Storage;

public sealed class StorageLayoutTests
{
    [Theory]
    [InlineData("a")]
    [InlineData("disk_a")]
    [InlineData("d1")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345")]
    public void VolumeName_AcceptsTheDocumentedPattern(string value) =>
        Assert.Equal(value, StorageVolumeName.Create(value).Value);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Disk_a")]
    [InlineData("disk-a")]
    [InlineData("1disk")]
    [InlineData("_disk")]
    [InlineData("disk a")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    [InlineData("disk_a\n")]
    public void VolumeName_RefusesEverythingElse(string? value)
    {
        Assert.False(StorageVolumeName.TryCreate(value, out var name));
        Assert.Null(name);
    }

    [Fact]
    public void VolumeName_ErrorDoesNotRepeatTheValue()
    {
        var error = Assert.Throws<ArgumentException>(() => StorageVolumeName.Create("Secret-Name"));

        Assert.DoesNotContain("Secret-Name", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VolumeName_ComparesOrdinally()
    {
        Assert.Equal(StorageVolumeName.Create("disk_a"), StorageVolumeName.Create("disk_a"));
        Assert.True(StorageVolumeName.Create("disk_a").CompareTo(StorageVolumeName.Create("disk_b")) < 0);
    }

    [Fact]
    public void VolumesFor_ListsEachTargetedVolumeOnceByName()
    {
        var layout = Layout(
            [Volume("disk_c", "/media/disk_c"), Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_c"),
            Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_a"),
            Mapping(StorageSource.Radarr, "/remote/movies-4k", "disk_a"));

        Assert.Equal([StorageVolumeName.Create("disk_a"), StorageVolumeName.Create("disk_c")],
            layout.VolumesFor(StorageSource.Radarr));

        Assert.Empty(layout.VolumesFor(StorageSource.Sonarr));
        Assert.Equal(["disk_a", "disk_b", "disk_c"], layout.Volumes.Select(volume => volume.Name.Value));
        Assert.Equal("/media/disk_b", layout.FindVolume(StorageVolumeName.Create("disk_b"))!.Path);
        Assert.False(layout.IsLegacy);
        Assert.Equal(StorageLayout.DefaultMeasurementTimeout, layout.MeasurementTimeout);
    }

    [Fact]
    public void Constructor_RefusesAMappingToAnUnknownVolume() =>
        Assert.Throws<ArgumentException>(() => Layout([Volume("disk_a", "/media/disk_a")],
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_b")));

    [Fact]
    public void Constructor_RefusesDuplicateNamesPathsAndMappings()
    {
        Assert.Throws<ArgumentException>(() =>
            Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_a", "/media/disk_b")]));

        Assert.Throws<ArgumentException>(() =>
            Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media//disk_a/")]));

        Assert.Throws<ArgumentException>(() => Layout([Volume("disk_a", "/media/disk_a")],
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
            Mapping(StorageSource.Radarr, "/remote/movies/", "disk_a")));
    }

    [Fact]
    public void Constructor_AllowsOnePrefixForEachSource()
    {
        var layout = Layout([Volume("disk_a", "/media/disk_a")],
            Mapping(StorageSource.Radarr, "/remote/media", "disk_a"),
            Mapping(StorageSource.Sonarr, "/remote/media", "disk_a"));

        Assert.Equal(2, layout.Mappings.Count);
    }

    [Fact]
    public void Constructor_RefusesANonPositiveTimeout() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new StorageLayout([Volume("disk_a", "/media/disk_a")], [], TimeSpan.Zero));

    [Fact]
    public void Volume_RefusesARelativePathWithoutRepeatingIt()
    {
        var error = Assert.Throws<ArgumentException>(() => Volume("disk_a", "secret/relative"));

        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Volume_ToStringDoesNotContainThePath() =>
        Assert.DoesNotContain("secret", Volume("disk_a", "/media/secret").ToString(), StringComparison.Ordinal);
}
