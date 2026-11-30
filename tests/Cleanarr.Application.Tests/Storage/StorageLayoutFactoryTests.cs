using Cleanarr.Application.Storage;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Application.Tests.Storage;

/// <summary>
///     One test per startup validation rule. Every message must name the key and must not repeat the configured value,
///     so each test plants a distinctive sentinel in the offending value and asserts that it is absent.
/// </summary>
public sealed class StorageLayoutFactoryTests
{
    private const string Sentinel = "sentinel_x7q";

    /// <summary>An absolute directory on the host running the tests; volume paths must be fully qualified there.</summary>
    private static string HostPath(string leaf) =>
        OperatingSystem.IsWindows()
            ? $@"C:\media\{leaf}"
            : $"/media/{leaf}";

    private static StorageLayoutOptions ValidOptions() =>
        new()
        {
            Volumes =
            [
                new("disk_a", HostPath("disk_a")),
                new("disk_b", HostPath("disk_b")),
            ],
            PathMappings =
            [
                new(0, "Radarr", "/remote/movies", "disk_a"),
                new(1, "Radarr", "/remote/movies-uhd", "disk_b"),
                new(2, "Sonarr", "/remote/tv", "disk_b"),
            ],
        };

    private static void AssertRefused(StorageLayoutOptions options, string expectedMessage, string? absentValue = null)
    {
        var error = Assert.Throws<InvalidOperationException>(() => StorageLayoutFactory.Create(options));

        Assert.Equal($"Cleanarr will not start: {expectedMessage}", error.Message);

        if (absentValue is not null)
            Assert.DoesNotContain(absentValue, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidVolumeOptions_BuildAVolumeLayout()
    {
        var layout = StorageLayoutFactory.Create(ValidOptions());

        Assert.False(layout.IsLegacy);
        Assert.Equal(["disk_a", "disk_b"], layout.Volumes.Select(volume => volume.Name.Value));
        Assert.Equal(3, layout.Mappings.Count);
        Assert.Equal(StorageLayout.DefaultMeasurementTimeout, layout.MeasurementTimeout);
        Assert.NotNull(layout.Fingerprint);
    }

    [Fact]
    public void EmptyOptions_GiveLegacy()
    {
        var layout = StorageLayoutFactory.Create(new StorageLayoutOptions());

        Assert.True(layout.IsLegacy);
        Assert.Empty(layout.Volumes);
        Assert.Empty(layout.Mappings);
        Assert.Null(layout.Fingerprint);
    }

    [Fact]
    public void LegacyOptions_GiveLegacy()
    {
        var layout = StorageLayoutFactory.Create(new StorageLayoutOptions
        {
            Path = HostPath("movies"),
            TvPath = HostPath("tv"),
        });

        Assert.True(layout.IsLegacy);
    }

    [Fact]
    public void LegacyMode_IgnoresTheMeasurementTimeout()
    {
        var layout = StorageLayoutFactory.Create(new StorageLayoutOptions
        {
            Path = HostPath("movies"),
            MeasurementTimeout = "not a duration",
        });

        Assert.True(layout.IsLegacy);
    }

    [Fact]
    public void AVolumePathThatDoesNotExist_DoesNotStopStartup()
    {
        // Nothing is measured or checked on disk; a missing or unmounted volume is a runtime condition of that volume.
        var layout = StorageLayoutFactory.Create(ValidOptions() with
        {
            Volumes = [new("disk_a", HostPath($"{Guid.NewGuid():N}-not-mounted"))],
            PathMappings = [new(0, "Radarr", "/remote/movies", "disk_a")],
        });

        Assert.False(layout.IsLegacy);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LegacyKeysCombinedWithVolumes_AreRefused(bool path, bool tvPath) =>
        AssertRefused(ValidOptions() with
            {
                Path = path ? HostPath(Sentinel) : null,
                TvPath = tvPath ? HostPath(Sentinel) : " ",
            },
            "Storage:Path and Storage:TvPath cannot be combined with Storage:Volumes. Remove the legacy keys.",
            Sentinel);

    [Fact]
    public void BlankLegacyKeysWithVolumes_AreAccepted() =>
        // The shape appsettings.json ships with: both legacy keys present and blank.
        Assert.False(StorageLayoutFactory.Create(ValidOptions() with { Path = "", TvPath = " " }).IsLegacy);

    [Theory]
    [InlineData("sentinel")]
    [InlineData("00:00:00")]
    [InlineData("-00:00:05")]
    [InlineData("00:05:00.0010000")]
    [InlineData("01:00:00")]
    public void MeasurementTimeoutOutsideTheRange_IsRefused(string timeout) =>
        AssertRefused(ValidOptions() with { MeasurementTimeout = timeout },
            "Storage:MeasurementTimeout must be a positive duration of at most 5 minutes.",
            timeout);

    [Theory]
    [InlineData("00:00:01", 1)]
    [InlineData("00:05:00", 300)]
    [InlineData("", 10)]
    [InlineData(null, 10)]
    public void MeasurementTimeoutInTheRange_IsUsed(string? timeout, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds),
            StorageLayoutFactory.Create(ValidOptions() with { MeasurementTimeout = timeout }).MeasurementTimeout);

    [Theory]
    [InlineData("Disk-A")]
    [InlineData("Disk_a")]
    [InlineData("disk-a")]
    [InlineData("1disk")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    public void InvalidVolumeName_IsRefusedByKey(string name) =>
        AssertRefused(ValidOptions() with
            {
                Volumes = [new(name, HostPath(Sentinel))],
                PathMappings = [],
            },
            $"Storage:Volumes:{name} has an invalid name.",
            Sentinel);

    [Fact]
    public void MoreThanSixteenVolumes_AreRefused()
    {
        var volumes = Enumerable
            .Range(0, 17)
            .Select(i => new StorageVolumeOptions($"disk_{i}", HostPath($"{Sentinel}{i}")))
            .ToList();

        AssertRefused(ValidOptions() with { Volumes = volumes, PathMappings = [] },
            "Storage:Volumes has more than 16 entries.",
            Sentinel);
    }

    [Fact]
    public void SixteenVolumes_AreAccepted()
    {
        var volumes = Enumerable
            .Range(0, 16)
            .Select(i => new StorageVolumeOptions($"disk_{i}", HostPath($"disk_{i}")))
            .ToList();

        Assert.Equal(16, StorageLayoutFactory.Create(new StorageLayoutOptions { Volumes = volumes }).Volumes.Count);
    }

    public static TheoryData<string?> InvalidVolumePaths()
    {
        var data = new TheoryData<string?>
        {
            null,
            "",
            "   ",
            $"{Sentinel}/relative",
            HostPath($"{Sentinel}/../other"),
            HostPath($"{Sentinel}/./other"),
            HostPath($"{Sentinel}\0"),
            HostPath($"{Sentinel}\t"),
        };

        // A path fully qualified only on the other kind of host.
        data.Add(OperatingSystem.IsWindows()
            ? $"/media/{Sentinel}"
            : $@"C:\media\{Sentinel}");

        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidVolumePaths))]
    public void VolumePathThatIsNotAnAbsoluteDirectory_IsRefused(string? path) =>
        AssertRefused(ValidOptions() with
            {
                Volumes = [new("disk_a", path)],
                PathMappings = [],
            },
            "Storage:Volumes:disk_a:Path must be an absolute directory path.",
            Sentinel);

    [Fact]
    public void TwoVolumesWithTheSameNormalizedPath_AreRefused()
    {
        var respelt = OperatingSystem.IsWindows()
            ? $@"c:/MEDIA/{Sentinel}/"
            : $"/media//{Sentinel}/";

        AssertRefused(ValidOptions() with
            {
                Volumes = [new("disk_a", HostPath(Sentinel)), new("disk_b", respelt)],
                PathMappings = [],
            },
            "Storage:Volumes:disk_b:Path duplicates another volume.",
            Sentinel);
    }

    [WindowsFact]
    public void ForwardSlashUncSpelling_DuplicatesTheBackslashSpelling() =>
        // On Windows, //server/share is the UNC path \\server\share, not a POSIX path.
        AssertRefused(new StorageLayoutOptions
            {
                Volumes =
                [
                    new("disk_a", $@"\\nas.example\{Sentinel}"),
                    new("disk_b", $"//nas.example/{Sentinel}/"),
                ],
            },
            "Storage:Volumes:disk_b:Path duplicates another volume.",
            Sentinel);

    [WindowsFact]
    public void EquivalentUncSpellings_HaveOneFingerprint()
    {
        var backslash = StorageLayoutFactory.Create(new StorageLayoutOptions
        {
            Volumes = [new("nas", @"\\nas.example\media")],
        });

        var forwardSlash = StorageLayoutFactory.Create(new StorageLayoutOptions
        {
            Volumes = [new("nas", "//nas.example/media")],
        });

        Assert.Equal(backslash.Fingerprint, forwardSlash.Fingerprint);
    }

    [WindowsTheory]
    [InlineData(@"//nas.example/media\..\sentinel_x7q")]
    [InlineData(@"//nas.example/media\.\sentinel_x7q")]
    [InlineData(@"C:/media\..\sentinel_x7q")]
    public void MixedSeparatorDotSegments_AreRefused(string path) =>
        AssertRefused(new StorageLayoutOptions { Volumes = [new("disk_a", path)] },
            "Storage:Volumes:disk_a:Path must be an absolute directory path.",
            Sentinel);

    [Fact]
    public void NestedVolumePaths_AreAccepted() =>
        // A mounted folder inside another volume, such as D:\Media\Disk2 inside D:\Media.
        Assert.Equal(2,
            StorageLayoutFactory
                .Create(new StorageLayoutOptions
                {
                    Volumes = [new("pool", HostPath("pool")), new("disk_two", HostPath("pool/disk2"))],
                })
                .Volumes
                .Count);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Lidarr")]
    [InlineData("sentinel_x7q")]
    [InlineData(" Radarr")]
    public void MappingSourceNotRadarrOrSonarr_IsRefused(string? source) =>
        AssertRefused(ValidOptions() with { PathMappings = [new(2, source, $"/remote/{Sentinel}", "disk_a")] },
            "Storage:PathMappings:2:Source must be Radarr or Sonarr.",
            Sentinel);

    [Theory]
    [InlineData("radarr", StorageSource.Radarr)]
    [InlineData("RADARR", StorageSource.Radarr)]
    [InlineData("sonarr", StorageSource.Sonarr)]
    public void MappingSource_IsCaseInsensitive(string source, StorageSource expected) =>
        Assert.Equal(expected,
            StorageLayoutFactory
                .Create(ValidOptions() with { PathMappings = [new(0, source, "/remote/media", "disk_a")] })
                .Mappings
                .Single()
                .Source);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sentinel_x7q/relative")]
    [InlineData("/remote/sentinel_x7q/../tv")]
    [InlineData("/remote/./sentinel_x7q")]
    [InlineData("/remote/sentinel_x7q\0")]
    [InlineData("/remote/sentinel_x7q\n")]
    [InlineData(@"D:sentinel_x7q")]
    public void MappingRemotePathThatIsNotAbsolute_IsRefused(string? remotePath) =>
        AssertRefused(ValidOptions() with { PathMappings = [new(2, "Radarr", remotePath, "disk_a")] },
            "Storage:PathMappings:2:RemotePath must be an absolute path.",
            Sentinel);

    [Fact]
    public void MappingRemotePath_MayUseTheOtherHostsStyle()
    {
        // A remote path is in Radarr's own filesystem view, which need not match the host Cleanarr runs on.
        var layout = StorageLayoutFactory.Create(ValidOptions() with
        {
            PathMappings =
            [
                new(0, "Radarr", @"D:\Media\Movies", "disk_a"),
                new(1, "Sonarr", @"\\nas.example\media\tv", "disk_b"),
                new(2, "Radarr", "/", "disk_b"),
            ],
        });

        Assert.Equal(3, layout.Mappings.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("disk_z")]
    [InlineData("Disk_A")]
    [InlineData("sentinel-x7q")]
    public void MappingVolumeNamingNoConfiguredVolume_IsRefused(string? volume) =>
        AssertRefused(ValidOptions() with { PathMappings = [new(2, "Radarr", $"/remote/{Sentinel}", volume)] },
            "Storage:PathMappings:2:Volume names no configured volume.",
            "x7q");

    [Fact]
    public void MappingsWithNoVolumes_AreRefused() =>
        // Not legacy: a mapping cannot name a volume when none is configured.
        AssertRefused(new StorageLayoutOptions
            {
                Path = HostPath("movies"),
                PathMappings = [new(0, "Radarr", $"/remote/{Sentinel}", "disk_a")],
            },
            "Storage:PathMappings:0:Volume names no configured volume.",
            Sentinel);

    [Theory]
    [InlineData("/remote/sentinel_x7q", "/remote/sentinel_x7q")]
    [InlineData("/remote/sentinel_x7q", "/remote//sentinel_x7q/")]
    [InlineData(@"D:\sentinel_x7q", "d:/SENTINEL_X7Q/")]
    public void SameSourceAndNormalizedRemotePathTwice_IsRefused(string first, string second) =>
        AssertRefused(ValidOptions() with
            {
                PathMappings =
                [
                    new(1, "Radarr", first, "disk_a"),
                    new(2, "Sonarr", first, "disk_a"),
                    new(3, "radarr", second, "disk_b"),
                ],
            },
            "Storage:PathMappings:3 duplicates mapping 1.",
            Sentinel);

    [Fact]
    public void SparseIndexes_AreReportedByTheirConfigurationKey() =>
        AssertRefused(ValidOptions() with
            {
                PathMappings =
                [
                    new(7, "Radarr", "/remote/movies", "disk_a"),
                    new(12, "Radarr", "/remote/tv", "disk_z"),
                ],
            },
            "Storage:PathMappings:12:Volume names no configured volume.");

    [Fact]
    public void MoreThanSixtyFourMappings_AreRefused()
    {
        var mappings = Enumerable
            .Range(0, 65)
            .Select(i => new StoragePathMappingOptions(i, "Radarr", $"/remote/{Sentinel}/{i}", "disk_a"))
            .ToList();

        AssertRefused(ValidOptions() with { PathMappings = mappings },
            "Storage:PathMappings has more than 64 entries.",
            Sentinel);
    }

    [Fact]
    public void SixtyFourMappings_AreAccepted()
    {
        var mappings = Enumerable
            .Range(0, 64)
            .Select(i => new StoragePathMappingOptions(i, "Radarr", $"/remote/movies/{i}", "disk_a"))
            .ToList();

        Assert.Equal(64, StorageLayoutFactory.Create(ValidOptions() with { PathMappings = mappings }).Mappings.Count);
    }

    [Fact]
    public void StartupWarnings_NameAnUnmappedVolumeAndALibraryWithNoMapping()
    {
        var options = ValidOptions() with
        {
            Volumes = [new("disk_a", HostPath(Sentinel)), new("disk_c", HostPath("disk_c"))],
            PathMappings = [new(0, "Radarr", $"/remote/{Sentinel}", "disk_a")],
        };

        var warnings = StorageLayoutFactory.GetStartupWarnings(options, StorageLayoutFactory.Create(options));

        Assert.Equal([
                "Storage:Volumes:disk_c has no path mapping, so no item is counted on it.",
                "Storage:PathMappings has no Sonarr mapping, so TV storage recommendations are withheld.",
            ],
            warnings);

        Assert.All(warnings, warning => Assert.DoesNotContain(Sentinel, warning, StringComparison.Ordinal));
    }

    [Fact]
    public void StartupWarnings_AreEmptyForACompleteVolumeLayout()
    {
        var options = ValidOptions();

        Assert.Empty(StorageLayoutFactory.GetStartupWarnings(options, StorageLayoutFactory.Create(options)));
    }

    [Fact]
    public void StartupWarnings_InLegacyModeListOnlyUnrecognisedKeys()
    {
        var options = new StorageLayoutOptions { UnrecognisedKeys = ["Storage:PathMapping"] };

        Assert.Equal(["Storage:PathMapping is not a recognised storage setting and is ignored."],
            StorageLayoutFactory.GetStartupWarnings(options, StorageLayoutFactory.Create(options)));
    }

    private sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
                Skip = "Windows path rules.";
        }
    }

    private sealed class WindowsTheoryAttribute : TheoryAttribute
    {
        public WindowsTheoryAttribute()
        {
            if (!OperatingSystem.IsWindows())
                Skip = "Windows path rules.";
        }
    }
}
