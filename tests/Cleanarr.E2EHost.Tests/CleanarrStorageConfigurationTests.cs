using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Storage;
using Cleanarr.Services;
using Cleanarr.Storage;
using Microsoft.Extensions.Configuration;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The storage section read and registered the way <c>Program.cs</c> does it: <c>AddCleanarrStorage</c> first, then
///     <c>AddCleanarrApplication</c> with its legacy fallback. No host is started and nothing is measured, so no live
///     configuration or disk is touched.
/// </summary>
public sealed class CleanarrStorageConfigurationTests
{
    private const string Sentinel = "sentinel_x7q";

    private static string HostPath(string leaf) =>
        OperatingSystem.IsWindows()
            ? $@"C:\media\{leaf}"
            : $"/media/{leaf}";

    private static Dictionary<string, string?> VolumeConfiguration() =>
        new()
        {
            ["Storage:Volumes:disk_a:Path"] = HostPath("disk_a"),
            ["Storage:Volumes:disk_b:Path"] = HostPath("disk_b"),
            ["Storage:PathMappings:0:Source"] = "Radarr",
            ["Storage:PathMappings:0:RemotePath"] = "/remote/movies",
            ["Storage:PathMappings:0:Volume"] = "disk_a",
            ["Storage:PathMappings:1:Source"] = "Sonarr",
            ["Storage:PathMappings:1:RemotePath"] = "/remote/tv",
            ["Storage:PathMappings:1:Volume"] = "disk_b",
        };

    [Fact]
    public void LegacyPaths_RegisterTheSingleProvidersExactlyAsBefore()
    {
        using var provider = Build(new()
        {
            ["Storage:Path"] = HostPath("movies"),
            ["Storage:TvPath"] = HostPath("tv"),
        }, out var warnings);

        Assert.Empty(warnings);
        Assert.True(provider.GetRequiredService<StorageLayout>().IsLegacy);
        Assert.IsType<HostStorageVolumeSource>(provider.GetRequiredService<IStorageVolumeSource>());
        Assert.IsType<FileSystemStorageMeasurementProvider>(provider.GetRequiredService<IStorageMeasurementProvider>());
        Assert.IsType<FileSystemTvStorageMeasurementProvider>(
            provider.GetRequiredService<ITvStorageMeasurementProvider>());

        // Nothing calls the volume service in legacy mode; its fallback fails closed if anything ever did.
        Assert.IsType<UnconfiguredStorageVolumeMeasurementService>(
            provider.GetRequiredService<IStorageVolumeMeasurementService>());
    }

    [Fact]
    public void BlankLegacyPaths_FallBackToTheNullProviders()
    {
        // The shape appsettings.json ships with.
        using var provider = Build(new()
        {
            ["Storage:Path"] = "",
            ["Storage:TvPath"] = "",
        }, out var warnings);

        Assert.Empty(warnings);
        Assert.True(provider.GetRequiredService<StorageLayout>().IsLegacy);
        Assert.IsType<NullStorageMeasurementProvider>(provider.GetRequiredService<IStorageMeasurementProvider>());
        Assert.IsType<NullTvStorageMeasurementProvider>(provider.GetRequiredService<ITvStorageMeasurementProvider>());
    }

    [Fact]
    public void NoStorageSection_IsLegacy()
    {
        using var provider = Build([], out var warnings);

        Assert.Empty(warnings);
        Assert.True(provider.GetRequiredService<StorageLayout>().IsLegacy);
        Assert.IsType<NullStorageMeasurementProvider>(provider.GetRequiredService<IStorageMeasurementProvider>());
    }

    [Fact]
    public void ApplicationFallback_IsALegacyLayout()
    {
        // A host that never calls AddCleanarrStorage, such as the E2E host, stays in legacy mode.
        var services = new ServiceCollection();
        services.AddCleanarrApplication();
        using var provider = services.BuildServiceProvider(true);

        Assert.Same(StorageLayout.Empty, provider.GetRequiredService<StorageLayout>());
    }

