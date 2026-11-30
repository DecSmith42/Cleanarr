using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Cleanarr.Services;

/// <summary>
///     Reads storage volumes from the host operating system. Windows measures any directory through
///     <c>GetDiskFreeSpaceEx</c>, which resolves drive letters, mounted folders, and UNC shares to the volume that
///     holds them. Other platforms measure the mount points that <see cref="DriveInfo.GetDrives" /> reports. In a
///     container, which the .NET base images mark with <c>DOTNET_RUNNING_IN_CONTAINER=true</c>, the root mount is
///     refused.
/// </summary>
public sealed class HostStorageVolumeSource : IStorageVolumeSource
{
    private const int ErrorNotReady = 21;
    private const int MaxSymbolicLinks = 40;

    public HostStorageVolumeSource()
        : this(!OperatingSystem.IsWindows() &&
               string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"),
                   "true",
                   StringComparison.OrdinalIgnoreCase))
    {
    }

    internal HostStorageVolumeSource(bool refusesRootMount)
    {
        RefusesRootMount = refusesRootMount;
    }

    public bool MeasuresAnyDirectory => OperatingSystem.IsWindows();

    public bool RefusesRootMount { get; }

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string ResolvePath(string path)
    {
        var fullPath = Path.GetFullPath(path);

        if (OperatingSystem.IsWindows())
            return fullPath;

        // Mount points are matched by path, so a symbolic link into another mount has to be followed first.
        var links = 0;

        return ResolveSymbolicLinks(fullPath, ref links);
    }

    public IReadOnlyList<string> GetMountPoints() =>
        DriveInfo
            .GetDrives()
            .Select(drive => drive.RootDirectory.FullName)
            .ToList();

    public StorageVolumeSpace? Measure(string path) =>
        OperatingSystem.IsWindows()
            ? MeasureDirectory(path)
            : MeasureMountPoint(path);

    private static StorageVolumeSpace? MeasureMountPoint(string mountPoint)
    {
        var drive = new DriveInfo(mountPoint);

        return drive.IsReady
            ? new(drive.AvailableFreeSpace, drive.TotalSize)
            : null;
    }

    private static StorageVolumeSpace? MeasureDirectory(string directory)
    {
        // A UNC share must end in a separator, and every other directory accepts one.
        var target = Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;

        if (GetDiskFreeSpaceEx(target, out var freeBytesAvailable, out var totalBytes, out _))
            return new((long)freeBytesAvailable, (long)totalBytes);

        var error = Marshal.GetLastPInvokeError();

        return error == ErrorNotReady
            ? null
            : throw new IOException("The storage volume holding the configured path could not be measured.",
                new Win32Exception(error));
    }

    private static string ResolveSymbolicLinks(string fullPath, ref int links)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var resolved = root;

        foreach (var segment in fullPath[root.Length..]
                     .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Join(resolved, segment);

            if (new DirectoryInfo(resolved).LinkTarget is not { } target)
                continue;

            if (++links > MaxSymbolicLinks)
                throw new IOException("The configured storage path has too many levels of symbolic links.");

            // A relative target is relative to the link's directory, which is already resolved.
            var targetPath = Path.GetFullPath(target, Path.GetDirectoryName(resolved) ?? root);
            resolved = ResolveSymbolicLinks(targetPath, ref links);
        }

        return resolved;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(
        string directoryName,
        out ulong freeBytesAvailableToCaller,
        out ulong totalNumberOfBytes,
        out ulong totalNumberOfFreeBytes);
}
