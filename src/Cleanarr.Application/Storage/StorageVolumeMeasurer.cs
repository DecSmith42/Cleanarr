namespace Cleanarr.Application.Storage;

/// <summary>
///     One measurement of the storage volume that holds a configured path.
/// </summary>
/// <param name="Space">The volume's free and total space, or null when the volume is not ready.</param>
/// <param name="Identity">
///     The opaque identity of the filesystem behind the volume, from
///     <see cref="IStorageVolumeSource.GetVolumeIdentity" />. Null when the volume is not ready, when the host cannot
///     tell, or when identity was not requested.
/// </param>
/// <param name="AsOfUtc">When the measurement was taken.</param>
public sealed record StorageVolumeMeasurement(StorageVolumeSpace? Space, string? Identity, DateTimeOffset AsOfUtc);

/// <summary>
///     Measures the storage volume that actually holds a configured media path. The path's own root is not enough: on
///     Linux and in containers it is always <c>/</c> rather than the media mount, and a Windows UNC share has no drive
///     letter. Hosts that can measure any directory measure the path directly; elsewhere the mount point that is the
///     longest whole-segment prefix of the resolved path is measured. Every failure throws instead of falling back to
///     another volume, so a missing or unmounted path is never measured against the wrong disk. When
///     <see cref="IStorageVolumeSource.RefusesRootMount" /> is true, as in a container, a path that only the root mount
///     contains is refused, because the root is the container's own filesystem, not a media volume. The refusal applies
///     to every path this measurer is given.
/// </summary>
public sealed class StorageVolumeMeasurer(IStorageVolumeSource volumes, IClock clock)
{
    private const char MountPointSeparator = '/';

    /// <summary>
    ///     Measures the volume that holds <paramref name="path" /> and asks the host for its identity. Identity is only
    ///     requested once the volume has measured as ready. Throws when the path or its volume cannot be measured or
    ///     inspected.
    /// </summary>
    public StorageVolumeMeasurement Measure(string path) => Measure(path, true);

    /// <summary>
    ///     Measures the volume that holds <paramref name="path" /> without asking the host for its identity, so the
    ///     result's <see cref="StorageVolumeMeasurement.Identity" /> is always null and an identity failure cannot fail
    ///     the measurement. Used by the single-path providers, which have no other volume to compare with.
    /// </summary>
    public StorageVolumeMeasurement MeasureWithoutIdentity(string path) => Measure(path, false);

    private StorageVolumeMeasurement Measure(string path, bool includeIdentity)
    {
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

        var space = volumes.Measure(target);

        var identity = includeIdentity && space is not null
            ? volumes.GetVolumeIdentity(target)
            : null;

        return new(space, identity, clock.UtcNow);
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
