using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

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
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint VolumeNameDos = 0x0;
    private const uint VolumeNameGuid = 0x1;
    private const string FinalUncPrefix = @"\\?\UNC\";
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

    // The directory is opened and identified by its final path, because GetDiskFreeSpaceEx follows symbolic links and
    // junctions to the volume they point at, while GetVolumePathName only walks the path text. Identifying the text
    // would give a link on C: that points at D: the identity of C: and the space of D:.
    private static string? GetWindowsVolumeIdentity(string directory)
    {
        using var handle = CreateFile(directory,
            FileReadAttributes,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);

        if (handle.IsInvalid)
            return NotReadyOrThrow(Marshal.GetLastPInvokeError());

        // A local volume's final path names its GUID directly.
        if (TryGetFinalPath(handle, VolumeNameGuid, out var guidPath, out var guidError))
            return WindowsGuidIdentityPrefix + ParseVolumeGuid(guidPath);

        if (guidError == ErrorNotReady)
            return null;

        if (!TryGetFinalPath(handle, VolumeNameDos, out var dosPath, out var dosError))
            return NotReadyOrThrow(dosError);

        // Only network volumes lack a volume GUID. A local volume without one would otherwise get a different kind of
        // identity from the same disk seen another way, and the two would never be recognised as one volume.
        if (!dosPath.StartsWith(FinalUncPrefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException(IdentityFailureMessage, new Win32Exception(guidError));

        var uncPath = WithTrailingSeparator(@"\\" + dosPath[FinalUncPrefix.Length..]);
        var volumePathBuffer = new char[Math.Max(uncPath.Length + 1, MinimumVolumePathLength)];

        if (!GetVolumePathName(uncPath, volumePathBuffer, (uint)volumePathBuffer.Length))
            return NotReadyOrThrow(Marshal.GetLastPInvokeError());

        return GetWindowsNetworkVolumeIdentity(TerminatedString(volumePathBuffer));
    }

    private static bool TryGetFinalPath(SafeFileHandle handle, uint flags, out string path, out int error)
    {
        var buffer = new char[MinimumVolumePathLength];

        while (true)
        {
            var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, flags);

            if (length == 0)
            {
                path = string.Empty;
                error = Marshal.GetLastPInvokeError();

                return false;
            }

            // A result longer than the buffer is the size needed, including the terminator.
            if (length < buffer.Length)
            {
                path = new(buffer, 0, (int)length);
                error = 0;

                return true;
            }

            buffer = new char[length];
        }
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

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle file,
        [Out] char[] filePath,
        uint filePathLength,
        uint flags);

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
}
