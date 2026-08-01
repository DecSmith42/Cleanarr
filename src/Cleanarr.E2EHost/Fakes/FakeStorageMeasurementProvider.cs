namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic <see cref="IStorageMeasurementProvider" /> used only by the E2E host. Returns a
///     fixed, caller-supplied measurement (or none) instead of measuring a real filesystem volume.
/// </summary>
public sealed class FakeStorageMeasurementProvider(StorageMeasurement? measurement) : IStorageMeasurementProvider
{
    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(measurement);
}
