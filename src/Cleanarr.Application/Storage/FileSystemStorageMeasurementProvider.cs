namespace Cleanarr.Application.Storage;

/// <summary>
///     Measures the storage volume that holds one configured media path through <see cref="StorageVolumeMeasurer" />,
///     which decides which volume holds the path and refuses the root mount where it cannot be the media volume. A
///     single path has no other volume to compare with, so the volume's identity is never requested. A volume that is
///     not ready throws, like every other failure.
/// </summary>
public sealed class FileSystemStorageMeasurementProvider(string path, IStorageVolumeSource volumes, IClock clock)
    : IStorageMeasurementProvider
{
    private readonly StorageVolumeMeasurer _measurer = new(volumes, clock);

    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var measurement = _measurer.MeasureWithoutIdentity(path);

        var space = measurement.Space ??
                    throw new InvalidOperationException("The storage volume holding the configured path is not ready.");

        return Task.FromResult<StorageMeasurement?>(new()
        {
            FreeBytes = space.FreeBytes,
            TotalBytes = space.TotalBytes,
            AsOfUtc = measurement.AsOfUtc,
        });
    }
}
