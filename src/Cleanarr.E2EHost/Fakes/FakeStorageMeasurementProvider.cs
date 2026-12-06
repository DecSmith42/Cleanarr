namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic <see cref="IStorageMeasurementProvider" /> used only by the E2E host. Returns a
///     fixed, caller-supplied measurement (or none) instead of measuring a real filesystem volume, or
///     throws the supplied exception to simulate a volume that cannot be measured. With
///     <c>reclaimedBytes</c>, free bytes rise by what it reports (capped at the total), so a scenario can show the space
///     a fake deletion frees; it reports zero until something is deleted, so the first reading is unchanged.
/// </summary>
public sealed class FakeStorageMeasurementProvider(
    StorageMeasurement? measurement,
    Exception? exception = null,
    Func<long>? reclaimedBytes = null)
    : IStorageMeasurementProvider
{
    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        if (exception is not null)
            return Task.FromException<StorageMeasurement?>(exception);

        if (measurement is null || reclaimedBytes is null)
            return Task.FromResult(measurement);

        var reclaimed = Math.Max(0, reclaimedBytes());

        if (reclaimed == 0)
            return Task.FromResult<StorageMeasurement?>(measurement);

        var free = Math.Min(measurement.TotalBytes, measurement.FreeBytes + reclaimed);

        return Task.FromResult<StorageMeasurement?>(measurement with
        {
            FreeBytes = free,
        });
    }
}
