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
        var exception = await Assert.ThrowsAsync<StorageVolumeNotMountedException>(() =>
            new FileSystemStorageMeasurementProvider("/etc", volumes, new FrozenClock(DateTimeOffset.UnixEpoch))
                .GetCurrentAsync());

        Assert.Equal("The configured storage path is not on a mounted volume.", exception.Message);
        Assert.Empty(volumes.MeasuredPaths);
    }

    [LinuxFact]
    public void Measure_OnLinux_TellsTheSharedMemoryMountApartFromTheRootAndMatchesDirectoriesOnIt()
    {
        var first = Directory.CreateDirectory(Path.Join(SharedMemoryMount, $"cleanarr-{Guid.NewGuid():N}"));
        var second = Directory.CreateDirectory(Path.Join(SharedMemoryMount, $"cleanarr-{Guid.NewGuid():N}"));

        try
        {
            var volumes = new HostStorageVolumeSource(false);
            var measurer = new StorageVolumeMeasurer(volumes, new FrozenClock(DateTimeOffset.UnixEpoch));

            var firstIdentity = measurer.Measure(first.FullName).Identity;
            var rootIdentity = volumes.GetVolumeIdentity("/");

            Assert.NotNull(firstIdentity);
            Assert.StartsWith("dev:", firstIdentity, StringComparison.Ordinal);
            Assert.Equal(firstIdentity, measurer.Measure(second.FullName).Identity);
            Assert.Equal(firstIdentity, volumes.GetVolumeIdentity(SharedMemoryMount));
            Assert.NotNull(rootIdentity);
            Assert.NotEqual(rootIdentity, firstIdentity);
        }
        finally
        {
            first.Delete();
            second.Delete();
        }
    }

    [WindowsFact]
    public void Measure_OnWindows_GivesTwoDirectoriesOfTheSystemDriveOneVolumeGuidIdentity()
    {
        var measurer = new StorageVolumeMeasurer(new HostStorageVolumeSource(),
            new FrozenClock(DateTimeOffset.UnixEpoch));

        // Both live on the system drive; a temporary directory might not.
        var system = measurer.Measure(Environment.SystemDirectory).Identity;
        var windows = measurer.Measure(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).Identity;

        Assert.NotNull(system);
        Assert.StartsWith("win-guid:", system, StringComparison.Ordinal);
        Assert.Equal(system, windows);
    }

    [WindowsFact]
    public void GetVolumeIdentity_OnWindows_IdentifiesTheVolumeAJunctionPointsAt()
    {
        // The test output usually sits on another drive from the system directory, as on a GitHub-hosted runner, which
        // is what makes following the junction matter.
        var link = Path.Join(AppContext.BaseDirectory, $"cleanarr-{Guid.NewGuid():N}");
        var target = Environment.SystemDirectory;

        // A junction needs no elevation, unlike a directory symbolic link.
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
               {
                   ArgumentList = { "/c", "mklink", "/J", link, target },
                   RedirectStandardOutput = true,
                   UseShellExecute = false,
               }))
        {
            Assert.NotNull(mklink);
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        try
        {
            var volumes = new HostStorageVolumeSource();

            Assert.Equal(volumes.GetVolumeIdentity(target), volumes.GetVolumeIdentity(link));

            if (!string.Equals(Path.GetPathRoot(link), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
                Assert.NotEqual(volumes.GetVolumeIdentity(target), volumes.GetVolumeIdentity(AppContext.BaseDirectory));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    private sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute()
        {
            if (!OperatingSystem.IsLinux())
                Skip = "Reads the Linux mount table.";
        }
    }

    private sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
                Skip = "Reads Windows volume names.";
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

        public string? GetVolumeIdentity(string measuredTarget) => inner.GetVolumeIdentity(measuredTarget);
    }
}
