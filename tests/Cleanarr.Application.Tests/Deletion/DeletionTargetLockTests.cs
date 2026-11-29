using Cleanarr.Application.Deletion;
using Cleanarr.Application.DependencyInjection;
using Cleanarr.Application.Protection;
using Cleanarr.Domain.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     The per-target lock and live-attempt set that <see cref="DeletionAuditor" /> holds around every attempt.
/// </summary>
public sealed class DeletionTargetLockTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    private readonly LiveDeletionAttempts _live = new();
    private readonly MemoryDeletionAuditStore _store = new();
    private int _deleteRequests;

    [Fact]
    public async Task SameTarget_SecondAttemptRevalidatesOnlyAfterTheFirstHasRecordedItsOutcome()
    {
        var locks = new DeletionTargetLocks(Generous);
        var events = new List<string>();
        var firstRevalidating = Signal();
        var releaseFirst = Signal();
        var secondRevalidated = false;

        var first = Auditor(locks)
            .ExecuteAsync(Movie(42),
                async () =>
                {
                    firstRevalidating.TrySetResult();
                    await releaseFirst.Task;
                },
                () =>
                {
                    Record(events, "first deleted");

                    return DeleteAsync();
                },
                CancellationToken.None);

        await firstRevalidating.Task.WaitAsync(Generous);

        // The record is gone by the time the second attempt revalidates, as it would be after the first DELETE.
        var second = Auditor(locks)
            .ExecuteAsync(Movie(42),
                () =>
                {
                    secondRevalidated = true;
                    Record(events, "second revalidated");

                    throw new DeletionIdentityChangedException("Radarr movie #42 no longer exists.");
                },
                DeleteAsync,
                CancellationToken.None);

        await Task.Delay(TimeSpan.FromMilliseconds(200));
        Assert.False(secondRevalidated);
        Assert.False(second.IsCompleted);

        releaseFirst.TrySetResult();
        await first.WaitAsync(Generous);
        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => second.WaitAsync(Generous));

        Assert.Equal(["first deleted", "second revalidated"], events);
        Assert.Equal(1, _deleteRequests);
        Assert.Equal([DeletionAuditOutcome.Deleted, DeletionAuditOutcome.IdentityChanged],
            _store.Entries.Select(entry => entry.Outcome));
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Fact]
    public async Task SameTarget_WaitPastTheTimeout_IsRefusedAsBusyWithNothingSent()
    {
        var locks = new DeletionTargetLocks(TimeSpan.FromMilliseconds(100));
        var firstRevalidating = Signal();
        var releaseFirst = Signal();
        var secondRevalidated = false;

        var first = Auditor(locks)
            .ExecuteAsync(Movie(42),
                async () =>
                {
                    firstRevalidating.TrySetResult();
                    await releaseFirst.Task;
                },
                DeleteAsync,
                CancellationToken.None);

        await firstRevalidating.Task.WaitAsync(Generous);

        var busy = await Assert.ThrowsAsync<DeletionTargetBusyException>(() => Auditor(locks)
            .ExecuteAsync(Movie(42),
                () =>
                {
                    secondRevalidated = true;

                    return Task.CompletedTask;
                },
                DeleteAsync,
                CancellationToken.None));

        Assert.IsAssignableFrom<DeletionRefusedException>(busy);
        Assert.Equal([DeletionTargetBusyException.BusyReason], busy.Reasons);
        Assert.False(secondRevalidated);
        Assert.Equal(0, _deleteRequests);

        var refused = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, refused.Outcome);
        Assert.Equal([DeletionTargetBusyException.BusyReason], refused.RefusalReasons);
        Assert.False(refused.DeleteRequestSent);
        Assert.Equal(42, refused.ManagerId);

        releaseFirst.TrySetResult();
        await first.WaitAsync(Generous);
        Assert.Equal(1, _deleteRequests);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Theory]
    [InlineData(DeletionMediaKind.Movie, 43)]
    [InlineData(DeletionMediaKind.Series, 42)]
    public async Task DifferentTargets_AreNotSerialized(DeletionMediaKind otherKind, int otherManagerId)
    {
        var locks = new DeletionTargetLocks(Generous);
        var firstRevalidating = Signal();
        var releaseFirst = Signal();

        var first = Auditor(locks)
            .ExecuteAsync(Movie(42),
                async () =>
                {
                    firstRevalidating.TrySetResult();
                    await releaseFirst.Task;
                },
                DeleteAsync,
                CancellationToken.None);

        await firstRevalidating.Task.WaitAsync(Generous);

        // A Sonarr series and a Radarr movie with the same manager ID are different targets.
        await Auditor(locks)
            .ExecuteAsync(new(otherKind, otherManagerId, DeletionTrigger.SingleRow), Pass, DeleteAsync, CancellationToken.None)
            .WaitAsync(Generous);

        Assert.False(first.IsCompleted);
        Assert.Equal(1, _deleteRequests);

        releaseFirst.TrySetResult();
        await first.WaitAsync(Generous);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Fact]
    public async Task EveryStoppedAttempt_ReleasesTheLock()
    {
        var locks = new DeletionTargetLocks(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAsync<DeletionRefusedException>(() => Auditor(locks)
            .ExecuteAsync(Movie(42), () => throw new DeletionRefusedException(["vetoed"]), DeleteAsync, CancellationToken.None));

        _store.AddFailure = entry => entry.Outcome == DeletionAuditOutcome.Pending
            ? new IOException("disk full")
            : null;

        await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => Auditor(locks)
            .ExecuteAsync(Movie(42), Pass, DeleteAsync, CancellationToken.None));

        _store.AddFailure = _ => null;

        await Assert.ThrowsAsync<HttpRequestException>(() => Auditor(locks)
            .ExecuteAsync(Movie(42), Pass, () => throw new HttpRequestException("unreachable"), CancellationToken.None));

        // A Busy refusal here would mean an earlier attempt still held the lock.
        await Auditor(locks)
            .ExecuteAsync(Movie(42), Pass, DeleteAsync, CancellationToken.None);

        Assert.Equal(1, _deleteRequests);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Fact]
    public async Task CancelledWhileWaiting_IsAuditedAsCancelledAndLeavesTheHolderUnaffected()
    {
        var locks = new DeletionTargetLocks(Generous);
        var firstRevalidating = Signal();
        var releaseFirst = Signal();

        var first = Auditor(locks)
            .ExecuteAsync(Movie(42),
                async () =>
                {
                    firstRevalidating.TrySetResult();
                    await releaseFirst.Task;
                },
                DeleteAsync,
                CancellationToken.None);

        await firstRevalidating.Task.WaitAsync(Generous);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Auditor(locks)
            .ExecuteAsync(Movie(42), Pass, DeleteAsync, cancellation.Token));

        var cancelled = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, cancelled.Outcome);
        Assert.Equal(DeletionFailureCategory.Cancelled, cancelled.FailureCategory);
        Assert.False(cancelled.DeleteRequestSent);

        releaseFirst.TrySetResult();
        await first.WaitAsync(Generous);
        Assert.Equal(1, _deleteRequests);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Fact]
    public async Task LiveAttempt_IsRegisteredFromBeforeThePendingWriteUntilAfterTheOutcomeWrite()
    {
        IReadOnlySet<Guid>? liveWhileRevalidating = null;
        IReadOnlySet<Guid>? liveWhileDeleting = null;
        IReadOnlySet<Guid>? liveDuringPendingWrite = null;
        IReadOnlySet<Guid>? liveDuringOutcomeWrite = null;

        _store.AddFailure = entry =>
        {
            if (entry.Outcome == DeletionAuditOutcome.Pending)
                liveDuringPendingWrite = _live.Snapshot();

            return null;
        };

        _store.OnComplete = () => liveDuringOutcomeWrite = _live.Snapshot();

        await Auditor()
            .ExecuteAsync(Movie(42),
                () =>
                {
                    liveWhileRevalidating = _live.Snapshot();

                    return Task.CompletedTask;
                },
                () =>
                {
                    liveWhileDeleting = _live.Snapshot();

                    return DeleteAsync();
                },
                CancellationToken.None);

        var id = _store
            .Single()
            .Id;

        Assert.Empty(liveWhileRevalidating!);
        Assert.Equal([id], liveDuringPendingWrite!);
        Assert.Equal([id], liveWhileDeleting!);
        Assert.Equal([id], liveDuringOutcomeWrite!);
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task LiveAttempt_IsRemovedWhenThePendingWriteFails()
    {
        _store.AddFailure = entry => entry.Outcome == DeletionAuditOutcome.Pending
            ? new IOException("disk full")
            : null;

        await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => Auditor()
            .ExecuteAsync(Movie(42), Pass, DeleteAsync, CancellationToken.None));

        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task LiveAttempt_IsNeverRegisteredForARefusedAttempt()
    {
        IReadOnlySet<Guid>? liveWhileRecording = null;

        _store.AddFailure = _ =>
        {
            liveWhileRecording = _live.Snapshot();

            return null;
        };

        await Assert.ThrowsAsync<DeletionRefusedException>(() => Auditor()
            .ExecuteAsync(Movie(42), () => throw new DeletionRefusedException(["vetoed"]), DeleteAsync, CancellationToken.None));

        Assert.Empty(liveWhileRecording!);
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public void Registration_ServesOneLockAndOneLiveSetToEveryScope()
    {
        using var provider = new ServiceCollection()
            .AddCleanarrApplication()
            .BuildServiceProvider();

        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        Assert.Same(first.ServiceProvider.GetRequiredService<DeletionTargetLocks>(),
            second.ServiceProvider.GetRequiredService<DeletionTargetLocks>());

        Assert.Same(first.ServiceProvider.GetRequiredService<ILiveDeletionAttempts>(),
            second.ServiceProvider.GetRequiredService<ILiveDeletionAttempts>());
    }

    [Fact]
    public void Registration_WithoutASessionGate_FailsToResolveTheAuditor()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IDeletionAuditStore>(_store)
            .AddCleanarrApplication()
            .BuildServiceProvider();

        using var scope = provider.CreateScope();

        var failure = Assert.Throws<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<DeletionAuditor>());

        Assert.Contains(nameof(IDeletionSessionGate), failure.Message);
    }

    [Fact]
    public async Task Locks_GrantASharedTargetInTheOrderAttemptsArrive()
    {
        var locks = new DeletionTargetLocks(Generous);
        var key = DeletionTargetKey.For(DeletionMediaKind.Movie, 42);
        var order = new List<string>();
        var holder = await locks.AcquireAsync(key, CancellationToken.None);

        async Task WaitAsync(string name)
        {
            await using var handle = await locks.AcquireAsync(key, CancellationToken.None);
            Record(order, name);
        }

        var second = WaitAsync("second");
        var third = WaitAsync("third");

        await holder.DisposeAsync();
        await Task.WhenAll(second, third).WaitAsync(Generous);

        Assert.Equal(["second", "third"], order);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Fact]
    public void Locks_RejectANonPositiveWaitTimeout()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeletionTargetLocks(TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(30), new DeletionTargetLocks().WaitTimeout);
    }

    private DeletionAuditor Auditor(DeletionTargetLocks? locks = null) =>
        new(_store,
            new AllowingDeletionSessionGate(),
            locks ?? new DeletionTargetLocks(Generous),
            _live,
            new FrozenClock(Now),
            NullLogger<DeletionAuditor>.Instance);

    private static DeletionAuditContext Movie(int radarrId) =>
        new(DeletionMediaKind.Movie, radarrId, DeletionTrigger.SingleRow)
        {
            TmdbId = 603,
        };

    private static TaskCompletionSource Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void Record(List<string> events, string value)
    {
        lock (events)
            events.Add(value);
    }

    private static Task Pass() =>
        Task.CompletedTask;

    private Task DeleteAsync()
    {
        Interlocked.Increment(ref _deleteRequests);

        return Task.CompletedTask;
    }
}
