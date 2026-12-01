using Cleanarr.Domain.Storage;

namespace Cleanarr.Domain.Tests.Storage;

public sealed class StorageVolumeMeasurementSetTests
{
    private static readonly DateTimeOffset MeasuredAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static StorageVolumeName Name(string value) =>
        StorageVolumeName.Create(value);

    private static StorageVolumeMeasurementEntry Available(
        string name,
        string? identity,
        long free = 100,
        long total = 1_000,
        DateTimeOffset? asOf = null) =>
        new()
        {
            Name = Name(name),
            Status = StorageVolumeStatus.Available,
            FreeBytes = free,
            TotalBytes = total,
            AsOfUtc = asOf ?? MeasuredAt,
            Identity = identity,
        };

    private static StorageVolumeMeasurementEntry Withheld(
        string name,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category,
        string? identity = null) =>
        new()
        {
            Name = Name(name),
            Status = status,
            FailureCategory = category,
            Identity = identity,
        };

    // --- Grouping ---------------------------------------------------------------------------

    [Fact]
    public void AvailableVolumesWithEqualIdentity_MergeIntoOneGroup_UsingFirstMemberFigures()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_b", "dev:8:1", 100, 1_000, MeasuredAt),
            Available("disk_a", "dev:8:1", 100, 1_000, MeasuredAt),
        ]);

        var group = Assert.Single(set.Groups);
        Assert.Equal("disk_a + disk_b", group.Name);
        Assert.Equal([Name("disk_a"), Name("disk_b")], group.Members);
        Assert.Equal(100, group.FreeBytes);
        Assert.Equal(1_000, group.TotalBytes);
        Assert.Equal(MeasuredAt, group.AsOfUtc);
        Assert.False(group.IdenticalFiguresWarning);
    }

    [Fact]
    public void MergedGroup_WhenMemberFiguresDiffer_UsesFirstMemberByName()
    {
        // Measurements taken moments apart can differ slightly; the group takes disk_a's figures (section 6.5).
        var laterAsOf = MeasuredAt.AddSeconds(1);

        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_b", "dev:8:1", 150, 2_000, laterAsOf),
            Available("disk_a", "dev:8:1", 100, 1_000, MeasuredAt),
        ]);

        var group = Assert.Single(set.Groups);
        Assert.Equal("disk_a + disk_b", group.Name);
        Assert.Equal(100, group.FreeBytes);
        Assert.Equal(1_000, group.TotalBytes);
        Assert.Equal(MeasuredAt, group.AsOfUtc);
    }

    [Fact]
    public void AvailableVolumesWithDifferentIdentities_FormSeparateGroups()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100),
            Available("disk_b", "dev:8:2", 200),
        ]);

        Assert.Collection(set.Groups,
            group =>
            {
                Assert.Equal("disk_a", group.Name);
                Assert.Equal([Name("disk_a")], group.Members);
                Assert.Equal(100, group.FreeBytes);
            },
            group =>
            {
                Assert.Equal("disk_b", group.Name);
                Assert.Equal([Name("disk_b")], group.Members);
                Assert.Equal(200, group.FreeBytes);
            });
    }

    [Theory]
    [InlineData(StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady)]
    [InlineData(StorageVolumeStatus.Stale, StorageVolumeFailureCategory.Stale)]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed)]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut)]
    [InlineData(StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid)]
    [InlineData(StorageVolumeStatus.IdentityUnknown, StorageVolumeFailureCategory.IdentityUnknown)]
    public void NonAvailableVolumes_FormNoGroup_EvenWithASharedIdentity(
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category)
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Withheld("disk_a", status, category, "dev:8:1"),
            Available("disk_b", "dev:8:1"),
        ]);

        var group = Assert.Single(set.Groups);
        Assert.Equal("disk_b", group.Name);
        Assert.Equal([Name("disk_b")], group.Members);
        Assert.Equal(2, set.Volumes.Count);
    }

    [Fact]
    public void OnlyNonAvailableVolumes_FormNoGroups()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Withheld("disk_a", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
            Withheld("disk_b", StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady),
        ]);

        Assert.Empty(set.Groups);
        Assert.Equal(2, set.Volumes.Count);
    }

    [Fact]
    public void NullIdentity_NeverMerges()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", null),
            Available("disk_b", null),
            Available("disk_c", "dev:8:1"),
        ]);

        Assert.Equal(["disk_a", "disk_b", "disk_c"], set.Groups.Select(group => group.Name));
        Assert.All(set.Groups, group => Assert.Single(group.Members));
    }

    [Fact]
    public void SingleAvailableVolumeWithNullIdentity_FormsItsOwnGroup()
    {
        var set = new StorageVolumeMeasurementSet([Available("disk_a", null)]);

        var group = Assert.Single(set.Groups);
        Assert.Equal("disk_a", group.Name);
    }

    [Fact]
    public void IdentityComparison_IsOrdinal()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "win-guid:ABC"),
            Available("disk_b", "win-guid:abc"),
        ]);

        Assert.Equal(["disk_a", "disk_b"], set.Groups.Select(group => group.Name));
    }

    // --- Ordering ---------------------------------------------------------------------------

    [Fact]
    public void VolumesAndGroups_AreOrderedByNameOrdinally()
    {
        // "disk_a + disk_c" sorts before "disk_a_b" ordinally, because a space sorts before an underscore.
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_d", "dev:8:4", 400),
            Available("disk_c", "dev:8:1", 100),
            Available("disk_a_b", "dev:8:2", 200),
            Withheld("disk_0", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
            Available("disk_a", "dev:8:1", 100),
        ]);

        Assert.Equal(["disk_0", "disk_a", "disk_a_b", "disk_c", "disk_d"],
            set.Volumes.Select(volume => volume.Name.Value));

        Assert.Equal(["disk_a + disk_c", "disk_a_b", "disk_d"], set.Groups.Select(group => group.Name));
    }

    [Fact]
    public void Find_ReturnsTheNamedVolume_OrNull()
    {
        var set = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1")]);

        Assert.Equal(Name("disk_a"), set.Find(Name("disk_a"))?.Name);
        Assert.Null(set.Find(Name("disk_b")));
    }

    // --- Identical figures warning ----------------------------------------------------------

    [Fact]
    public void EqualFreeAndTotalAcrossTwoGroups_SetsWarningOnBoth()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100, 1_000),
            Available("disk_b", "dev:8:2", 100, 1_000),
            Available("disk_c", "dev:8:3", 300, 1_000),
        ]);

        Assert.Collection(set.Groups,
            group => Assert.True(group.IdenticalFiguresWarning),
            group => Assert.True(group.IdenticalFiguresWarning),
            group => Assert.False(group.IdenticalFiguresWarning));
    }

    [Theory]
    [InlineData(100, 1_000, 101, 1_000)]
    [InlineData(100, 1_000, 100, 1_001)]
    public void UnequalFiguresAcrossGroups_DoNotSetWarning(long freeA, long totalA, long freeB, long totalB)
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", freeA, totalA),
            Available("disk_b", "dev:8:2", freeB, totalB),
        ]);

        Assert.All(set.Groups, group => Assert.False(group.IdenticalFiguresWarning));
    }

    [Fact]
    public void MembersOfOneGroup_WithEqualFigures_DoNotSetWarning()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100, 1_000),
            Available("disk_b", "dev:8:1", 100, 1_000),
        ]);

        Assert.False(Assert.Single(set.Groups).IdenticalFiguresWarning);
    }

    [Fact]
    public void WithheldVolumeWithEqualFigures_DoesNotSetWarning()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100, 1_000),
            Withheld("disk_b", StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid) with
            {
                FreeBytes = 100,
                TotalBytes = 1_000,
                AsOfUtc = MeasuredAt,
            },
        ]);

        Assert.False(Assert.Single(set.Groups).IdenticalFiguresWarning);
    }

    // --- Validation -------------------------------------------------------------------------

    [Fact]
    public void Constructor_RejectsNullVolumes()
    {
        Assert.Throws<ArgumentNullException>(() => new StorageVolumeMeasurementSet(null!));
    }

    [Fact]
    public void Constructor_RejectsANullEntry()
    {
        Assert.Throws<ArgumentException>(() => new StorageVolumeMeasurementSet([Available("disk_a", "x"), null!]));
    }

    [Fact]
    public void Constructor_RejectsDuplicateNames()
    {
        var exception = Assert.Throws<ArgumentException>(() => new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1"),
            Withheld("disk_a", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
        ]));

        Assert.Equal("volumes", exception.ParamName);
    }

    [Fact]
    public void Constructor_RejectsACategoryOnAnAvailableEntry()
    {
        Assert.Throws<ArgumentException>(() => new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1") with
            {
                FailureCategory = StorageVolumeFailureCategory.MeasurementFailed,
            },
        ]));
    }

    [Theory]
    [InlineData(StorageVolumeStatus.Unavailable)]
    [InlineData(StorageVolumeStatus.Stale)]
    [InlineData(StorageVolumeStatus.Failed)]
    [InlineData(StorageVolumeStatus.Invalid)]
    [InlineData(StorageVolumeStatus.IdentityUnknown)]
    public void Constructor_RejectsAMissingCategoryOnAWithheldEntry(StorageVolumeStatus status)
    {
        Assert.Throws<ArgumentException>(() => new StorageVolumeMeasurementSet(
        [
            new StorageVolumeMeasurementEntry
            {
                Name = Name("disk_a"),
                Status = status,
            },
        ]));
    }

    [Fact]
    public void Constructor_RejectsAnAvailableEntryWithFreeAboveTotal()
    {
        Assert.Throws<ArgumentException>(() =>
            new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 1_001, 1_000)]));
    }

    [Theory]
    [InlineData(-1, 1_000)]
    [InlineData(0, -1)]
    [InlineData(-2, -1)]
    public void Constructor_RejectsAnAvailableEntryWithNegativeFigures(long free, long total)
    {
        Assert.Throws<ArgumentException>(() =>
            new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", free, total)]));
    }

    [Fact]
    public void Constructor_RejectsAnAvailableEntryWithMissingFigures()
    {
        Assert.Throws<ArgumentException>(() => new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1") with
            {
                FreeBytes = null,
            },
        ]));

        Assert.Throws<ArgumentException>(() => new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1") with
            {
                TotalBytes = null,
            },
        ]));
    }

    [Fact]
    public void Constructor_RejectsAnAvailableEntryWithMissingAsOf()
    {
        Assert.Throws<ArgumentException>(() => new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1") with
            {
                AsOfUtc = null,
            },
        ]));
    }

    [Fact]
    public void Constructor_AcceptsAWithheldEntryWithoutFiguresOrWithFreeAboveTotal()
    {
        var set = new StorageVolumeMeasurementSet(
        [
            Withheld("disk_a", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
            Withheld("disk_b", StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid) with
            {
                FreeBytes = 2_000,
                TotalBytes = 1_000,
            },
        ]);

        Assert.Equal(2, set.Volumes.Count);
        Assert.Empty(set.Groups);
    }

    [Fact]
    public void Constructor_AcceptsZeroFigures()
    {
        var set = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 0, 0)]);

        var group = Assert.Single(set.Groups);
        Assert.Equal(0, group.FreeBytes);
        Assert.Equal(0, group.TotalBytes);
    }
}
