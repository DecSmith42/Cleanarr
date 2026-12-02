using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Domain.Time;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     A season attempt and a whole-series attempt of one series share one <see cref="DeletionTargetLocks" /> key
///     (design README X5); attempts on different series do not contend.
/// </summary>
public sealed class DeletionTargetLockSeasonTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    private readonly LiveDeletionAttempts _live = new();
    private readonly MemoryDeletionAuditStore _store = new();
    private int _seriesDeletes;
    private int _seasonSteps;

    [Fact]
    public void SeasonAndSeries_OfOneSeries_ShareAKey()
    {
        Assert.Equal(DeletionTargetKey.For(DeletionMediaKind.Series, 7), DeletionTargetKey.For(DeletionMediaKind.Season, 7));
        Assert.NotEqual(DeletionTargetKey.For(DeletionMediaKind.Season, 7), DeletionTargetKey.For(DeletionMediaKind.Season, 8));
        Assert.NotEqual(DeletionTargetKey.For(DeletionMediaKind.Movie, 7), DeletionTargetKey.For(DeletionMediaKind.Season, 7));
    }

    [Fact]
    public async Task WholeSeriesAttempt_WaitsForARunningSeasonAttemptAndIsRefusedAsBusy()
    {
        var locks = new DeletionTargetLocks(TimeSpan.FromMilliseconds(100));
        var seasonSending = Signal();
        var releaseSeason = Signal();
        var seriesRevalidated = false;

        var season = Auditor(locks)
            .ExecuteStepsAsync(DeletionAuditorStepsTests.Context(DeletionMonitoringChoice.LeaveUnchanged),
                () => Task.FromResult(DeletionAuditorStepsTests.Plan(false, 7001)),
                _ => Task.CompletedTask,
                async _ =>
                {
                    _seasonSteps++;
                    seasonSending.TrySetResult();
                    await releaseSeason.Task;

                    return DeletionStepResult.Succeeded;
                },
                () => Task.FromResult<DeletionPostCheck?>(new(0, 0)),
                CancellationToken.None);

        await seasonSending.Task.WaitAsync(Generous);

        var busy = await Assert.ThrowsAsync<DeletionTargetBusyException>(() => Auditor(locks)
            .ExecuteAsync(new(DeletionMediaKind.Series, 7, DeletionTrigger.SingleRow)
                {
                    TvdbId = 101,
                },
                () =>
                {
                    seriesRevalidated = true;

                    return Task.CompletedTask;
                },
                DeleteSeriesAsync,
                CancellationToken.None));

        // Busy is a refusal type, but not a veto: its only reason is the fixed busy reason.
        Assert.IsAssignableFrom<DeletionRefusedException>(busy);
        Assert.Equal([DeletionTargetBusyException.BusyReason], busy.Reasons);
        Assert.False(seriesRevalidated);
        Assert.Equal(0, _seriesDeletes);

        var refused = Assert.Single(_store.Entries, entry => entry.MediaKind == DeletionMediaKind.Series);
        Assert.Equal(DeletionAuditOutcome.Refused, refused.Outcome);
        Assert.False(refused.DeleteRequestSent);
        Assert.Equal([DeletionTargetBusyException.BusyReason], refused.RefusalReasons);

        releaseSeason.TrySetResult();
        var result = await season.WaitAsync(Generous);
        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Fact]
    public async Task SeasonAttempt_WaitsForARunningWholeSeriesAttemptAndIsRefusedAsBusyWithNoSteps()
    {
        var locks = new DeletionTargetLocks(TimeSpan.FromMilliseconds(100));
        var seriesRevalidating = Signal();
        var releaseSeries = Signal();
        var seasonRevalidated = false;

        var series = Auditor(locks)
            .ExecuteAsync(new(DeletionMediaKind.Series, 7, DeletionTrigger.SingleRow)
                {
                    TvdbId = 101,
                },
                async () =>
                {
                    seriesRevalidating.TrySetResult();
                    await releaseSeries.Task;
                },
                DeleteSeriesAsync,
                CancellationToken.None);

        await seriesRevalidating.Task.WaitAsync(Generous);

        await Assert.ThrowsAsync<DeletionTargetBusyException>(() => Auditor(locks)
            .ExecuteStepsAsync(DeletionAuditorStepsTests.Context(DeletionMonitoringChoice.LeaveUnchanged),
                () =>
                {
                    seasonRevalidated = true;

                    return Task.FromResult(DeletionAuditorStepsTests.Plan(false, 7001));
                },
                _ => Task.CompletedTask,
                _ =>
                {
                    _seasonSteps++;

                    return Task.FromResult(DeletionStepResult.Succeeded);
                },
                () => Task.FromResult<DeletionPostCheck?>(null),
                CancellationToken.None));

        Assert.False(seasonRevalidated);
        Assert.Equal(0, _seasonSteps);

        var refused = Assert.Single(_store.Entries, entry => entry.MediaKind == DeletionMediaKind.Season);
        Assert.Equal(DeletionAuditOutcome.Refused, refused.Outcome);
        Assert.False(refused.DeleteRequestSent);
        Assert.Empty(refused.Steps);
        Assert.Equal([DeletionTargetBusyException.BusyReason], refused.RefusalReasons);

        releaseSeries.TrySetResult();
        await series.WaitAsync(Generous);
        Assert.Equal(1, _seriesDeletes);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    [Fact]
    public async Task SeasonAttemptsOnDifferentSeries_DoNotContend()
    {
        var locks = new DeletionTargetLocks(TimeSpan.FromMilliseconds(100));
        var seriesRevalidating = Signal();
        var releaseSeries = Signal();

        var series = Auditor(locks)
            .ExecuteAsync(new(DeletionMediaKind.Series, 8, DeletionTrigger.SingleRow)
                {
                    TvdbId = 102,
                },
                async () =>
                {
                    seriesRevalidating.TrySetResult();
                    await releaseSeries.Task;
                },
                DeleteSeriesAsync,
                CancellationToken.None);

        await seriesRevalidating.Task.WaitAsync(Generous);

        // Series 7 while series 8 is held.
        var result = await Auditor(locks)
            .ExecuteStepsAsync(DeletionAuditorStepsTests.Context(DeletionMonitoringChoice.LeaveUnchanged),
                () => Task.FromResult(DeletionAuditorStepsTests.Plan(false, 7001)),
                _ => Task.CompletedTask,
                _ =>
                {
                    _seasonSteps++;

                    return Task.FromResult(DeletionStepResult.Succeeded);
                },
                () => Task.FromResult<DeletionPostCheck?>(null),
                CancellationToken.None)
            .WaitAsync(Generous);

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(1, _seasonSteps);

        releaseSeries.TrySetResult();
        await series.WaitAsync(Generous);
        Assert.Equal(0, locks.TrackedTargetCount);
    }

    private DeletionAuditor Auditor(DeletionTargetLocks locks) =>
        new(_store,
            new AllowingDeletionSessionGate(),
            locks,
            _live,
            new FrozenClock(Now),
            NullLogger<DeletionAuditor>.Instance);

    private static TaskCompletionSource Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task DeleteSeriesAsync()
    {
        Interlocked.Increment(ref _seriesDeletes);

        return Task.CompletedTask;
    }
}
