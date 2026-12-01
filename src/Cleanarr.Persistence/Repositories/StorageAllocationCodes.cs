using Cleanarr.Domain.Storage;

namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     Maps storage allocations to and from their stored form. The stored codes are fixed here, independent of enum
///     ordinals, and none is zero, so a default or garbled column never reads back as allocated. Reading fails closed:
///     an unknown code, an allocated code without a valid volume name, or an unallocated code with a volume name all
///     read back as <see cref="StorageAllocationCode.PathMissing" />, which no volume ever counts.
/// </summary>
internal static class StorageAllocationCodes
{
    private const int Allocated = 1;
    private const int PathMissing = 2;
    private const int PathInvalid = 3;
    private const int Unmapped = 4;
    private const int Inconsistent = 5;

    public static (int Code, string? VolumeName) ToStored(StorageAllocation allocation)
    {
        ArgumentNullException.ThrowIfNull(allocation);

        return allocation.Code switch
        {
            StorageAllocationCode.Allocated => (Allocated, allocation.Volume!.Value),
            StorageAllocationCode.PathMissing => (PathMissing, null),
            StorageAllocationCode.PathInvalid => (PathInvalid, null),
            StorageAllocationCode.Unmapped => (Unmapped, null),
            StorageAllocationCode.Inconsistent => (Inconsistent, null),
            _ => throw new ArgumentOutOfRangeException(nameof(allocation), "Unknown storage allocation code."),
        };
    }

    public static StorageAllocation Read(int code, string? volumeName)
    {
        if (code == Allocated)
            return StorageVolumeName.TryCreate(volumeName, out var volume)
                ? StorageAllocation.Allocated(volume!)
                : Unreadable;

        if (volumeName is not null)
            return Unreadable;

        return code switch
        {
            PathMissing => StorageAllocation.NotAllocated(StorageAllocationCode.PathMissing),
            PathInvalid => StorageAllocation.NotAllocated(StorageAllocationCode.PathInvalid),
            Unmapped => StorageAllocation.NotAllocated(StorageAllocationCode.Unmapped),
            Inconsistent => StorageAllocation.NotAllocated(StorageAllocationCode.Inconsistent),
            _ => Unreadable,
        };
    }

    /// <summary>
    ///     Checks that <paramref name="allocations" /> names exactly <paramref name="keys" />, one each, so a run is never
    ///     saved with an item missing its allocation or with an allocation for an item it does not hold.
    /// </summary>
    public static void EnsureMatches(
        IReadOnlyDictionary<int, StorageAllocation> allocations,
        IReadOnlyCollection<int> keys,
        string parameterName)
    {
        if (allocations.Count != keys.Count ||
            keys.Any(key => !allocations.TryGetValue(key, out var allocation) || allocation is null))
            throw new ArgumentException("Storage allocations must name exactly the saved snapshots, one each.",
                parameterName);
    }

    /// <summary>What a row that cannot be read back exactly becomes: unallocated.</summary>
    public static StorageAllocation Unreadable =>
        StorageAllocation.NotAllocated(StorageAllocationCode.PathMissing);
}
