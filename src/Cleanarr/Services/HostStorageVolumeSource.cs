using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Cleanarr.Services;

/// <summary>
///     Reads storage volumes from the host operating system. Windows measures any directory through
///     <c>GetDiskFreeSpaceEx</c>, which resolves drive letters, mounted folders, and UNC shares to the volume that
///     holds them. Other platforms measure the mount points that <see cref="DriveInfo.GetDrives" /> reports. In a
///     container, which the .NET base images mark with <c>DOTNET_RUNNING_IN_CONTAINER=true</c>, the root mount is
///     refused. Volume identity is the volume GUID on Windows (a network volume's serial number and size instead), the
///     device number from <c>/proc/self/mountinfo</c> on Linux, and unknown elsewhere.
/// </summary>
public sealed class HostStorageVolumeSource : IStorageVolumeSource
{
    private const int ErrorNotReady = 21;
    private const int MaxSymbolicLinks = 40;
    private const uint DriveRemote = 4;
    private const int VolumeNameLength = 50;
    private const int MinimumVolumePathLength = 261;
    private const string LinuxMountInfoPath = "/proc/self/mountinfo";
    private const string WindowsGuidIdentityPrefix = "win-guid:";
    private const string WindowsNetworkIdentityPrefix = "win-unc:";

    private const string IdentityFailureMessage =
        "The storage volume holding the configured path could not be identified.";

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

    public string? GetVolumeIdentity(string measuredTarget)
    {
        if (OperatingSystem.IsWindows())
            return GetWindowsVolumeIdentity(measuredTarget);

        return OperatingSystem.IsLinux()
            ? GetLinuxVolumeIdentity(measuredTarget)
            : null;
    }

    private static StorageVolumeSpace? MeasureMountPoint(string mountPoint)
    {
        var drive = new DriveInfo(mountPoint);

        return drive.IsReady
            ? new(drive.AvailableFreeSpace, drive.TotalSize)
            : null;
    }

    private static StorageVolumeSpace? MeasureDirectory(string directory)
    {
        var target = WithTrailingSeparator(directory);

        if (GetDiskFreeSpaceEx(target, out var freeBytesAvailable, out var totalBytes, out _))
            return new((long)freeBytesAvailable, (long)totalBytes);

        var error = Marshal.GetLastPInvokeError();

        return error == ErrorNotReady
            ? null
            : throw new IOException("The storage volume holding the configured path could not be measured.",
                new Win32Exception(error));
    }

    // A missing or unreadable mount table means the identity is unknown, not that the volume failed.
    private static string? GetLinuxVolumeIdentity(string mountPoint)
    {
        string mountInfo;

        try
        {
            mountInfo = File.ReadAllText(LinuxMountInfoPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return MountInfoParser.FindIdentity(MountInfoParser.Parse(mountInfo), mountPoint);
    }

    private static string? GetWindowsVolumeIdentity(string directory)
    {
        var target = WithTrailingSeparator(directory);
        var volumePathBuffer = new char[Math.Max(target.Length + 1, MinimumVolumePathLength)];

        if (!GetVolumePathName(target, volumePathBuffer, (uint)volumePathBuffer.Length))
            return NotReadyOrThrow(Marshal.GetLastPInvokeError());

        var volumePath = TerminatedString(volumePathBuffer);
        var volumeNameBuffer = new char[VolumeNameLength];

        if (GetVolumeNameForVolumeMountPoint(volumePath, volumeNameBuffer, VolumeNameLength))
            return WindowsGuidIdentityPrefix + ParseVolumeGuid(TerminatedString(volumeNameBuffer));

        var error = Marshal.GetLastPInvokeError();

        if (error == ErrorNotReady)
            return null;

        // Only network volumes lack a volume GUID. A local volume without one, such as a subst drive, would otherwise
        // get a different kind of identity from the same disk seen through its own drive letter, and the two would
        // never be recognised as one volume.
        if (!IsNetworkVolume(volumePath))
            throw new IOException(IdentityFailureMessage, new Win32Exception(error));

        return GetWindowsNetworkVolumeIdentity(volumePath);
    }

    // A Windows file server reports the serial number of the volume behind the share, so its shares of one volume get
    // one identity. The size narrows accidental matches of 32-bit serial numbers between servers.
    private static string? GetWindowsNetworkVolumeIdentity(string volumePath)
    {
        if (!GetVolumeInformation(volumePath, null, 0, out var serialNumber, out _, out _, null, 0))
            return NotReadyOrThrow(Marshal.GetLastPInvokeError());

        if (!GetDiskFreeSpaceEx(volumePath, out _, out var totalBytes, out _))
            return NotReadyOrThrow(Marshal.GetLastPInvokeError());

        return string.Create(CultureInfo.InvariantCulture,
            $"{WindowsNetworkIdentityPrefix}{serialNumber:X8}:{totalBytes}");
    }

    private static bool IsNetworkVolume(string volumePath) =>
        volumePath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
        (volumePath.StartsWith(@"\\", StringComparison.Ordinal) &&
         !volumePath.StartsWith(@"\\?\", StringComparison.Ordinal) &&
         !volumePath.StartsWith(@"\\.\", StringComparison.Ordinal)) ||
        GetDriveType(volumePath) == DriveRemote;

    // A volume name has the form \\?\Volume{GUID}\.
    private static string ParseVolumeGuid(string volumeName)
    {
        var start = volumeName.IndexOf('{', StringComparison.Ordinal);
        var end = volumeName.IndexOf('}', StringComparison.Ordinal);

        return start >= 0 && end > start && Guid.TryParse(volumeName.AsSpan(start, end - start + 1), out var guid)
            ? guid.ToString("D", CultureInfo.InvariantCulture)
            : throw new IOException(IdentityFailureMessage);
    }

    private static string? NotReadyOrThrow(int error) =>
        error == ErrorNotReady
            ? null
            : throw new IOException(IdentityFailureMessage, new Win32Exception(error));

    private static string TerminatedString(char[] buffer)
    {
        var length = Array.IndexOf(buffer, '\0');

        return new(buffer, 0, length < 0 ? buffer.Length : length);
    }

    // A UNC share must end in a separator, and every other directory accepts one.
    private static string WithTrailingSeparator(string directory) =>
        Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;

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

    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(
        string fileName,
        [Out] char[] volumePathName,
        uint bufferLength);

    [DllImport("kernel32.dll",
        EntryPoint = "GetVolumeNameForVolumeMountPointW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(
        string volumeMountPoint,
        [Out] char[] volumeName,
        uint bufferLength);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(
        string rootPathName,
        [Out] char[]? volumeNameBuffer,
        uint volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        [Out] char[]? fileSystemNameBuffer,
        uint fileSystemNameSize);

    [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string rootPathName);
}
