using Cleanarr.Domain.Storage;
using static Cleanarr.Domain.Tests.Storage.StorageLayoutTestData;

namespace Cleanarr.Domain.Tests.Storage;

public sealed class StorageLayoutFingerprintTests
{
    private static StorageLayout Baseline() =>
        Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
            Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
            Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"));

    [Fact]
    public void IsLowercaseHexSha256()
    {
        var fingerprint = Baseline().Fingerprint;

        Assert.NotNull(fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", fingerprint);
    }

    [Fact]
    public void IsStableAcrossInstances() =>
        Assert.Equal(Baseline().Fingerprint, Baseline().Fingerprint);

    [Fact]
    public void IsStableUnderReorderingOfVolumesAndMappings()
    {
        var reordered = Layout([Volume("disk_b", "/media/disk_b"), Volume("disk_a", "/media/disk_a")],
            Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"),
            Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"));

        Assert.Equal(Baseline().Fingerprint, reordered.Fingerprint);
    }

    public static TheoryData<string, StorageLayout> Changes() =>
        new()
        {
            {
                "volume name", Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_c", "/media/disk_b")],
                    Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
                    Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_c"),
                    Mapping(StorageSource.Sonarr, "/remote/tv", "disk_c"))
            },
            {
                "volume path", Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_z")],
                    Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
                    Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
                    Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"))
            },
            {
                "prefix", Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
                    Mapping(StorageSource.Radarr, "/remote/films", "disk_a"),
                    Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
                    Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"))
            },
            {
                "prefix case", Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
                    Mapping(StorageSource.Radarr, "/remote/Movies", "disk_a"),
                    Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
                    Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"))
            },
            {
                "target", Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
                    Mapping(StorageSource.Radarr, "/remote/movies", "disk_b"),
                    Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
                    Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"))
            },
            {
                "source", Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
                    Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
                    Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
                    Mapping(StorageSource.Radarr, "/remote/tv", "disk_b"))
            },
            {
                "removed mapping", Layout([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
                    Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
                    Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"))
            },
            {
                "added volume", Layout([
                        Volume("disk_a", "/media/disk_a"),
                        Volume("disk_b", "/media/disk_b"),
                        Volume("disk_c", "/media/disk_c"),
                    ],
                    Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
                    Mapping(StorageSource.Radarr, "/remote/movies-uhd", "disk_b"),
                    Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"))
            },
        };

    [Theory]
    [MemberData(nameof(Changes))]
    public void ChangesWhenAnyNamePathPrefixOrTargetChanges(string change, StorageLayout changed)
    {
        Assert.False(string.IsNullOrEmpty(change));
        Assert.NotEqual(Baseline().Fingerprint, changed.Fingerprint);
    }

    [Fact]
    public void IgnoresTheMeasurementTimeout() =>
        Assert.Equal(Baseline().Fingerprint,
            new StorageLayout(Baseline().Volumes, Baseline().Mappings, TimeSpan.FromSeconds(42)).Fingerprint);

    [Fact]
    public void IsInsensitiveToSeparatorAndTrailingSeparatorSpellingOfOneWindowsPath()
    {
        var plain = Layout([Volume("pool", @"D:\Media")],
            Mapping(StorageSource.Radarr, @"D:\Media\Movies", "pool"),
            Mapping(StorageSource.Sonarr, @"\\nas.example\media\tv", "pool"));

        var respelt = Layout([Volume("pool", "D:/Media/")],
            Mapping(StorageSource.Radarr, @"d:/media//movies\", "pool"),
            Mapping(StorageSource.Sonarr, @"\\NAS.example/media/tv/", "pool"));

        Assert.Equal(plain.Fingerprint, respelt.Fingerprint);
    }

    [Fact]
    public void NeverContainsPlainPaths()
    {
        var fingerprint = Baseline().Fingerprint!;

        foreach (var text in new[] { "media", "remote", "movies", "disk_a", "/" })
            Assert.DoesNotContain(text, fingerprint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LegacyLayout_HasNoFingerprint()
    {
        Assert.True(StorageLayout.Empty.IsLegacy);
        Assert.Null(StorageLayout.Empty.Fingerprint);
        Assert.False(Baseline().IsLegacy);
    }
}
