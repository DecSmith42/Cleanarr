using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Storage;

public sealed class StorageVolumeMeasurerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Measure_ReturnsTheSpaceAndIdentityOfTheMatchedMountPoint()
    {
        var volumes = new IdentifyingVolumeSource();
        volumes.Volumes["/"] = new(1, 2);
        volumes.Volumes["/data"] = new(10, 100);
        volumes.Identities["/data"] = "dev:8:1";

        var measurement = new StorageVolumeMeasurer(volumes, new FrozenClock(Now)).Measure("/data/media");

        Assert.Equal(new StorageVolumeSpace(10, 100), measurement.Space);
        Assert.Equal("dev:8:1", measurement.Identity);
        Assert.Equal(Now, measurement.AsOfUtc);
        Assert.Equal(["/data"], volumes.IdentifiedTargets);
    }

    [Fact]
    public void Measure_TwoPathsOnOneMount_ReportOneIdentity()
    {
        var volumes = new IdentifyingVolumeSource();
        volumes.Volumes["/data"] = new(10, 100);
        volumes.Identities["/data"] = "dev:8:1";
        var measurer = new StorageVolumeMeasurer(volumes, new FrozenClock(Now));

        Assert.Equal(measurer.Measure("/data/movies").Identity, measurer.Measure("/data/tv").Identity);
    }

    [Fact]
    public void Measure_OnADirectoryHost_IdentifiesTheResolvedDirectory()
    {
        const string path = @"\\nas\media\movies";

        var volumes = new IdentifyingVolumeSource { MeasuresAnyDirectory = true };
        volumes.Volumes[path] = new(10, 100);
        volumes.Identities[path] = "win-unc:0000ABCD:100";

        var measurement = new StorageVolumeMeasurer(volumes, new FrozenClock(Now)).Measure(path);

        Assert.Equal("win-unc:0000ABCD:100", measurement.Identity);
        Assert.Equal([path], volumes.IdentifiedTargets);
    }

    [Fact]
    public void Measure_WhenTheHostCannotTell_ReturnsANullIdentity()
    {
        var volumes = new IdentifyingVolumeSource();
        volumes.Volumes["/data"] = new(10, 100);

        var measurement = new StorageVolumeMeasurer(volumes, new FrozenClock(Now)).Measure("/data");

        Assert.NotNull(measurement.Space);
        Assert.Null(measurement.Identity);
    }

    [Fact]
    public void Measure_WhenTheVolumeIsNotReady_ReturnsNoSpaceAndDoesNotAskForIdentity()
    {
        var volumes = new IdentifyingVolumeSource();
        volumes.Volumes["/data"] = null;
        volumes.Identities["/data"] = "dev:8:1";

        var measurement = new StorageVolumeMeasurer(volumes, new FrozenClock(Now)).Measure("/data");

        Assert.Null(measurement.Space);
        Assert.Null(measurement.Identity);
        Assert.Empty(volumes.IdentifiedTargets);
    }

    [Fact]
    public void Measure_WhenIdentityFails_Throws()
    {
        var volumes = new IdentifyingVolumeSource { IdentityFailure = new IOException("Identity failed.") };
        volumes.Volumes["/data"] = new(10, 100);

        var exception = Assert.Throws<IOException>(() =>
            new StorageVolumeMeasurer(volumes, new FrozenClock(Now)).Measure("/data"));

        Assert.Equal("Identity failed.", exception.Message);
    }

    [Fact]
    public void MeasureWithoutIdentity_NeverAsksForIdentity()
    {
        var volumes = new IdentifyingVolumeSource { IdentityFailure = new IOException("Identity failed.") };
        volumes.Volumes["/data"] = new(10, 100);

        var measurement = new StorageVolumeMeasurer(volumes, new FrozenClock(Now)).MeasureWithoutIdentity("/data");

        Assert.Equal(new StorageVolumeSpace(10, 100), measurement.Space);
        Assert.Null(measurement.Identity);
        Assert.Empty(volumes.IdentifiedTargets);
    }

    [Fact]
    public void Measure_InAContainer_RefusesAPathOnlyTheRootHoldsWithoutMeasuringOrIdentifying()
    {
        var volumes = new IdentifyingVolumeSource { RefusesRootMount = true };
        volumes.Volumes["/"] = new(1, 2);
        volumes.Volumes["/media"] = new(10, 100);

        var exception = Assert.Throws<StorageVolumeNotMountedException>(() =>
            new StorageVolumeMeasurer(volumes, new FrozenClock(Now)).Measure("/config"));

        Assert.Equal("The configured storage path is not on a mounted volume.", exception.Message);
        Assert.Empty(volumes.MeasuredTargets);
        Assert.Empty(volumes.IdentifiedTargets);
    }

    [Fact]
    public async Task Providers_WhenIdentityWouldFail_StillMeasure()
    {
        var volumes = new IdentifyingVolumeSource { IdentityFailure = new IOException("Identity failed.") };
        volumes.Volumes["/media"] = new(10, 100);

        var movies = await new FileSystemStorageMeasurementProvider("/media/movies", volumes, new FrozenClock(Now))
            .GetCurrentAsync();

        var tv = await new FileSystemTvStorageMeasurementProvider("/media/tv", volumes, new FrozenClock(Now))
            .GetCurrentAsync();

        Assert.Equal(100, movies?.TotalBytes);
        Assert.Equal(100, tv?.TotalBytes);
        Assert.Empty(volumes.IdentifiedTargets);
    }

    /// <summary>
    ///     A mount-point host whose volumes are the keys of <see cref="Volumes" />, with identities from
    ///     <see cref="Identities" />. A target with no identity entry is one the host cannot tell apart.
    /// </summary>
    private sealed class IdentifyingVolumeSource : IStorageVolumeSource
    {
        public Dictionary<string, StorageVolumeSpace?> Volumes { get; } = [];

        public Dictionary<string, string> Identities { get; } = [];

        public Exception? IdentityFailure { get; init; }

        public List<string> MeasuredTargets { get; } = [];

        public List<string> IdentifiedTargets { get; } = [];

        public bool MeasuresAnyDirectory { get; init; }

        public bool RefusesRootMount { get; init; }

        public bool DirectoryExists(string path) => true;

        public string ResolvePath(string path) => path;

        public IReadOnlyList<string> GetMountPoints() => Volumes.Keys.ToList();

        public StorageVolumeSpace? Measure(string path)
        {
            MeasuredTargets.Add(path);

            return Volumes.TryGetValue(path, out var space)
                ? space
                : throw new NotSupportedException($"'{path}' is not a fake volume.");
        }

        public string? GetVolumeIdentity(string measuredTarget)
        {
            IdentifiedTargets.Add(measuredTarget);

            if (IdentityFailure is not null)
                throw IdentityFailure;

            return Identities.GetValueOrDefault(measuredTarget);
        }
    }
}
