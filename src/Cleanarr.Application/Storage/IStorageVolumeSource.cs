namespace Cleanarr.Application.Storage;

/// <summary>The free and total space of one storage volume, as available to the current user.</summary>
public sealed record StorageVolumeSpace(long FreeBytes, long TotalBytes);

/// <summary>
///     The host operating system's view of its storage volumes, kept behind an interface so
///     <see cref="FileSystemStorageMeasurementProvider" /> can be tested without the host's real disks.
///     Implementations only wrap operating-system calls; deciding which volume holds a path is left to the provider.
/// </summary>
public interface IStorageVolumeSource
{
    /// <summary>
    ///     True when <see cref="Measure" /> accepts any directory and reports the volume that holds it, as Windows
    ///     <c>GetDiskFreeSpaceEx</c> does for drive letters, mounted folders, and UNC shares. False when only the
    ///     mount points from <see cref="GetMountPoints" /> can be measured, as on Linux, macOS, and in containers.
    /// </summary>
    bool MeasuresAnyDirectory { get; }

    /// <summary>
    ///     True when the root mount cannot be the media volume, as inside a container, where <c>/</c> is the
    ///     container's own filesystem. A path whose only matching mount point is the root is then refused rather than
    ///     measured.
    /// </summary>
    bool RefusesRootMount { get; }

    bool DirectoryExists(string path);

    /// <summary>Returns the absolute form of an existing directory path, with symbolic links resolved.</summary>
    string ResolvePath(string path);

    /// <summary>Returns the root directory of every mounted volume.</summary>
    IReadOnlyList<string> GetMountPoints();

    /// <summary>
    ///     Measures the volume at <paramref name="path" />, or returns null when that volume is not ready. Throws
    ///     when the host cannot measure it.
    /// </summary>
    StorageVolumeSpace? Measure(string path);
}
