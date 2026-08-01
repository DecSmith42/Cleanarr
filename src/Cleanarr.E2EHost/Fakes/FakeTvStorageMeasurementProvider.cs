namespace Cleanarr.E2EHost.Fakes;

public sealed class FakeTvStorageMeasurementProvider(StorageMeasurement? measurement) : ITvStorageMeasurementProvider
{
    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(measurement);
    }
}
