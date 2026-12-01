namespace Cleanarr.Application.Storage;

/// <summary>
///     Thrown when a configured path is only on the root mount where the root cannot be the media volume, as in a
///     container. An <see cref="InvalidOperationException" />, so it stays a classified measurement failure.
/// </summary>
public sealed class StorageVolumeNotMountedException()
    : InvalidOperationException("The configured storage path is not on a mounted volume.");

/// <summary>
///     Thrown by the single-path providers when the volume that holds the configured path reports that it is not ready.
///     An <see cref="InvalidOperationException" />, so it stays a classified measurement failure.
/// </summary>
public sealed class StorageVolumeNotReadyException()
    : InvalidOperationException("The storage volume holding the configured path is not ready.");

/// <summary>
///     The fixed failure text for storage measurements. An exception message is never persisted, because .NET can put the
///     configured path in it; the text is chosen from a <see cref="StorageVolumeFailureCategory" /> instead. Per-volume
///     text names the volume label only, which startup validation limits to lowercase letters, digits, and underscores.
/// </summary>
public static class StorageVolumeFailures
{
    /// <summary>The category of a classified measurement exception. Anything unrecognised is a measurement failure.</summary>
    public static StorageVolumeFailureCategory Categorize(Exception exception) =>
        exception switch
        {
            StorageVolumeNotMountedException => StorageVolumeFailureCategory.NotMounted,
            StorageVolumeNotReadyException => StorageVolumeFailureCategory.NotReady,
            TimeoutException => StorageVolumeFailureCategory.TimedOut,
            _ => StorageVolumeFailureCategory.MeasurementFailed,
        };

    /// <summary>The fixed text for the single legacy movie <see cref="StorageSourceNames.Storage" /> failure.</summary>
    public static string LegacyMessage(StorageVolumeFailureCategory category) =>
        category switch
        {
            StorageVolumeFailureCategory.NotMounted => "The configured storage path is not on a mounted volume.",
            StorageVolumeFailureCategory.NotReady => "The configured storage volume is not ready.",
            _ => "The configured storage volume could not be measured.",
        };

    /// <summary>The fixed text for one volume's <see cref="StorageSourceNames.Storage" /> failure in volume mode.</summary>
    public static string VolumeMessage(StorageVolumeName volume, StorageVolumeFailureCategory category)
    {
        ArgumentNullException.ThrowIfNull(volume);

        var name = volume.Value;

        return category switch
        {
            StorageVolumeFailureCategory.NotReady => $"Storage volume '{name}' is not ready.",
            StorageVolumeFailureCategory.NotMounted => $"Storage volume '{name}' is not on a mounted volume.",
            StorageVolumeFailureCategory.IdentityUnknown =>
                $"Storage volume '{name}' has an unknown identity, so it cannot be told apart from other volumes.",
            StorageVolumeFailureCategory.TimedOut =>
                $"Storage volume '{name}' did not respond within the measurement timeout.",
            StorageVolumeFailureCategory.Stale => $"Storage volume '{name}' has a measurement that is too old to use.",
            StorageVolumeFailureCategory.Invalid => $"Storage volume '{name}' reported an invalid measurement.",
            _ => $"Storage volume '{name}' could not be measured.",
        };
    }
}
