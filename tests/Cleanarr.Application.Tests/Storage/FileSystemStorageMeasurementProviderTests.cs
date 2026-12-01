using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Storage;

public sealed class FileSystemStorageMeasurementProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetCurrentAsync_OnAMountPointHost_MeasuresTheLongestMountContainingThePath()
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/data"] = new(2, 20),
                ["/data/media"] = new(3, 30),
            },
        };

        var measurement = await CreateProvider("/data/media/movies", volumes)
            .GetCurrentAsync();

        Assert.NotNull(measurement);
        Assert.Equal(3, measurement.FreeBytes);
        Assert.Equal(30, measurement.TotalBytes);
        Assert.Equal(Now, measurement.AsOfUtc);
        Assert.Equal(["/data/media"], volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_OnAMountPointHost_MatchesWholePathSegmentsOnly()
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/data/media"] = new(3, 30),
            },
        };

        await CreateProvider("/data/media2/movies", volumes)
            .GetCurrentAsync();

        Assert.Equal(["/"], volumes.MeasuredPaths);
    }

    [Theory]
    [InlineData("/mnt/movies", "/mnt/movies/")]
    [InlineData("/mnt/movies/", "/mnt/movies")]
    public async Task GetCurrentAsync_OnAMountPointHost_MatchesAMountPointThatIsThePathItself(
        string path,
        string mountPoint)
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
                [mountPoint] = new(5, 50),
            },
        };

        await CreateProvider(path, volumes)
            .GetCurrentAsync();

        Assert.Equal([mountPoint], volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_OnAMountPointHost_MeasuresTheMountTheResolvedPathLivesOn()
    {
        var volumes = new FakeVolumeSource
        {
            Resolve = path => path == "/media/movies"
                ? "/mnt/nas/movies"
                : path,
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/media"] = new(4, 40),
                ["/mnt/nas"] = new(7, 70),
            },
        };

        await CreateProvider("/media/movies", volumes)
            .GetCurrentAsync();

        Assert.Equal(["/mnt/nas"], volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_OnAMountPointHost_WhenNoMountContainsThePath_ThrowsWithoutMeasuring()
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/other"] = new(1, 10),
            },
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateProvider("/data/movies", volumes)
            .GetCurrentAsync());

        Assert.Empty(volumes.MeasuredPaths);
    }

    [Theory]
    [InlineData(@"\\nas\media\movies")]
    [InlineData(@"D:\Media\Movies")]
    [InlineData(@"C:\Mounts\Media\Movies")]
    public async Task GetCurrentAsync_OnADirectoryHost_MeasuresTheResolvedDirectoryWithoutMatchingMountPoints(
        string path)
    {
        var volumes = new FakeVolumeSource
        {
            MeasuresAnyDirectory = true,
            Volumes =
            {
                [path] = new(6, 60),
            },
        };

        var measurement = await CreateProvider(path, volumes)
            .GetCurrentAsync();

        Assert.NotNull(measurement);
        Assert.Equal(6, measurement.FreeBytes);
        Assert.Equal(60, measurement.TotalBytes);
        Assert.Equal([path], volumes.MeasuredPaths);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetCurrentAsync_WhenThePathDoesNotExist_ThrowsWithoutMeasuring(bool measuresAnyDirectory)
    {
        var volumes = new FakeVolumeSource
        {
            MeasuresAnyDirectory = measuresAnyDirectory,
            PathExists = false,
            Volumes =
            {
                ["/"] = new(1, 10),
            },
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateProvider("/data/movies", volumes)
            .GetCurrentAsync());

        Assert.Empty(volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_WhenTheVolumeIsNotReady_Throws()
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/data"] = null,
            },
        };

        await Assert.ThrowsAsync<StorageVolumeNotReadyException>(() => CreateProvider("/data/movies", volumes)
            .GetCurrentAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetCurrentAsync_WhenThePathIsBlank_ThrowsWithoutMeasuring(string path)
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
            },
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateProvider(path, volumes)
            .GetCurrentAsync());

        Assert.Empty(volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_WhenCancelled_ThrowsWithoutMeasuring()
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
            },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateProvider("/data/movies", volumes)
            .GetCurrentAsync(new(true)));

        Assert.Empty(volumes.MeasuredPaths);
    }

    [Fact]
    public async Task TvProvider_MeasuresTheVolumeHoldingItsOwnPath()
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/movies"] = new(2, 20),
                ["/tv"] = new(9, 90),
            },
        };

        var measurement = await new FileSystemTvStorageMeasurementProvider("/tv/shows", volumes, new FrozenClock(Now))
            .GetCurrentAsync();

        Assert.NotNull(measurement);
        Assert.Equal(9, measurement.FreeBytes);
        Assert.Equal(["/tv"], volumes.MeasuredPaths);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("//")]
    public async Task GetCurrentAsync_InAContainer_WhenOnlyTheRootContainsThePath_ThrowsWithoutMeasuring(
        string rootMountPoint)
    {
        var volumes = new FakeVolumeSource
        {
            RefusesRootMount = true,
            Volumes =
            {
                [rootMountPoint] = new(1, 10),
            },
        };

        var exception = await Assert.ThrowsAsync<StorageVolumeNotMountedException>(() =>
            CreateProvider("/app", volumes)
                .GetCurrentAsync());

        Assert.Equal("The configured storage path is not on a mounted volume.", exception.Message);
        Assert.Empty(volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_InAContainer_MeasuresTheBindMountThatContainsThePath()
    {
        var volumes = new FakeVolumeSource
        {
            RefusesRootMount = true,
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/media/movies"] = new(3, 30),
            },
        };

        var measurement = await CreateProvider("/media/movies/4k", volumes)
            .GetCurrentAsync();

        Assert.NotNull(measurement);
        Assert.Equal(3, measurement.FreeBytes);
        Assert.Equal(["/media/movies"], volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_InAContainer_WhenThePathIsTheParentOfTheMounts_ThrowsWithoutMeasuring()
    {
        var volumes = new FakeVolumeSource
        {
            RefusesRootMount = true,
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/media/movies"] = new(3, 30),
                ["/media/tv"] = new(4, 40),
            },
        };

        await Assert.ThrowsAsync<StorageVolumeNotMountedException>(() => CreateProvider("/media", volumes)
            .GetCurrentAsync());

        Assert.Empty(volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_InAContainer_WhenALinkInsideAMountLeadsOutsideEveryMount_ThrowsWithoutMeasuring()
    {
        var volumes = new FakeVolumeSource
        {
            RefusesRootMount = true,
            Resolve = path => path == "/media/movies/linked"
                ? "/srv/elsewhere"
                : path,
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/media/movies"] = new(3, 30),
            },
        };

        await Assert.ThrowsAsync<StorageVolumeNotMountedException>(() => CreateProvider("/media/movies/linked", volumes)
            .GetCurrentAsync());

        Assert.Empty(volumes.MeasuredPaths);
    }

    [Fact]
    public async Task GetCurrentAsync_OutsideAContainer_WhenOnlyTheRootContainsThePath_MeasuresTheRoot()
    {
        var volumes = new FakeVolumeSource
        {
            Volumes =
            {
                ["/"] = new(1, 10),
            },
        };

        var measurement = await CreateProvider("/media/movies", volumes)
            .GetCurrentAsync();

        Assert.NotNull(measurement);
        Assert.Equal(1, measurement.FreeBytes);
        Assert.Equal(["/"], volumes.MeasuredPaths);
    }

    [Fact]
    public async Task TvProvider_InAContainer_WhenOnlyTheRootContainsThePath_ThrowsWithoutMeasuring()
    {
        var volumes = new FakeVolumeSource
        {
            RefusesRootMount = true,
            Volumes =
            {
                ["/"] = new(1, 10),
                ["/media/movies"] = new(3, 30),
            },
        };

        var exception = await Assert.ThrowsAsync<StorageVolumeNotMountedException>(() =>
            new FileSystemTvStorageMeasurementProvider("/media/tv", volumes, new FrozenClock(Now))
                .GetCurrentAsync());

        Assert.Equal("The configured storage path is not on a mounted volume.", exception.Message);
        Assert.Empty(volumes.MeasuredPaths);
    }

    private static FileSystemStorageMeasurementProvider CreateProvider(string path, FakeVolumeSource volumes) =>
        new(path, volumes, new FrozenClock(Now));

    /// <summary>
    ///     A host whose volumes are the keys of <see cref="Volumes" />. A null value is a volume that is not ready, and
    ///     measuring anything that is not a key fails the test.
    /// </summary>
    private sealed class FakeVolumeSource : IStorageVolumeSource
    {
        public bool PathExists { get; init; } = true;

        public Func<string, string> Resolve { get; init; } = path => path;

        public Dictionary<string, StorageVolumeSpace?> Volumes { get; } = [];

        public List<string> MeasuredPaths { get; } = [];

        public bool MeasuresAnyDirectory { get; init; }

        public bool RefusesRootMount { get; init; }

        public bool DirectoryExists(string path) => PathExists;

        public string ResolvePath(string path) => Resolve(path);

        public IReadOnlyList<string> GetMountPoints() =>
            MeasuresAnyDirectory
                ? throw new NotSupportedException("A host that measures any directory has no mount points to match.")
                : Volumes.Keys.ToList();

        public StorageVolumeSpace? Measure(string path)
        {
            MeasuredPaths.Add(path);

            return Volumes.TryGetValue(path, out var space)
                ? space
                : throw new NotSupportedException($"'{path}' is not a fake volume.");
        }

        // A single-path provider never needs to tell volumes apart.
        public string GetVolumeIdentity(string measuredTarget) =>
            throw new NotSupportedException("A single-path provider must not ask for volume identity.");
    }
}
