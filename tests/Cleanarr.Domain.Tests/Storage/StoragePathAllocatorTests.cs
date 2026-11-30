using Cleanarr.Domain.Storage;
using static Cleanarr.Domain.Tests.Storage.StorageLayoutTestData;

namespace Cleanarr.Domain.Tests.Storage;

public sealed class StoragePathAllocatorTests
{
    private static readonly StorageLayout PosixLayout = Layout(
        [Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
        Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
        Mapping(StorageSource.Radarr, "/remote/movies/uhd", "disk_b"),
        Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"));

    private static StorageAllocation Allocate(
        StorageLayout layout,
        StorageSource source,
        string? folder,
        params string?[] files) =>
        StoragePathAllocator.Allocate(layout, source, folder, files);

    [Fact]
    public void LongestPrefixWins()
    {
        Assert.Equal(StorageVolumeName.Create("disk_a"),
            Allocate(PosixLayout, StorageSource.Radarr, "/remote/movies/Sample Film (2020)").Volume);

        Assert.Equal(StorageVolumeName.Create("disk_b"),
            Allocate(PosixLayout, StorageSource.Radarr, "/remote/movies/uhd/Sample Film (2020)").Volume);
    }

    [Fact]
    public void LongestPrefixWins_ForNestedWindowsMountedFolders()
    {
        var layout = Layout([Volume("pool", @"D:\Media"), Volume("disk_two", @"D:\Media\Disk2")],
            Mapping(StorageSource.Radarr, @"D:\Media\Movies", "pool"),
            Mapping(StorageSource.Radarr, @"D:\Media\Disk2\Movies", "disk_two"));

        Assert.Equal(StorageVolumeName.Create("pool"),
            Allocate(layout, StorageSource.Radarr, @"D:\Media\Movies\Sample Film").Volume);

        Assert.Equal(StorageVolumeName.Create("disk_two"),
            Allocate(layout, StorageSource.Radarr, @"d:/media/disk2/movies/Sample Film").Volume);
    }

    [Fact]
    public void Allocated_HasAVolumeAndNoFindingCode()
    {
        var allocation = Allocate(PosixLayout, StorageSource.Sonarr, "/remote/tv/Sample Show");

        Assert.Equal(StorageAllocationCode.Allocated, allocation.Code);
        Assert.Equal(StorageVolumeName.Create("disk_b"), allocation.Volume);
        Assert.Null(allocation.FindingCode);
    }

    [Fact]
    public void RadarrMappingsDoNotApplyToSonarrItems()
    {
        Assert.Equal(StorageAllocationCode.Unmapped,
            Allocate(PosixLayout, StorageSource.Sonarr, "/remote/movies/Sample Film").Code);

        Assert.Equal(StorageAllocationCode.Unmapped,
            Allocate(PosixLayout, StorageSource.Radarr, "/remote/tv/Sample Show").Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingFolder_GivesPathMissing(string? folder) =>
        AssertNotAllocated(Allocate(PosixLayout, StorageSource.Radarr, folder),
            StorageAllocationCode.PathMissing,
            "storage-path-missing");

    [Theory]
    [InlineData("remote/movies/Sample Film")]
    [InlineData("/remote/movies/../tv/Sample Show")]
    [InlineData("/remote/movies/Sample\0Film")]
    public void InvalidFolder_GivesPathInvalid(string folder) =>
        AssertNotAllocated(Allocate(PosixLayout, StorageSource.Radarr, folder),
            StorageAllocationCode.PathInvalid,
            "storage-path-invalid");

    [Theory]
    [InlineData("/elsewhere/Sample Film")]
    [InlineData("/remote/movies2/Sample Film")]
    [InlineData(@"D:\remote\movies\Sample Film")]
    public void NoMatchingPrefix_GivesUnmapped(string folder) =>
        AssertNotAllocated(Allocate(PosixLayout, StorageSource.Radarr, folder),
            StorageAllocationCode.Unmapped,
            "storage-path-unmapped");

    [Fact]
    public void LegacyLayout_AllocatesNothing() =>
        Assert.Equal(StorageAllocationCode.Unmapped,
            Allocate(StorageLayout.Empty, StorageSource.Radarr, "/remote/movies/Sample Film").Code);

    [Fact]
    public void FileUnderTheFolderOnTheSameVolume_GivesAllocated()
    {
        var allocation = Allocate(PosixLayout,
            StorageSource.Sonarr,
            "/remote/tv/Sample Show",
            "/remote/tv/Sample Show/Season 01/Sample Show - S01E01.mkv",
            "/remote/tv/Sample Show/Season 01/Sample Show - S01E02.mkv");

        Assert.Equal(StorageAllocationCode.Allocated, allocation.Code);
        Assert.Equal(StorageVolumeName.Create("disk_b"), allocation.Volume);
    }

    [Fact]
    public void FileOnAnotherVolume_GivesInconsistent() =>
        AssertNotAllocated(Allocate(PosixLayout,
                StorageSource.Radarr,
                "/remote/movies/Sample Film",
                "/remote/movies/uhd/Sample Film/Sample Film.mkv"),
            StorageAllocationCode.Inconsistent,
            "storage-path-inconsistent");

    [Fact]
    public void RootedRelativePathElsewhere_GivesInconsistent() =>
        // Sonarr reports a rooted relativePath unchanged, outside the series folder and every mapping.
        AssertNotAllocated(Allocate(PosixLayout,
                StorageSource.Sonarr,
                "/remote/tv/Sample Show",
                "/somewhere/else/Sample Show - S01E01.mkv"),
            StorageAllocationCode.Inconsistent,
            "storage-path-inconsistent");

    [Theory]
    [InlineData("")]
    [InlineData("Season 01/Sample Show - S01E01.mkv")]
    [InlineData("/remote/tv/Sample Show/../../movies/x.mkv")]
    public void InvalidFile_GivesInconsistent(string file) =>
        Assert.Equal(StorageAllocationCode.Inconsistent,
            Allocate(PosixLayout, StorageSource.Sonarr, "/remote/tv/Sample Show", file).Code);

    [Fact]
    public void NullFilePath_IsIgnored()
    {
        var allocation = Allocate(PosixLayout, StorageSource.Radarr, "/remote/movies/Sample Film", [null]);

        Assert.Equal(StorageAllocationCode.Allocated, allocation.Code);
        Assert.Equal(StorageVolumeName.Create("disk_a"), allocation.Volume);
    }

    [Fact]
    public void NotAllocated_RefusesTheAllocatedCode() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StorageAllocation.NotAllocated(StorageAllocationCode.Allocated));

    private static void AssertNotAllocated(
        StorageAllocation allocation,
        StorageAllocationCode code,
        string findingCode)
    {
        Assert.Equal(code, allocation.Code);
        Assert.Null(allocation.Volume);
        Assert.Equal(findingCode, allocation.FindingCode);
    }
}
