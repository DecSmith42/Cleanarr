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
///             <see cref="StorageVolumeFailureCategory.TimedOut" />. At most one call per volume runs at a time:
///             concurrent callers, such as two pages loading at once, wait on the same call. A call that timed out may
///             stay blocked in the kernel; while it is, that volume is reported as timed out again without starting
///             another call, and the abandonment is logged once.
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
    private readonly ConcurrentDictionary<StorageVolumeName, Lazy<InFlightMeasurement>> _inFlight = new();
    private readonly StorageVolumeMeasurer _measurer = new(volumes, clock);

    /// <summary>
    ///     Runs the per-volume timeout. Tests replace it so a timeout expires when they choose, never by racing the
    ///     wall clock.
    /// </summary>
    internal TimeProvider TimeoutProvider { get; init; } = TimeProvider.System;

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
        var (entry, flight) = Join(volume);

        // A call abandoned by an earlier timeout that is still blocked: report it again rather than pile up threads.
        if (flight.IsAbandoned)
            return Withheld(volume.Name, StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut);

        StorageVolumeMeasurement result;

        try
        {
            result = await flight
                .Task
                .WaitAsync(layout.MeasurementTimeout, TimeoutProvider, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A call that finished just as the wait expired is not blocked, so only an unfinished one stays abandoned.
            if (!flight.Task.IsCompleted && flight.Abandon())
                logger.LogWarning("Storage volume {Volume} did not respond; its measurement call was abandoned.",
                    volume.Name.Value);

            return Withheld(volume.Name, StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The call keeps running for any other caller; a later call that finds it finished starts afresh.
            throw;
        }
        catch (Exception ex) when (StorageMeasurementFailure.IsMeasurementFailure(ex))
        {
            _inFlight.TryRemove(new(volume.Name, entry));

            return Withheld(volume.Name, StorageVolumeStatus.Failed, StorageVolumeFailures.Categorize(ex));
        }

        _inFlight.TryRemove(new(volume.Name, entry));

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

    /// <summary>
    ///     Returns the volume's running call, starting one when there is none. A call that already finished is never
    ///     reused, so every measurement set gets a fresh reading. The <see cref="Lazy{T}" /> makes sure only the winning
    ///     entry starts a call when callers race.
    /// </summary>
    private (Lazy<InFlightMeasurement> Entry, InFlightMeasurement Flight) Join(StorageVolume volume)
    {
        while (true)
        {
            var started = false;

            var entry = _inFlight.GetOrAdd(volume.Name,
                _ => new Lazy<InFlightMeasurement>(() =>
                    {
                        started = true;

                        return Start(volume.Path);
                    },
                    LazyThreadSafetyMode.ExecutionAndPublication));

            var flight = entry.Value;

            // A call this caller just started is always used, even when it finished at once.
            if (started || !flight.Task.IsCompleted)
                return (entry, flight);

            _inFlight.TryRemove(new(volume.Name, entry));
        }
    }

    private InFlightMeasurement Start(string path)
    {
        var task = Task.Run(() => _measurer.Measure(path), CancellationToken.None);

        // Observe the eventual outcome so a call nobody awaits any more never leaves an unobserved exception.
        _ = task.ContinueWith(static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return new(task);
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

    /// <summary>One running measurement call, shared by every caller that measures the volume while it runs.</summary>
    private sealed class InFlightMeasurement(Task<StorageVolumeMeasurement> task)
    {
        private int _abandoned;

        public Task<StorageVolumeMeasurement> Task { get; } = task;

        /// <summary>True once a caller's wait timed out while the call was still running.</summary>
        public bool IsAbandoned => Volatile.Read(ref _abandoned) == 1;

        /// <summary>Marks the call abandoned; true only for the first caller to do so.</summary>
        public bool Abandon() =>
            Interlocked.Exchange(ref _abandoned, 1) == 0;
    }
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
