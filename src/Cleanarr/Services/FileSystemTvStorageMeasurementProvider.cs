namespace Cleanarr.Services;

public sealed class FileSystemTvStorageMeasurementProvider(string path) : ITvStorageMeasurementProvider
{
    private readonly FileSystemStorageMeasurementProvider _provider = new(path);

    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        _provider.GetCurrentAsync(cancellationToken);
}
