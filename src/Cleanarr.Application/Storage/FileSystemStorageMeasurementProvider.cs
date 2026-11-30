namespace Cleanarr.Application.Storage;

/// <summary>
///     Measures the storage volume that actually holds a configured media path. The path's own root is not enough: on
///     Linux and in containers it is always <c>/</c> rather than the media mount, and a Windows UNC share has no drive
///     letter. Hosts that can measure any directory measure the path directly; elsewhere the mount point that is the
///     longest whole-segment prefix of the resolved path is measured. Every failure throws instead of falling back to
///     another volume, so a missing or unmounted path is never measured against the wrong disk. When
///     <see cref="IStorageVolumeSource.RefusesRootMount" /> is true, as in a container, a path that only the root mount
///     contains is refused, because the root is the container's own filesystem, not a media volume.
/// </summary>
public sealed class FileSystemStorageMeasurementProvider(string path, IStorageVolumeSource volumes, IClock clock)
    : IStorageMeasurementProvider
{
    private const char MountPointSeparator = '/';

    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("The storage measurement path is not configured.");

        if (!volumes.DirectoryExists(path))
            throw new InvalidOperationException("The configured storage path does not exist or is not a directory.");

        var fullPath = volumes.ResolvePath(path);

        var target = volumes.MeasuresAnyDirectory
            ? fullPath
            : FindMountPoint(fullPath, volumes.GetMountPoints()) ??
              throw new InvalidOperationException("No mounted volume contains the configured storage path.");

        if (!volumes.MeasuresAnyDirectory && volumes.RefusesRootMount && IsRoot(target))
            throw new InvalidOperationException("The configured storage path is not on a mounted volume.");

        var space = volumes.Measure(target) ??
                    throw new InvalidOperationException("The storage volume holding the configured path is not ready.");

        return Task.FromResult<StorageMeasurement?>(new()
        {
            FreeBytes = space.FreeBytes,
            TotalBytes = space.TotalBytes,
            AsOfUtc = clock.UtcNow,
        });
    }

    private static string? FindMountPoint(string fullPath, IReadOnlyList<string> mountPoints) =>
        mountPoints
            .Where(mountPoint => IsWithin(fullPath, mountPoint.TrimEnd(MountPointSeparator)))
            .MaxBy(mountPoint => mountPoint.TrimEnd(MountPointSeparator).Length);

    private static bool IsRoot(string mountPoint) =>
        mountPoint.TrimEnd(MountPointSeparator).Length == 0;

    // Matches whole path segments only, so "/data/media" does not contain "/data/media2". The root mount "/" trims to
    // an empty string, which contains every absolute path.
    private static bool IsWithin(string fullPath, string mountRoot) =>
        fullPath.StartsWith(mountRoot, StringComparison.Ordinal) &&
        (fullPath.Length == mountRoot.Length || fullPath[mountRoot.Length] == MountPointSeparator);
}
