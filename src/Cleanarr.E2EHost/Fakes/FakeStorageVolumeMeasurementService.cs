using Cleanarr.Domain.Storage;

namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     One configured volume as <see cref="FakeStorageVolumeMeasurementService" /> reports it. <see cref="Identity" /> is
///     an opaque synthetic string: volumes with the same identity form one group, as volumes on one filesystem do.
///     <see cref="Age" /> is how long before the call the measurement is dated, so a test can make it stale.
/// </summary>
public sealed record FakeStorageVolume
{
    public required string Name { get; init; }

    public required StorageVolumeStatus Status { get; init; }

    /// <summary>Null exactly when <see cref="Status" /> is available.</summary>
    public StorageVolumeFailureCategory? FailureCategory { get; init; }

    public long? FreeBytes { get; init; }

    public long? TotalBytes { get; init; }

    public string? Identity { get; init; }

    public TimeSpan Age { get; init; }
}

/// <summary>
///     A deterministic <see cref="IStorageVolumeMeasurementService" /> used only by the E2E host in volume mode. It never
///     touches a filesystem: it reports caller-supplied volumes, dated by the host clock at call time (minus each
///     volume's <see cref="FakeStorageVolume.Age" />), so measurements stay fresh when a test advances the
///     <see cref="ScenarioClock" />. The set is built with <see cref="StorageVolumeMeasurementSet" />, which groups the
///     available volumes by identity exactly as for the real service.
/// </summary>
public sealed class FakeStorageVolumeMeasurementService(IClock clock, IReadOnlyList<FakeStorageVolume> volumes)
    : IStorageVolumeMeasurementService
{
    private IReadOnlyList<FakeStorageVolume> _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
    private readonly Lock _gate = new();
    private int _callCount;

    /// <summary>The volumes the next call reports. A test may replace them while the host runs.</summary>
    public IReadOnlyList<FakeStorageVolume> Volumes
    {
        get => Volatile.Read(ref _volumes);
        set => Volatile.Write(ref _volumes, value ?? throw new ArgumentNullException(nameof(value)));
    }

    /// <summary>How many times the set has been measured.</summary>
    public int CallCount => Volatile.Read(ref _callCount);

    /// <summary>
    ///     Reports volume <paramref name="name" /> as failed from the next call on, with no figures or identity, so it
    ///     forms no group.
    /// </summary>
    public void FailVolume(
        string name,
        StorageVolumeFailureCategory category = StorageVolumeFailureCategory.MeasurementFailed) =>
        Update(name,
            volume => volume with
            {
                Status = StorageVolumeStatus.Failed,
                FailureCategory = category,
                FreeBytes = null,
                TotalBytes = null,
                Identity = null,
            });

    /// <summary>
    ///     Gives volume <paramref name="name" /> another identity from the next call on: a unique one splits it from its
    ///     group, and another volume's joins it to that volume's group.
    /// </summary>
    public void SetIdentity(string name, string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        Update(name, volume => volume with { Identity = identity });
    }

    /// <summary>Replaces volume <paramref name="name" /> with what <paramref name="change" /> returns, atomically.</summary>
    public void Update(string name, Func<FakeStorageVolume, FakeStorageVolume> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_gate)
        {
            var volumes = Volumes;

            if (volumes.All(volume => volume.Name != name))
                throw new InvalidOperationException($"Synthetic storage volume {name} does not exist.");

            Volumes =
            [
                .. volumes.Select(volume => volume.Name == name
                    ? change(volume)
                    : volume),
            ];
        }
    }

    public Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _callCount);

        var now = clock.UtcNow;

        var entries = Volumes.Select(volume => new StorageVolumeMeasurementEntry
        {
            Name = StorageVolumeName.Create(volume.Name),
            Status = volume.Status,
            FailureCategory = volume.FailureCategory,
            FreeBytes = volume.FreeBytes,
            TotalBytes = volume.TotalBytes,
            AsOfUtc = volume.FreeBytes is null && volume.TotalBytes is null
                ? null
                : now - volume.Age,
            Identity = volume.Identity,
        });

        return Task.FromResult(new StorageVolumeMeasurementSet(entries));
    }
}
