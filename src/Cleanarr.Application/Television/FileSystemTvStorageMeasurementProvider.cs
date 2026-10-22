namespace Cleanarr.Application.Television;

/// <summary>
///     Measures the volume holding the TV library's own storage path. It shares no path or fallback with the movie
///     storage provider.
/// </summary>
public sealed class FileSystemTvStorageMeasurementProvider(string path, IStorageVolumeSource volumes, IClock clock)
    : ITvStorageMeasurementProvider
{
    private readonly FileSystemStorageMeasurementProvider _provider = new(path, volumes, clock);

    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        _provider.GetCurrentAsync(cancellationToken);
}