    [Fact]
    public void VolumeMode_RegistersTheLayoutAndNoMeasurementProvider()
    {
        using var provider = Build(VolumeConfiguration(), out var warnings);

        var layout = provider.GetRequiredService<StorageLayout>();

        Assert.Empty(warnings);
        Assert.False(layout.IsLegacy);
        Assert.Equal(["disk_a", "disk_b"], layout.Volumes.Select(volume => volume.Name.Value));
        Assert.Equal(2, layout.Mappings.Count);

        // Volume mode measures through the volume service, never a single-path provider.
        Assert.IsType<NullStorageMeasurementProvider>(provider.GetRequiredService<IStorageMeasurementProvider>());
        Assert.IsType<NullTvStorageMeasurementProvider>(provider.GetRequiredService<ITvStorageMeasurementProvider>());
        Assert.IsType<StorageVolumeMeasurementService>(provider.GetRequiredService<IStorageVolumeMeasurementService>());
    }

    [Fact]
    public void VolumeMode_AcceptsBlankLegacyKeys()
    {
        var values = VolumeConfiguration();
        values["Storage:Path"] = "";
        values["Storage:TvPath"] = "";

        using var provider = Build(values, out _);

        Assert.False(provider.GetRequiredService<StorageLayout>().IsLegacy);
    }

    [Fact]
    public void AnUnmountedVolumePath_DoesNotStopStartup()
    {
        var values = VolumeConfiguration();
        values["Storage:Volumes:disk_a:Path"] = HostPath($"{Guid.NewGuid():N}-not-mounted");

        using var provider = Build(values, out _);

        Assert.False(provider.GetRequiredService<StorageLayout>().IsLegacy);
    }

    [Theory]
    [InlineData("Storage:Path")]
    [InlineData("Storage:TvPath")]
    public void CombinedLegacyAndVolumeKeys_StopStartup(string legacyKey)
    {
        var values = VolumeConfiguration();
        values[legacyKey] = HostPath(Sentinel);

        var error = AssertStops(values);

        Assert.Equal("Cleanarr will not start: Storage:Path and Storage:TvPath cannot be combined with " +
                     "Storage:Volumes. Remove the legacy keys.",
            error.Message);
    }

    [Theory]
    [InlineData("Storage:PathMapping:0:Source", "Storage:PathMapping")]
    [InlineData("Storage:Volume:disk_c:Path", "Storage:Volume")]
    [InlineData("Storage:Volumes:disk_a:Paht", "Storage:Volumes:disk_a:Paht")]
    [InlineData("Storage:PathMappings:0:Target", "Storage:PathMappings:0:Target")]
    [InlineData("Storage:PathMappings:first:Source", "Storage:PathMappings:first")]
    [InlineData("Storage:PathMappings:01:Source", "Storage:PathMappings:01")]
    [InlineData("Storage:Path:Extra", "Storage:Path:Extra")]
    [InlineData("Storage:Volumes:disk_a:Path:Extra", "Storage:Volumes:disk_a:Path:Extra")]
    public void UnknownKeys_StopStartupInVolumeMode(string key, string reportedKey)
    {
        var values = VolumeConfiguration();
        values[key] = Sentinel;

        var error = AssertStops(values);

        Assert.Equal($"Cleanarr will not start: {reportedKey} is not a recognised storage setting.", error.Message);
    }

