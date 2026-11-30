using Cleanarr.Application.Storage;
using Cleanarr.Domain.Time;
using Cleanarr.Services;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Exercises the real Linux mount table, which container bind mounts rely on. <c>/dev/shm</c> is a tmpfs mount on
///     every Linux host and CI runner, so it stands in for a bind mount inside a container.
/// </summary>
public sealed class HostStorageVolumeSourceTests
{
    private const string SharedMemoryMount = "/dev/shm";

    [LinuxFact]
    public void GetMountPoints_OnLinux_IncludesTheSharedMemoryMount()
    {
        var mountPoints = new HostStorageVolumeSource(true).GetMountPoints();

        Assert.Contains(mountPoints, mountPoint => mountPoint.TrimEnd('/') == SharedMemoryMount);
    }

    [LinuxFact]
    public async Task GetCurrentAsync_OnLinux_WhenRefusingTheRoot_MeasuresTheMountThatHoldsTheDirectory()
    {
        var directory = Directory.CreateDirectory(Path.Join(SharedMemoryMount, $"cleanarr-{Guid.NewGuid():N}"));

        try
        {
            var volumes = new RecordingVolumeSource(new HostStorageVolumeSource(true));

            var measurement = await new FileSystemStorageMeasurementProvider(directory.FullName,
                    volumes,
                    new FrozenClock(DateTimeOffset.UnixEpoch))
                .GetCurrentAsync();

            Assert.NotNull(measurement);
            Assert.True(measurement.TotalBytes > 0);
            var measured = Assert.Single(volumes.MeasuredPaths);
            Assert.Equal(SharedMemoryMount, measured.TrimEnd('/'));
        }
        finally
        {
            directory.Delete();
        }
    }

    [LinuxFact]
    public async Task GetCurrentAsync_OnLinux_WhenRefusingTheRoot_RefusesADirectoryOnlyTheRootHolds()
    {
        var volumes = new RecordingVolumeSource(new HostStorageVolumeSource(true));

        // /etc lives on the root filesystem on a GitHub-hosted runner and in the .NET base images.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new FileSystemStorageMeasurementProvider("/etc", volumes, new FrozenClock(DateTimeOffset.UnixEpoch))
                .GetCurrentAsync());

        Assert.Equal("The configured storage path is not on a mounted volume.", exception.Message);
        Assert.Empty(volumes.MeasuredPaths);
    }

    private sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute()
        {
            if (!OperatingSystem.IsLinux())
                Skip = "Reads the Linux mount table.";
        }
    }

    private sealed class RecordingVolumeSource(IStorageVolumeSource inner) : IStorageVolumeSource
    {
        public List<string> MeasuredPaths { get; } = [];

        public bool MeasuresAnyDirectory => inner.MeasuresAnyDirectory;

        public bool RefusesRootMount => inner.RefusesRootMount;

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public string ResolvePath(string path) => inner.ResolvePath(path);

        public IReadOnlyList<string> GetMountPoints() => inner.GetMountPoints();

        public StorageVolumeSpace? Measure(string path)
        {
            MeasuredPaths.Add(path);

            return inner.Measure(path);
        }
    }
}
