namespace Cleanarr.Application.Storage;

/// <summary>
///     The fixed texts the ranking pages show for volume groups and storage allocations in volume mode. They name a volume
///     or group label at most, never a path, a title, or an exception message.
/// </summary>
public static class StorageVolumeDisplay
{
    /// <summary>
    ///     Why a volume group's recommendations are withheld, from its status and failure category. A group that is not
    ///     available never offers a bulk delete.
    /// </summary>
    public static string WithheldMessage(StorageVolumeStatus status, StorageVolumeFailureCategory? category) =>
        (status, category) switch
        {
            (StorageVolumeStatus.Available, _) => throw new ArgumentOutOfRangeException(nameof(status),
                "An available volume group is not withheld."),
            (_, StorageVolumeFailureCategory.NotReady) => "The volume is not ready, so its recommendations are withheld.",
            (_, StorageVolumeFailureCategory.NotMounted) =>
                "The volume path is not on a mounted volume, so its recommendations are withheld.",
            (_, StorageVolumeFailureCategory.IdentityUnknown) =>
                "The volume cannot be told apart from the other volumes, so its recommendations are withheld.",
            (_, StorageVolumeFailureCategory.TimedOut) =>
                "The volume did not respond within the measurement timeout, so its recommendations are withheld.",
            (_, StorageVolumeFailureCategory.Stale) =>
                "The volume's measurement is too old to use, so its recommendations are withheld.",
            (_, StorageVolumeFailureCategory.Invalid) =>
                "The volume reported an invalid measurement, so its recommendations are withheld.",
            _ => "The volume could not be measured, so its recommendations are withheld.",
        };

    /// <summary>A short status label for a volume or group.</summary>
    public static string StatusLabel(StorageVolumeStatus status) =>
        status switch
        {
            StorageVolumeStatus.Available => "Available",
            StorageVolumeStatus.Unavailable => "Not ready",
            StorageVolumeStatus.Stale => "Stale",
            StorageVolumeStatus.Failed => "Failed",
            StorageVolumeStatus.Invalid => "Invalid",
            StorageVolumeStatus.IdentityUnknown => "Identity unknown",
            _ => "Unknown",
        };

    /// <summary>
    ///     Why an item is not counted on any volume group: its allocation finding, or, for an item allocated to a volume
    ///     that is withheld, that volume's label.
    /// </summary>
    public static string NotCountedMessage(StorageAllocation? allocation)
    {
        if (allocation is null)
            return "storage-path-missing: The source reported no folder for it.";

        return allocation.Code switch
        {
            StorageAllocationCode.Allocated =>
                $"On volume {allocation.Volume!.Value}, whose recommendations are withheld.",
            StorageAllocationCode.PathMissing => $"{allocation.FindingCode}: The source reported no folder for it.",
            StorageAllocationCode.PathInvalid => $"{allocation.FindingCode}: Its folder is not an absolute, clean path.",
            StorageAllocationCode.Unmapped => $"{allocation.FindingCode}: No path mapping contains its folder.",
            StorageAllocationCode.Inconsistent =>
                $"{allocation.FindingCode}: A file is outside its folder's volume, or its path is invalid.",
            _ => "Its storage allocation could not be read.",
        };
    }

    /// <summary>
    ///     True when an outcome's withheld reason says the latest ranking does not match the current storage volume
    ///     configuration, so running ranking again would fix it.
    /// </summary>
    public static bool IsLayoutMismatch(string? withheldReason) =>
        withheldReason is StorageVolumeMode.LayoutChangedReason or StorageVolumeMode.RankingPredatesLayoutReason;
}
