namespace Cleanarr.Domain.Storage;

/// <summary>The result of mapping one item's folder onto the configured volumes.</summary>
public enum StorageAllocationCode
{
    /// <summary>The folder, and every reported file, maps to one volume.</summary>
    Allocated,

    /// <summary>The source reported no folder path (finding <c>storage-path-missing</c>).</summary>
    PathMissing,

    /// <summary>The folder path is not an absolute, clean path (finding <c>storage-path-invalid</c>).</summary>
    PathInvalid,

    /// <summary>No mapping of the item's source contains the folder (finding <c>storage-path-unmapped</c>).</summary>
    Unmapped,

    /// <summary>
    ///     A reported file path is invalid, or maps to another volume or to none (finding
    ///     <c>storage-path-inconsistent</c>).
    /// </summary>
    Inconsistent,
}

/// <summary>An item's allocation: a volume when <see cref="Code" /> is <see cref="StorageAllocationCode.Allocated" />.</summary>
public sealed record StorageAllocation
{
    private StorageAllocation(StorageAllocationCode code, StorageVolumeName? volume)
    {
        Code = code;
        Volume = volume;
    }

    public StorageAllocationCode Code { get; }

    /// <summary>The volume the item is on; null for every code except <see cref="StorageAllocationCode.Allocated" />.</summary>
    public StorageVolumeName? Volume { get; }

    /// <summary>The finding code shown and stored for an item that could not be allocated; null when allocated.</summary>
    public string? FindingCode =>
        Code switch
        {
            StorageAllocationCode.Allocated => null,
            StorageAllocationCode.PathMissing => "storage-path-missing",
            StorageAllocationCode.PathInvalid => "storage-path-invalid",
            StorageAllocationCode.Unmapped => "storage-path-unmapped",
            StorageAllocationCode.Inconsistent => "storage-path-inconsistent",
            _ => throw new InvalidOperationException("Unknown storage allocation code."),
        };

    public static StorageAllocation Allocated(StorageVolumeName volume) =>
        new(StorageAllocationCode.Allocated, volume ?? throw new ArgumentNullException(nameof(volume)));

    public static StorageAllocation NotAllocated(StorageAllocationCode code) =>
        code == StorageAllocationCode.Allocated || !Enum.IsDefined(code)
            ? throw new ArgumentOutOfRangeException(nameof(code), "An unallocated item needs a finding code.")
            : new StorageAllocation(code, null);
}

/// <summary>
///     Decides which volume holds an item, from the folder path its source reports. Pure, with no I/O. The folder
///     decides the volume, because Radarr and Sonarr build file paths from it. Reported file paths are a consistency
///     check only; null file paths are ignored, because Radarr may omit the embedded movie file's path.
/// </summary>
public static class StoragePathAllocator
{
    public static StorageAllocation Allocate(
        StorageLayout layout,
        StorageSource source,
        string? folderPath,
        IReadOnlyList<string?> filePaths)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(filePaths);

        if (string.IsNullOrWhiteSpace(folderPath))
            return StorageAllocation.NotAllocated(StorageAllocationCode.PathMissing);

        if (!StoragePathText.TryParse(folderPath, out var folder))
            return StorageAllocation.NotAllocated(StorageAllocationCode.PathInvalid);

        if (FindVolume(layout, source, folder!) is not { } volume)
            return StorageAllocation.NotAllocated(StorageAllocationCode.Unmapped);

        foreach (var filePath in filePaths)
        {
            if (filePath is null)
                continue;

            if (!StoragePathText.TryParse(filePath, out var file) || FindVolume(layout, source, file!) != volume)
                return StorageAllocation.NotAllocated(StorageAllocationCode.Inconsistent);
        }

        return StorageAllocation.Allocated(volume);
    }

    private static StorageVolumeName? FindVolume(StorageLayout layout, StorageSource source, StoragePathText path) =>
        layout
            .Mappings
            .Where(mapping => mapping.Source == source && mapping.RemotePath.Contains(path))
            .MaxBy(mapping => mapping.RemotePath.SegmentCount)
            ?.Volume;
}
