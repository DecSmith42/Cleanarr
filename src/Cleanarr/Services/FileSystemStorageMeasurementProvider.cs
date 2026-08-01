namespace Cleanarr.Services;

public sealed class FileSystemStorageMeasurementProvider(string path) : IStorageMeasurementProvider
{
    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("The storage measurement path is not configured.");

        var root = Path.GetPathRoot(Path.GetFullPath(path));

        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("The storage measurement path does not resolve to a volume.");

        var drive = new DriveInfo(root);

        if (!drive.IsReady)
            throw new InvalidOperationException($"The configured storage volume '{root}' is not ready.");

        return Task.FromResult<StorageMeasurement?>(new()
        {
            FreeBytes = drive.AvailableFreeSpace,
            TotalBytes = drive.TotalSize,
            AsOfUtc = DateTimeOffset.UtcNow,
        });
    }
}
