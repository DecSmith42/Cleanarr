using Cleanarr.Domain.Storage;

namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     Maps run volume measurements to and from their stored form. The stored status and category codes are fixed here,
///     independent of enum ordinals, and none is zero. Reading fails closed: an unknown status, an available status with a
///     category, or a withheld status without a readable category reads back as
///     <see cref="StorageVolumeStatus.Failed" /> with <see cref="StorageVolumeFailureCategory.MeasurementFailed" />, and an
///     unreadable volume name drops the row, so a garbled row never reads as available.
/// </summary>
internal static class StorageVolumeCodes
{
    private static readonly (StorageVolumeStatus Status, int Code)[] Statuses =
    [
        (StorageVolumeStatus.Available, 1),
        (StorageVolumeStatus.Unavailable, 2),
        (StorageVolumeStatus.Stale, 3),
        (StorageVolumeStatus.Failed, 4),
        (StorageVolumeStatus.Invalid, 5),
        (StorageVolumeStatus.IdentityUnknown, 6),
    ];

    private static readonly (StorageVolumeFailureCategory Category, int Code)[] Categories =
    [
        (StorageVolumeFailureCategory.MeasurementFailed, 1),
        (StorageVolumeFailureCategory.NotReady, 2),
        (StorageVolumeFailureCategory.NotMounted, 3),
        (StorageVolumeFailureCategory.IdentityUnknown, 4),
        (StorageVolumeFailureCategory.TimedOut, 5),
        (StorageVolumeFailureCategory.Stale, 6),
        (StorageVolumeFailureCategory.Invalid, 7),
    ];

    public static int ToStored(StorageVolumeStatus status) =>
        Statuses
            .Single(entry => entry.Status == status)
            .Code;

    public static int? ToStored(StorageVolumeFailureCategory? category) =>
        category is { } value
            ? Categories
                .Single(entry => entry.Category == value)
                .Code
            : null;

    /// <summary>Reads one stored row, or returns null when its volume name cannot be read back.</summary>
    public static RunVolumeMeasurement? Read(
        string volumeName,
        string? groupName,
        int status,
        int? category,
        long? freeBytes,
        long? totalBytes,
        DateTimeOffset? asOfUtc,
        int? itemCount,
        long? reclaimedBytes)
    {
        if (!StorageVolumeName.TryCreate(volumeName, out var name))
            return null;

        var readStatus = Statuses
            .Where(entry => entry.Code == status)
            .Select(entry => (StorageVolumeStatus?)entry.Status)
            .SingleOrDefault();

        var readCategory = Categories
            .Where(entry => entry.Code == category)
            .Select(entry => (StorageVolumeFailureCategory?)entry.Category)
            .SingleOrDefault();

        var readable = readStatus is { } value &&
                       (value == StorageVolumeStatus.Available
                           ? category is null
                           : readCategory is not null);

        return new()
        {
            VolumeName = name!,
            GroupName = groupName,
            Status = readable
                ? readStatus!.Value
                : StorageVolumeStatus.Failed,
            FailureCategory = readable
                ? readCategory
                : StorageVolumeFailureCategory.MeasurementFailed,
            FreeBytes = freeBytes,
            TotalBytes = totalBytes,
            AsOfUtc = asOfUtc,
            RecommendationItemCount = itemCount,
            RecommendationReclaimedBytes = reclaimedBytes,
        };
    }
}
