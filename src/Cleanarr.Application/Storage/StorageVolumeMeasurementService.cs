namespace Cleanarr.Application.Storage;

/// <summary>Takes one live measurement of every configured storage volume.</summary>
public interface IStorageVolumeMeasurementService
{
    /// <summary>
    ///     Measures every configured volume once and groups the available ones by identity. Never cached: every call
    ///     measures again. A volume that cannot be measured is reported with its status and failure category; it never
    ///     fails the call. Only cancellation by the caller propagates.
    /// </summary>
    Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default);
}

/// <summary>
///     Measures each configured volume once, sequentially in name order, through <see cref="StorageVolumeMeasurer" />,
///     and builds the volume groups of the set (design 07 section 6.5). Staleness is left to each library, whose
///     thresholds differ.
///     <list type="bullet">
///         <item>
///             Each measurement runs on the thread pool with the layout's per-volume timeout, so a hung network mount
///             cannot hang a page or a run. A timed-out volume is <see cref="StorageVolumeStatus.Failed" /> with
///             <see cref="StorageVolumeFailureCategory.TimedOut" />. The abandoned call may stay blocked in the kernel; while
///             it is, that volume is reported as timed out again without starting another call, so at most one blocked
///             call exists per volume, and the abandonment is logged once.
///         </item>
///         <item>
///             A classified exception is <see cref="StorageVolumeStatus.Failed" />, a volume that is not ready is
///             <see cref="StorageVolumeStatus.Unavailable" />, and a future-dated measurement or one with more free than
///             total bytes is <see cref="StorageVolumeStatus.Invalid" />. With more than one volume configured, an
///             available volume with no identity is <see cref="StorageVolumeStatus.IdentityUnknown" />.
///         </item>
///         <item>
///             Logs name the volume label and the failure category only, never a path or an exception message.
///         </item>
///     </list>
/// </summary>
public sealed class StorageVolumeMeasurementService(
    StorageLayout layout,
    IStorageVolumeSource volumes,
    IClock clock,
    ILogger<StorageVolumeMeasurementService> logger
) : IStorageVolumeMeasurementService
{
    private readonly ConcurrentDictionary<StorageVolumeName, Task> _abandoned = new();
    private readonly StorageVolumeMeasurer _measurer = new(volumes, clock);

    public async Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default)
    {
        var entries = new List<StorageVolumeMeasurementEntry>(layout.Volumes.Count);

        foreach (var volume in layout.Volumes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entry = await MeasureVolumeAsync(volume, cancellationToken)
                .ConfigureAwait(false);

            if (entry.FailureCategory is { } category)
                logger.LogWarning("Storage volume {Volume} is withheld: {Category}.", volume.Name.Value, category);

            entries.Add(entry);
        }

        if (layout.Volumes.Count > 1)
            entries =
            [
                .. entries.Select(entry => entry is { Status: StorageVolumeStatus.Available, Identity: null }
                    ? Withheld(entry.Name,
                        StorageVolumeStatus.IdentityUnknown,
                        StorageVolumeFailureCategory.IdentityUnknown) with
                    {
                        FreeBytes = entry.FreeBytes,
                        TotalBytes = entry.TotalBytes,
                        AsOfUtc = entry.AsOfUtc,
                    }
                    : entry),
            ];

        return new(entries);
    }

    private async Task<StorageVolumeMeasurementEntry> MeasureVolumeAsync(
        StorageVolume volume,
        CancellationToken cancellationToken)
    {
        // A call abandoned by an earlier timeout that is still blocked: report it again rather than pile up threads.
        if (_abandoned.TryGetValue(volume.Name, out var pending))
        {
            if (!pending.IsCompleted)
                return Withheld(volume.Name, StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut);

            _abandoned.TryRemove(new(volume.Name, pending));
        }

        var measurement = Task.Run(() => _measurer.Measure(volume.Path), CancellationToken.None);

        StorageVolumeMeasurement result;

        try
        {
            result = await measurement
                .WaitAsync(layout.MeasurementTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A call that finished just as the wait expired is not blocked, so only an unfinished one is remembered.
            if (!measurement.IsCompleted)
                Abandon(volume.Name, measurement);

            return Withheld(volume.Name, StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!measurement.IsCompleted)
                Abandon(volume.Name, measurement);

            throw;
        }
        catch (Exception ex) when (StorageMeasurementFailure.IsMeasurementFailure(ex))
        {
            return Withheld(volume.Name, StorageVolumeStatus.Failed, StorageVolumeFailures.Categorize(ex));
        }

        if (result.Space is not { } space)
            return Withheld(volume.Name, StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady);

        if (space.FreeBytes < 0 ||
            space.TotalBytes < 0 ||
            space.FreeBytes > space.TotalBytes ||
            result.AsOfUtc > clock.UtcNow)
            return Withheld(volume.Name, StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid) with
            {
                FreeBytes = space.FreeBytes,
                TotalBytes = space.TotalBytes,
                AsOfUtc = result.AsOfUtc,
            };

        return new()
        {
            Name = volume.Name,
            Status = StorageVolumeStatus.Available,
            FreeBytes = space.FreeBytes,
            TotalBytes = space.TotalBytes,
            AsOfUtc = result.AsOfUtc,
            Identity = result.Identity,
        };
    }

    private void Abandon(StorageVolumeName name, Task measurement)
    {
        _abandoned[name] = measurement;
        logger.LogWarning("Storage volume {Volume} did not respond; its measurement call was abandoned.", name.Value);

        // Observe the eventual outcome so an abandoned call's exception is never unobserved.
        _ = measurement.ContinueWith(static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static StorageVolumeMeasurementEntry Withheld(
        StorageVolumeName name,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category) =>
        new()
        {
            Name = name,
            Status = status,
            FailureCategory = category,
        };
}

/// <summary>
///     The fallback for a host that registers no real measurement service, such as a legacy-mode host, where nothing
///     calls it. It fails closed: every configured volume is reported as <see cref="StorageVolumeStatus.Failed" />, so no
///     group forms and nothing is recommended.
/// </summary>
public sealed class UnconfiguredStorageVolumeMeasurementService(StorageLayout layout) : IStorageVolumeMeasurementService
{
    public Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(new StorageVolumeMeasurementSet(layout.Volumes.Select(volume =>
            new StorageVolumeMeasurementEntry
            {
                Name = volume.Name,
                Status = StorageVolumeStatus.Failed,
                FailureCategory = StorageVolumeFailureCategory.MeasurementFailed,
            })));
    }
}
