namespace Cleanarr.Application.Deletion;

/// <summary>The library a deletion target belongs to, for <see cref="DeletionTargetKey" />.</summary>
internal enum DeletionLibrary
{
    Movies,
    Television,
}

/// <summary>
///     Identifies one deletion target for <see cref="DeletionTargetLocks" />: a Radarr movie, or a Sonarr series.
///     Every attempt on one Sonarr series shares its key, whatever part of the series it deletes.
/// </summary>
internal readonly record struct DeletionTargetKey(DeletionLibrary Library, int ManagerId)
{
    public static DeletionTargetKey For(DeletionMediaKind mediaKind, int managerId) =>
        mediaKind switch
        {
            DeletionMediaKind.Movie => new(DeletionLibrary.Movies, managerId),
            // A season attempt and a whole-series attempt of one series share the key (design README X5).
            DeletionMediaKind.Series or DeletionMediaKind.Season => new(DeletionLibrary.Television, managerId),
            _ => throw new ArgumentOutOfRangeException(nameof(mediaKind), mediaKind, "Unknown deletion media kind."),
        };
}

/// <summary>
///     The one in-process lock that serializes deletion attempts on the same target. <see cref="DeletionAuditor" />
///     takes it before revalidation and holds it until the attempt's final audit write, for every trigger. Attempts on
///     different targets never wait for each other. A wait longer than <see cref="WaitTimeout" /> throws
///     <see cref="DeletionTargetBusyException" />, so the attempt is refused with nothing sent.
/// </summary>
internal sealed class DeletionTargetLocks
{
    /// <summary>How long an attempt waits for another attempt on the same target before it is refused.</summary>
    public static readonly TimeSpan DefaultWaitTimeout = TimeSpan.FromSeconds(30);

    private readonly Dictionary<DeletionTargetKey, Entry> _entries = [];
    private readonly Lock _gate = new();

    public DeletionTargetLocks()
        : this(DefaultWaitTimeout) { }

    internal DeletionTargetLocks(TimeSpan waitTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(waitTimeout, TimeSpan.Zero);
        WaitTimeout = waitTimeout;
    }

    public TimeSpan WaitTimeout { get; }

    /// <summary>
    ///     Waits for the target's lock and returns a handle that releases it. Throws
    ///     <see cref="DeletionTargetBusyException" /> when the wait times out, and
    ///     <see cref="OperationCanceledException" /> when <paramref name="cancellationToken" /> is cancelled first.
    /// </summary>
    public async Task<IAsyncDisposable> AcquireAsync(DeletionTargetKey key, CancellationToken cancellationToken)
    {
        Entry entry;
        Task<bool>? wait = null;

        // The reference is counted, and the lock either taken or queued for, under one gate, so attempts on one target
        // get it in the order they arrive and the entry cannot be removed while anyone holds or waits on it.
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out entry!))
            {
                entry = new();
                _entries.Add(key, entry);
            }

            // With no other holder or waiter the lock is free, and it is taken without consulting the token, so an
            // uncontended attempt behaves as it did before the lock existed. Otherwise the wait is queued here; only
            // the waiting happens outside the gate.
            if (++entry.References > 1)
                wait = entry.Semaphore.WaitAsync(WaitTimeout, cancellationToken);
            else if (!entry.Semaphore.Wait(0))
            {
                entry.References--;

                throw new InvalidOperationException("An unreferenced deletion target lock was held.");
            }
        }

        var acquired = wait is null;

        try
        {
            if (wait is not null)
                acquired = await wait.ConfigureAwait(false);
        }
        finally
        {
            if (!acquired)
                Release(key, entry, false);
        }

        return acquired
            ? new Handle(this, key, entry)
            : throw new DeletionTargetBusyException();
    }

    /// <summary>The number of targets that are held or waited on. For tests.</summary>
    internal int TrackedTargetCount
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    private void Release(DeletionTargetKey key, Entry entry, bool held)
    {
        if (held)
            entry.Semaphore.Release();

        lock (_gate)
        {
            if (--entry.References > 0)
                return;

            _entries.Remove(key);
            entry.Semaphore.Dispose();
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int References { get; set; }
    }

    private sealed class Handle(DeletionTargetLocks owner, DeletionTargetKey key, Entry entry) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.Release(key, entry, true);

            return ValueTask.CompletedTask;
        }
    }
}