    [Fact]
    public void UnknownKeys_AreOnlyWarnedAboutInLegacyMode()
    {
        using var provider = Build(new()
        {
            ["Storage:Path"] = HostPath("movies"),
            ["Storage:PathMapping:0:Source"] = Sentinel,
            ["Storage:Retention"] = Sentinel,
        }, out var warnings);

        Assert.True(provider.GetRequiredService<StorageLayout>().IsLegacy);
        Assert.IsType<FileSystemStorageMeasurementProvider>(provider.GetRequiredService<IStorageMeasurementProvider>());
        Assert.Equal([
                "Storage:PathMapping is not a recognised storage setting and is ignored.",
                "Storage:Retention is not a recognised storage setting and is ignored.",
            ],
            warnings.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void KeysAreCaseInsensitive()
    {
        using var provider = Build(new()
        {
            ["storage:volumes:disk_a:path"] = HostPath("disk_a"),
            ["STORAGE:PATHMAPPINGS:0:SOURCE"] = "radarr",
            ["Storage:PathMappings:0:remotepath"] = "/remote/movies",
            ["Storage:PathMappings:0:VOLUME"] = "disk_a",
            ["Storage:measurementtimeout"] = "00:00:30",
        }, out _);

        var layout = provider.GetRequiredService<StorageLayout>();

        Assert.False(layout.IsLegacy);
        Assert.Single(layout.Mappings);
        Assert.Equal(TimeSpan.FromSeconds(30), layout.MeasurementTimeout);
    }

    [Theory]
    [InlineData("Storage:Volumes")]
    [InlineData("Storage:PathMappings")]
    [InlineData("Storage:PathMappings:0")]
    public void AListOrEntryWrittenAsOneValue_StopsStartup(string key)
    {
        var values = VolumeConfiguration();
        values[key] = Sentinel;

        var error = AssertStops(values);

        Assert.Equal($"Cleanarr will not start: {key} must be a section of settings, not a single value.",
            error.Message);
    }

    [Fact]
    public void AVolumesListWrittenAsOneValue_StopsStartupInLegacyModeToo()
    {
        var error = AssertStops(new()
        {
            ["Storage:Volumes"] = Sentinel,
        });

        Assert.DoesNotContain(Sentinel, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidationErrors_NameTheKeyAndNotTheValue()
    {
        var values = VolumeConfiguration();
        values["Storage:Volumes:disk_b:Path"] = $"{Sentinel}/relative";

        var error = AssertStops(values);

        Assert.Equal("Cleanarr will not start: Storage:Volumes:disk_b:Path must be an absolute directory path.",
            error.Message);
    }

    [Fact]
    public void Read_MapsEnvironmentVariableShapedKeys()
    {
        // Environment variables use "__" for ":". A unique prefix keeps this test apart from the real environment.
        var prefix = $"CLEANARR_TEST_{Guid.NewGuid():N}_";

        var variables = new Dictionary<string, string>
        {
            [$"{prefix}Storage__Volumes__disk_a__Path"] = HostPath("disk_a"),
            [$"{prefix}Storage__PathMappings__0__Source"] = "Radarr",
            [$"{prefix}Storage__PathMappings__0__RemotePath"] = "/remote/movies",
            [$"{prefix}Storage__PathMappings__0__Volume"] = "disk_a",
            [$"{prefix}Storage__PathMappings__3__Source"] = "Sonarr",
            [$"{prefix}Storage__PathMappings__3__RemotePath"] = "/remote/tv",
            [$"{prefix}Storage__PathMappings__3__Volume"] = "disk_a",
            [$"{prefix}Storage__MeasurementTimeout"] = "00:00:20",
        };

        try
        {
            foreach (var (name, value) in variables)
                Environment.SetEnvironmentVariable(name, value);

            var configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables(prefix)
                .Build();

            var options = CleanarrStorageConfiguration.Read(configuration);

            var volume = Assert.Single(options.Volumes);
            Assert.Equal("disk_a", volume.Name);
            Assert.Equal(HostPath("disk_a"), volume.Path);

            Assert.Equal([
                    new StoragePathMappingOptions(0, "Radarr", "/remote/movies", "disk_a"),
                    new StoragePathMappingOptions(3, "Sonarr", "/remote/tv", "disk_a"),
                ],
                options.PathMappings.OrderBy(mapping => mapping.Index));

            Assert.Equal("00:00:20", options.MeasurementTimeout);
            Assert.Empty(options.UnrecognisedKeys);
            Assert.False(StorageLayoutFactory.Create(options).IsLegacy);
        }
        finally
        {
            foreach (var name in variables.Keys)
                Environment.SetEnvironmentVariable(name, null);
        }
    }

    private static InvalidOperationException AssertStops(Dictionary<string, string?> values)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Build(values, out _));

        Assert.DoesNotContain(Sentinel, error.Message, StringComparison.Ordinal);

        return error;
    }

    private static ServiceProvider Build(Dictionary<string, string?> values, out IReadOnlyList<string> warnings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        warnings = services.AddCleanarrStorage(configuration);
        services.AddCleanarrApplication();

        return services.BuildServiceProvider(true);
    }
}
