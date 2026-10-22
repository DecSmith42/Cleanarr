namespace Cleanarr.Application.Storage;

/// <summary>Supplies the current free/total space measurement for the managed storage volume.</summary>
public interface IStorageMeasurementProvider
{
    /// <summary>
    ///     Returns the current measurement, or null when the storage volume could not currently be
    ///     measured. A null result must never be treated as "no free-space concern"; callers must report
    ///     it as an explicit unavailable outcome rather than falling back to a default measurement.
    ///     A configured volume that cannot be measured throws instead; callers withhold recommendations
    ///     for it as a failed measurement.
    /// </summary>
    Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default);
}
