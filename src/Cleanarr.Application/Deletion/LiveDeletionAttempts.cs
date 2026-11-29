using System.Collections.Concurrent;

namespace Cleanarr.Application.Deletion;

/// <summary>
///     The audit IDs of deletion attempts that are still running in this process. <see cref="DeletionAuditor" />
///     registers an attempt inside its target lock just before the pending audit write and removes it after the final
///     audit write, so a pending entry whose ID is not live belongs to an attempt that ended without recording its
///     outcome.
/// </summary>
internal interface ILiveDeletionAttempts
{
    /// <summary>Marks <paramref name="auditId" /> live until the returned handle is disposed.</summary>
    IDisposable Register(Guid auditId);

    /// <summary>A copy of the live audit IDs at the time of the call.</summary>
    IReadOnlySet<Guid> Snapshot();
}

/// <summary>Default in-process <see cref="ILiveDeletionAttempts" />.</summary>
internal sealed class LiveDeletionAttempts : ILiveDeletionAttempts
{
    private readonly ConcurrentDictionary<Guid, byte> _live = new();

    public IDisposable Register(Guid auditId)
    {
        if (!_live.TryAdd(auditId, 0))
            throw new InvalidOperationException($"Deletion attempt {auditId} is already registered as live.");

        return new Registration(this, auditId);
    }

    public IReadOnlySet<Guid> Snapshot() =>
        _live.Keys.ToHashSet();

    private sealed class Registration(LiveDeletionAttempts owner, Guid auditId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner._live.TryRemove(auditId, out _);
        }
    }
}
