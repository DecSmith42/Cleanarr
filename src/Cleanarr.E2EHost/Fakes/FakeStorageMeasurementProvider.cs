namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic <see cref="IStorageMeasurementProvider" /> used only by the E2E host. Returns a
///     fixed, caller-supplied measurement (or none) instead of measuring a real filesystem volume, or
///     throws the supplied exception to simulate a volume that cannot be measured.
/// </summary>
public sealed class FakeStorageMeasurementProvider(StorageMeasurement? measurement, Exception? exception = null)
    : IStorageMeasurementProvider
{
    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        exception is null
            ? Task.FromResult(measurement)
            : Task.FromException<StorageMeasurement?>(exception);
}
