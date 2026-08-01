namespace Cleanarr.Application.Storage;

/// <summary>
///     A safe default <see cref="IStorageMeasurementProvider" /> used until the host wires a real storage
///     measurement source. It always reports the volume as currently unmeasurable (null), which callers
///     must treat as "no recommendation set can be produced", never as "no free-space concern". This keeps
///     the ranking workflow functional and safe before storage measurement is configured.
/// </summary>
public sealed class NullStorageMeasurementProvider : IStorageMeasurementProvider
{
    public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<StorageMeasurement?>(null);
}
