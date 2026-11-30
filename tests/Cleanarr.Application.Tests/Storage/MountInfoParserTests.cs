using Cleanarr.Application.Storage;

namespace Cleanarr.Application.Tests.Storage;

public sealed class MountInfoParserTests
{
    [Fact]
    public void Parse_ReadsTheDeviceMountPointAndFileSystemType()
    {
        var entries = MountInfoParser.Parse(
            "22 1 8:1 / / rw,relatime shared:1 - ext4 /dev/sda1 rw\n" +
            "36 22 0:31 / /dev/shm rw,nosuid,nodev shared:2 - tmpfs tmpfs rw,size=65536k\n");

        Assert.Equal(
            [
                new MountInfoEntry("/", 8, 1, "ext4"),
                new MountInfoEntry("/dev/shm", 0, 31, "tmpfs"),
            ],
            entries);
    }

    [Theory]
    [InlineData(@"/mnt/media\040disk", "/mnt/media disk")]
    [InlineData(@"/mnt/tab\011name", "/mnt/tab\tname")]
    [InlineData(@"/mnt/line\012break", "/mnt/line\nbreak")]
    [InlineData(@"/mnt/back\134slash", @"/mnt/back\slash")]
    [InlineData(@"/mnt/two\040\040spaces", "/mnt/two  spaces")]
    [InlineData(@"/mnt/not\04octal", @"/mnt/not\04octal")]
    [InlineData(@"/mnt/not\089octal", @"/mnt/not\089octal")]
    [InlineData(@"/mnt/trailing\", @"/mnt/trailing\")]
    public void Parse_DecodesOctalEscapesInTheMountPoint(string encoded, string decoded)
    {
        var entry = Assert.Single(MountInfoParser.Parse($"40 22 8:17 / {encoded} rw - ext4 /dev/sdb1 rw"));

        Assert.Equal(decoded, entry.MountPoint);
    }

    [Theory]
    [InlineData("40 22 8:17 / /data rw - ext4 /dev/sdb1 rw")]
    [InlineData("40 22 8:17 / /data rw shared:5 - ext4 /dev/sdb1 rw")]
    [InlineData("40 22 8:17 / /data rw shared:5 master:3 propagate_from:2 unbindable - ext4 /dev/sdb1 rw")]
    public void Parse_AcceptsAnyNumberOfOptionalFields(string line)
    {
        var entry = Assert.Single(MountInfoParser.Parse(line));

        Assert.Equal(new MountInfoEntry("/data", 8, 17, "ext4"), entry);
    }

    [Fact]
    public void Parse_DoesNotTreatADashInTheFixedFieldsAsTheSeparator()
    {
        // The root field can be "-" on its own; the separator is only searched for after the mount options.
        var entry = Assert.Single(MountInfoParser.Parse("40 22 8:17 - /data rw - ext4 /dev/sdb1 rw"));

        Assert.Equal("/data", entry.MountPoint);
    }

    [Fact]
    public void Parse_AcceptsWindowsLineEndings()
    {
        var entries = MountInfoParser.Parse("22 1 8:1 / / rw - ext4 /dev/sda1 rw\r\n40 22 8:17 / /data rw - ext4 /dev/sdb1 rw\r\n");

        Assert.Equal(["/", "/data"], entries.Select(entry => entry.MountPoint));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("40 22 8:17 / /data rw ext4 /dev/sdb1 rw")]
    [InlineData("40 22 8:17 / /data rw shared:5 -")]
    [InlineData("40 22 8:17 / /data")]
    [InlineData("x 22 8:17 / /data rw - ext4 /dev/sdb1 rw")]
    [InlineData("40 x 8:17 / /data rw - ext4 /dev/sdb1 rw")]
    [InlineData("40 22 8 / /data rw - ext4 /dev/sdb1 rw")]
    [InlineData("40 22 8: / /data rw - ext4 /dev/sdb1 rw")]
    [InlineData("40 22 :17 / /data rw - ext4 /dev/sdb1 rw")]
    [InlineData("40 22 -8:17 / /data rw - ext4 /dev/sdb1 rw")]
    [InlineData("40 22 8:17 / data rw - ext4 /dev/sdb1 rw")]
    public void Parse_IgnoresMalformedLines(string line)
    {
        var entries = MountInfoParser.Parse($"22 1 8:1 / / rw - ext4 /dev/sda1 rw\n{line}\n");

        Assert.Equal("/", Assert.Single(entries).MountPoint);
    }

    [Fact]
    public void FindIdentity_ForStackedMounts_ReturnsTheLastMountListed()
    {
        var entries = MountInfoParser.Parse(
            "22 1 8:1 / / rw - ext4 /dev/sda1 rw\n" +
            "40 22 8:17 / /data rw - ext4 /dev/sdb1 rw\n" +
            "41 40 0:45 / /data rw - tmpfs tmpfs rw\n");

        Assert.Equal("dev:0:45", MountInfoParser.FindIdentity(entries, "/data"));
    }

    [Fact]
    public void FindIdentity_ForBindMountsOfOneFileSystem_ReturnsOneIdentity()
    {
        var entries = MountInfoParser.Parse(
            "22 1 0:50 / / rw - overlay overlay rw\n" +
            "40 22 8:17 /media/movies /movies rw - ext4 /dev/sdb1 rw\n" +
            "41 22 8:17 /media/tv /tv rw - ext4 /dev/sdb1 rw\n");

        Assert.Equal("dev:8:17", MountInfoParser.FindIdentity(entries, "/movies"));
        Assert.Equal(MountInfoParser.FindIdentity(entries, "/movies"), MountInfoParser.FindIdentity(entries, "/tv"));
        Assert.NotEqual(MountInfoParser.FindIdentity(entries, "/"), MountInfoParser.FindIdentity(entries, "/tv"));
    }

    [Theory]
    [InlineData("/data/", "dev:8:17")]
    [InlineData("/data", "dev:8:17")]
    [InlineData("/", "dev:8:1")]
    public void FindIdentity_IgnoresATrailingSeparator(string mountPoint, string identity)
    {
        var entries = MountInfoParser.Parse(
            "22 1 8:1 / / rw - ext4 /dev/sda1 rw\n" +
            "40 22 8:17 / /data rw - ext4 /dev/sdb1 rw\n");

        Assert.Equal(identity, MountInfoParser.FindIdentity(entries, mountPoint));
    }

    [Fact]
    public void FindIdentity_MatchesTheDecodedMountPoint()
    {
        var entries = MountInfoParser.Parse(@"40 22 8:17 / /mnt/media\040disk rw - ext4 /dev/sdb1 rw");

        Assert.Equal("dev:8:17", MountInfoParser.FindIdentity(entries, "/mnt/media disk/"));
    }

    [Theory]
    [InlineData("/dat")]
    [InlineData("/data/media")]
    [InlineData("/other")]
    [InlineData("")]
    [InlineData(" ")]
    public void FindIdentity_WhenNoMountMatchesExactly_ReturnsNull(string mountPoint)
    {
        var entries = MountInfoParser.Parse(
            "22 1 8:1 / / rw - ext4 /dev/sda1 rw\n" +
            "40 22 8:17 / /data rw - ext4 /dev/sdb1 rw\n");

        Assert.Null(MountInfoParser.FindIdentity(entries, mountPoint));
    }
}
