using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Time;
using Microsoft.Extensions.Logging.Abstractions;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     Design 08 section 16.2, automated auditor path: <see cref="DeletionAuditor.ExecuteAutomatedAsync" /> returns a
///     result and never throws for a stopped attempt, never asks the session gate, runs the lease after revalidation and
///     before the pending entry, and reports a DELETE as sent only once the delegate ran.
/// </summary>
public sealed class DeletionAuditorAutomatedTests
{
    private readonly MemoryAutomationControlStore _control = new();
    private readonly LiveDeletionAttempts _live = new();
    private readonly AutomationRunControl _runControl = new();
    private readonly Guid _runId = Guid.NewGuid();
    private readonly FakeAutomationSource _source = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly MemoryDeletionAuditStore _store = new();
    private int _gateCalls;

    public DeletionAuditorAutomatedTests()
    {
        _source.Policy = DryRunPolicy() with
        {
            Mode = AutomationMode.Execute,
        };

        _source.UseRun(CleanRun());
    }

    [Fact]
    public async Task ADeletion_RunsTheLeaseBetweenRevalidationAndThePendingEntry_AndNeverTheSessionGate()
    {
        var lease = await LeaseForAsync(Movie(1));
        var order = new List<string>();

        var result = await Auditor()
            .ExecuteAutomatedAsync(Context(lease, 1),
                lease,
                token =>
                {
                    Assert.Equal(lease.StopToken, token);
                    Assert.Empty(_store.Entries);
                    order.Add("revalidate");

                    return Task.CompletedTask;
                },
                () =>
                {
                    // The pending entry is saved and live before the DELETE.
                    var pending = _store.Single();
                    Assert.Equal(DeletionAuditOutcome.Pending, pending.Outcome);
                    Assert.Contains(pending.Id, _live.Snapshot());
                    order.Add("delete");

                    return Task.CompletedTask;
                });

        Assert.Equal(["revalidate", "delete"], order);
        Assert.Null(result.Error);
        Assert.True(result.DeleteRequestSent);
        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(0, _gateCalls);

        var entry = _store.Single();
        Assert.Equal(result.AuditId, entry.Id);
        Assert.Equal(DeletionTrigger.Automated, entry.Trigger);
        Assert.Equal(_runId, entry.AutomationRunId);
        Assert.Equal(1, entry.AutomationPolicyVersion);
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task ALeaseRefusal_IsAuditedRefusedWithNothingSentAndReturned()
    {
        var lease = await LeaseForAsync(Movie(1));
        var deletes = 0;

        var result = await Auditor()
            .ExecuteAutomatedAsync(Context(lease, 1),
                lease,
                _ => _control.SetPausedAsync(true, Now),
                () =>
                {
                    deletes++;

                    return Task.CompletedTask;
                });

        Assert.IsType<DeletionRefusedException>(result.Error);
        Assert.False(result.DeleteRequestSent);
        Assert.Equal(DeletionAuditOutcome.Refused, result.Outcome);
        Assert.Equal(0, deletes);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
        Assert.False(entry.DeleteRequestSent);
        Assert.Equal([AutomationRunLease.PausedReason], entry.RefusalReasons);
        Assert.Equal(AutomationStopReason.KillSwitch, lease.TakeLastRefusal()?.StopReason);
        Assert.Null(lease.TakeLastRefusal());
    }

    [Fact]
    public async Task ADeleteTimeoutDuringAStop_IsSentAndATimeoutNotACancellation()
    {
        var lease = await LeaseForAsync(Movie(1));

        var result = await Auditor()
            .ExecuteAutomatedAsync(Context(lease, 1),
                lease,
                _ => Task.CompletedTask,
                async () =>
                {
                    await _stop.CancelAsync();

                    throw new TaskCanceledException("Synthetic timeout.", new TimeoutException());
                });

        Assert.IsType<TaskCanceledException>(result.Error);
        Assert.True(result.DeleteRequestSent);
        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);

        var entry = _store.Single();
        Assert.Equal(DeletionFailureCategory.Timeout, entry.FailureCategory);
        Assert.True(entry.DeleteRequestSent);
    }

    [Fact]
    public async Task AGateCallWithoutACheckedItem_IsRefused()
    {
        // The lease's current item is movie 1; an attempt on movie 2 does not match it.
        var lease = await LeaseForAsync(Movie(1));

        var result = await Auditor()
            .ExecuteAutomatedAsync(Context(lease, 2), lease, _ => Task.CompletedTask, () => Task.CompletedTask);

        Assert.IsType<DeletionRefusedException>(result.Error);
        Assert.False(result.DeleteRequestSent);
        Assert.Equal([AutomationRunLease.WrongTargetReason], _store.Single().RefusalReasons);
    }

    [Fact]
    public async Task OneCheckedItem_PassesTheGateOnce()
    {
        var lease = await LeaseForAsync(Movie(1));
        var auditor = Auditor();

        var first = await auditor.ExecuteAutomatedAsync(Context(lease, 1),
            lease,
            _ => Task.CompletedTask,
            () => Task.CompletedTask);

        var second = await auditor.ExecuteAutomatedAsync(Context(lease, 1),
            lease,
            _ => Task.CompletedTask,
            () => Task.CompletedTask);

        Assert.Null(first.Error);
        Assert.IsType<DeletionRefusedException>(second.Error);
        Assert.False(second.DeleteRequestSent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLeaseRefusesPastItsOwnItemOrByteLimit(bool bytes)
    {
        // The planner normally cuts the plan first; the lease is the second line.
        _source.Policy = _source.Policy with
        {
            Limits = bytes
                ? _source.Policy.Limits with { MaxBytesPerRun = 5 * GiB }
                : _source.Policy.Limits with { MaxItemsPerRun = 1 },
        };

        var lease = await LeaseForAsync(Movie(1));

        var first = await Auditor()
            .ExecuteAutomatedAsync(Context(lease, 1), lease, _ => Task.CompletedTask, () => Task.CompletedTask);

        Assert.Null(first.Error);

        var refusal = await lease.CheckItemAsync(Movie(2));

        Assert.Equal(AutomationLeaseRefusalScope.Run, refusal?.Scope);
        Assert.Equal(bytes
                ? AutomationStopReason.MaxBytesReached
                : AutomationStopReason.MaxItemsReached,
            refusal?.StopReason);
    }

    [Fact]
    public async Task AStopRequestDuringRevalidation_IsRefusedAtTheGate()
    {
        var lease = await LeaseForAsync(Movie(1));
        using var registration = _runControl.Register(AutomationLibrary.Movies, _runId, _stop);

        var result = await Auditor()
            .ExecuteAutomatedAsync(Context(lease, 1),
                lease,
                _ =>
                {
                    _runControl.RequestStop(null, AutomationStopReason.PolicyChanged);

                    return Task.CompletedTask;
                },
                () => Task.CompletedTask);

        Assert.IsType<DeletionRefusedException>(result.Error);
        Assert.False(result.DeleteRequestSent);
        Assert.Equal(AutomationStopReason.PolicyChanged, lease.TakeLastRefusal()?.StopReason);
    }

    [Fact]
    public async Task AContextOfAnotherRunOrASeason_IsRejectedBeforeAnything()
    {
        var lease = await LeaseForAsync(Movie(1));

        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteAutomatedAsync(new(DeletionMediaKind.Movie, 1, Guid.NewGuid(), 1),
                lease,
                _ => Task.CompletedTask,
                () => Task.CompletedTask));

        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteAutomatedAsync(new(DeletionMediaKind.Movie, 1, _runId, 2),
                lease,
                _ => Task.CompletedTask,
                () => Task.CompletedTask));

        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteAutomatedAsync(new(DeletionMediaKind.Season, 1, _runId, 1),
                lease,
                _ => Task.CompletedTask,
                () => Task.CompletedTask));

        Assert.Empty(_store.Entries);
        Assert.Equal(0, _gateCalls);
    }

    [Fact]
    public async Task TheManualPath_StillRefusesAnAutomatedContext()
    {
        var lease = await LeaseForAsync(Movie(1));

        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteAsync(Context(lease, 1), () => Task.CompletedTask, () => Task.CompletedTask, CancellationToken.None));

        Assert.Empty(_store.Entries);
    }

    private async Task<AutomationRunLease> LeaseForAsync(AutomationPreviewItem item)
    {
        var lease = new AutomationRunLease(_runId,
            _source,
            1,
            _source.LatestCompletedRun!.RunId,
            3,
            _source.Policy.Limits,
            _stop.Token,
            CancellationToken.None,
            _control,
            new FixedMasterSwitch(true),
            new StoreDeletionReviewService(_store, _live),
            _store,
            _runControl);

        Assert.Null(await lease.CheckItemAsync(item));

        return lease;
    }

    private static DeletionAuditContext Context(AutomationRunLease lease, int managerId) =>
        new(DeletionMediaKind.Movie, managerId, lease.RunId, lease.AutomationPolicyVersion)
        {
            TmdbId = 600 + managerId,
        };

    private DeletionAuditor Auditor() =>
        new(_store,
            new CountingGate(() => _gateCalls++),
            new DeletionTargetLocks(),
            _live,
            new FrozenClock(Now),
            NullLogger<DeletionAuditor>.Instance);

    private sealed class CountingGate(Action onCheck) : IDeletionSessionGate
    {
        public Task EnsureActiveAsync(CancellationToken cancellationToken)
        {
            onCheck();

            return Task.CompletedTask;
        }
    }
}
