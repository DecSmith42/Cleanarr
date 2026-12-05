using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Domain.Automation;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Automation;

/// <summary>
///     Design 08 section 16.2, execute: the runner, the lease and the real <see cref="DeletionAuditor" /> together, with a
///     counted DELETE, an in-memory audit store and a settle wait that advances the clock instead of sleeping.
/// </summary>
public sealed class AutomationExecuteTests
{
    private readonly RunnerHarness _harness = new();
    private readonly AuditingExecutor _executor;

    public AutomationExecuteTests()
    {
        _harness.MasterSwitch.AllowExecution = true;
        _executor = _harness.UseAuditingExecutors();

        _harness.Movies.Policy = DryRunPolicy() with
        {
            Mode = AutomationMode.Execute,
        };

        // Free space rises by each deleted item's expected bytes, as soon as it is deleted.
        _harness.Movies.MeasureFactory = () => Measurement(50 * GiB + _executor.Deletes.Count * 4 * GiB,
            _harness.Clock.UtcNow);
    }

    private Task<AutomationRunOutcome> ExecuteAsync(CancellationToken hostStopping = default) =>
        _harness.RunAsync(AutomationRunTrigger.Scheduled, hostStopping: hostStopping);

    private (AutomationRunRecord Run, IReadOnlyList<AutomationRunItemRecord> Items) Single() =>
        _harness.Single();

    private IReadOnlyList<DeletionAuditEntry> Audits => _harness.Audits.Entries;

    [Fact]
    public async Task Execute_DeletesThePlanInOrderUntilTheMeasuredTargetIsReached()
    {
        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
        Assert.Equal(AutomationStopReason.TargetReached, outcome.StopReason);
        Assert.Equal([1, 2, 3], _executor.Deletes);

        var (run, items) = Single();
        Assert.Equal(AutomationMode.Execute, run.Mode);
        Assert.Equal(3, run.ItemsDeleted);
        Assert.Equal(62 * GiB, run.EndFreeBytes);
        Assert.All(items, item => Assert.Equal(AutomationItemOutcome.Deleted, item.Outcome));
        Assert.Equal([54 * GiB, 58 * GiB, 62 * GiB], items.Select(item => item.FreeBytesAfter!.Value));
        Assert.All(items, item => Assert.Null(item.ProjectedFreeBytesAfter));

        // Each audit entry is Automated, carries both policy versions and the run, and is linked from its item.
        Assert.Equal(3, Audits.Count);

        Assert.All(Audits, entry =>
        {
            Assert.Equal(DeletionTrigger.Automated, entry.Trigger);
            Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
            Assert.True(entry.DeleteRequestSent);
            Assert.Equal(run.Id, entry.AutomationRunId);
            Assert.Equal(run.AutomationPolicyVersion, entry.AutomationPolicyVersion);
            Assert.Equal(3, entry.Ranking?.PolicyVersion);
            Assert.Equal(3, entry.RevalidationPolicyVersion);
        });

        Assert.Equal(Audits.Select(entry => entry.Id).Order(), items.Select(item => item.DeletionAuditId!.Value).Order());
        Assert.Empty(_harness.Waits);
        Assert.Null(_harness.RunControl.ActiveRunId);
    }

    [Fact]
    public async Task TheRun_IsRegisteredAsInProgressBeforeItsRunningRowIsSaved()
    {
        Guid? activeAtStart = null;
        Guid? startId = null;

        _harness.Runs.OnStartRun = start =>
        {
            activeAtStart = _harness.RunControl.ActiveRunId;
            startId = start.Id;
        };

        var outcome = await ExecuteAsync();

        // No reader outside the lock can see the Running row while the run is unregistered, so it cannot be acknowledged.
        Assert.NotNull(startId);
        Assert.Equal(startId, activeAtStart);
        Assert.Equal(startId, outcome.RunId);
        Assert.Null(_harness.RunControl.ActiveRunId);
    }

    [Fact]
    public async Task ManualTrigger_UnderAnExecutePolicy_IsADryRunThatNeverCallsTheExecutor()
    {
        await _harness.RunAsync();

        var (run, items) = Single();
        Assert.Equal(AutomationMode.DryRun, run.Mode);
        Assert.All(items, item => Assert.Equal(AutomationItemOutcome.WouldDelete, item.Outcome));
        Assert.Equal(0, _executor.Calls);
        Assert.Empty(Audits);
    }

    [Fact]
    public async Task MasterSwitchOff_SkipsExecuteButNotADryRun()
    {
        _harness.MasterSwitch.AllowExecution = false;

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationSkipReason.MasterSwitchOff, outcome.SkipReason);
        Assert.Equal(AutomationText.MasterSwitchOffReason, _harness.Runs.SingleRun().SkipDetail);

        await _harness.RunAsync();

        Assert.Contains(_harness.Runs.Runs, run => run is { Mode: AutomationMode.DryRun, Status: AutomationRunStatus.Completed });
        Assert.Equal(0, _executor.Calls);
        Assert.Empty(Audits);
    }

    [Fact]
    public async Task UnapprovedRankingPolicy_SkipsExecute()
    {
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            ApprovedRankingPolicyVersion = 2,
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationSkipReason.RankingPolicyNotApproved, outcome.SkipReason);
        Assert.Equal(0, _executor.Calls);
    }

    public static TheoryData<string> UnresolvedKinds => ["stuck-pending", "failed-sent", "incomplete-season"];

    [Theory]
    [MemberData(nameof(UnresolvedKinds))]
    public async Task UnresolvedAttempt_BlocksExecuteButNotADryRun(string kind)
    {
        var library = kind == "incomplete-season"
            ? AutomationLibrary.Television
            : AutomationLibrary.Movies;

        var entry = kind switch
        {
            "stuck-pending" => Entry(DeletionMediaKind.Movie, DeletionAuditOutcome.Pending, true),
            "failed-sent" => Entry(DeletionMediaKind.Movie, DeletionAuditOutcome.Failed, true),
            _ => Entry(DeletionMediaKind.Season, DeletionAuditOutcome.Incomplete, true),
        };

        await _harness.Audits.AddAsync(entry);

        _harness.Television.Policy = _harness.Movies.Policy;

        var outcome = await _harness.RunAsync(AutomationRunTrigger.Scheduled, library: library);

        Assert.Equal(AutomationSkipReason.UnresolvedAttempt, outcome.SkipReason);

        var dryRun = await _harness.RunAsync(library: library);

        Assert.Null(dryRun.SkipReason);
        Assert.Equal(0, _executor.Calls);
    }

    [Fact]
    public async Task AFailedSeasonUnmonitorWithNoDeleteSent_DoesNotBlockTv()
    {
        await _harness.Audits.AddAsync(Entry(DeletionMediaKind.Season, DeletionAuditOutcome.Failed, false));

        _harness.Television.Policy = _harness.Movies.Policy;
        _harness.Television.Preview = Preview(Series(11), Series(12), Series(13));

        var outcome = await _harness.RunAsync(AutomationRunTrigger.Scheduled, library: AutomationLibrary.Television);

        Assert.Null(outcome.SkipReason);
        Assert.Equal(AutomationMode.Execute, _harness.Runs.SingleRun().Mode);
    }

    [Fact]
    public async Task APendingEntryHeldByALiveAttempt_DoesNotBlock()
    {
        var entry = Entry(DeletionMediaKind.Movie, DeletionAuditOutcome.Pending, true);
        await _harness.Audits.AddAsync(entry);

        using (_harness.Live.Register(entry.Id))
        {
            var outcome = await ExecuteAsync();

            Assert.Equal(AutomationStopReason.TargetReached, outcome.StopReason);
        }
    }

    [Theory]
    [InlineData(AutomationRunStatus.Interrupted, null)]
    [InlineData(AutomationRunStatus.Failed, null)]
    [InlineData(AutomationRunStatus.Running, null)]
    [InlineData(AutomationRunStatus.Stopped, AutomationStopReason.SpaceNotReclaimed)]
    [InlineData(AutomationRunStatus.Stopped, AutomationStopReason.DeleteFailed)]
    [InlineData(AutomationRunStatus.Stopped, AutomationStopReason.AuditUnavailable)]
    public async Task LatchedRun_BlocksExecuteUntilAcknowledged(AutomationRunStatus status, AutomationStopReason? reason)
    {
        var latched = _harness.Runs.Seed(SeededRun(status, reason));

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationSkipReason.LatchedStop, outcome.SkipReason);
        Assert.Equal(0, _executor.Calls);

        await _harness.Runs.AcknowledgeAsync(latched.Id, Now);

        outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.TargetReached, outcome.StopReason);
    }

    [Fact]
    public async Task AntiChurn_ExcludesAnIdentityDeletedBeforeFromThePlan()
    {
        await _harness.Audits.AddAsync(Entry(DeletionMediaKind.Movie, DeletionAuditOutcome.Deleted, true) with
        {
            ManagerId = 99,
            TmdbId = 601,
        });

        await ExecuteAsync();

        Assert.Equal([2, 3], _executor.Deletes);
        Assert.Contains(Single().Items, item => item is { ManagerId: 1, Outcome: AutomationItemOutcome.ExcludedAntiChurn });
    }

    [Fact]
    public async Task AntiChurn_AManualDeleteBeforeTheItem_ExcludesItAndIsNotCountedAsARefusal()
    {
        _harness.Movies.Preview = Preview(Movie(1), Movie(2), Movie(3), Movie(4));
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            TargetFreeBytes = 100 * GiB,
        };

        _harness.Movies.Revalidator = async (item, _) =>
        {
            switch (item.ManagerId)
            {
                case 1 or 4:
                    throw new DeletionRefusedException(["Synthetic veto."]);
                case 2:
                    // A manual delete of movie 3 lands while movie 2 revalidates.
                    await _harness.Audits.AddAsync(Entry(DeletionMediaKind.Movie, DeletionAuditOutcome.Deleted, true) with
                    {
                        ManagerId = 3,
                        TmdbId = 603,
                    });

                    throw new DeletionRefusedException(["Synthetic veto."]);
            }
        };

        var outcome = await ExecuteAsync();

        // Refusals 1, 2 and 4 are not consecutive in the plan, but anti-churn neither adds to nor resets the count.
        Assert.Equal(AutomationStopReason.ConsecutiveRefusals, outcome.StopReason);
        Assert.Empty(_executor.Deletes);

        var items = Single().Items;
        Assert.Equal(AutomationItemOutcome.ExcludedAntiChurn, items.Single(item => item.ManagerId == 3).Outcome);
        Assert.Equal(AutomationItemOutcome.Refused, items.Single(item => item.ManagerId == 4).Outcome);
    }

    [Fact]
    public async Task AntiChurn_AManualDeleteDuringTheItemsOwnRevalidation_IsRefusedAtTheGateAndNotCounted()
    {
        _harness.Movies.Preview = Preview(Movie(1), Movie(2), Movie(3), Movie(4));
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            TargetFreeBytes = 100 * GiB,
        };

        _harness.Movies.Revalidator = async (item, _) =>
        {
            switch (item.ManagerId)
            {
                case 2:
                    // A manual delete of this very movie lands while it revalidates.
                    await _harness.Audits.AddAsync(Entry(DeletionMediaKind.Movie, DeletionAuditOutcome.Deleted, true) with
                    {
                        ManagerId = 2,
                        TmdbId = 602,
                    });

                    return;
                default:
                    throw new DeletionRefusedException(["Synthetic veto."]);
            }
        };

        var outcome = await ExecuteAsync();

        // Refusals 1, 3 and 4 count as three in a row: the gate-slot anti-churn refusal of 2 neither adds nor resets.
        Assert.Equal(AutomationStopReason.ConsecutiveRefusals, outcome.StopReason);
        Assert.Empty(_executor.Deletes);

        var gate = Audits.Single(entry => entry.ManagerId == 2 && entry.Trigger == DeletionTrigger.Automated);
        Assert.Equal(DeletionAuditOutcome.Refused, gate.Outcome);
        Assert.Equal([AutomationRunLease.AlreadyDeletedReason], gate.RefusalReasons);
        Assert.False(gate.DeleteRequestSent);
        Assert.Equal(AutomationItemOutcome.Refused, Single().Items.Single(item => item.ManagerId == 2).Outcome);
    }

    [Fact]
    public async Task AFailedReadingJustBeforeAnAttempt_StopsWithNothingSent()
    {
        var reads = 0;

        // The run's own step 6 reading passes; the reading just before the first attempt fails.
        _harness.Movies.MeasureFactory = () => ++reads == 1
            ? Measurement(50 * GiB, _harness.Clock.UtcNow)
            : null;

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.MeasurementUnavailable, outcome.StopReason);
        Assert.Equal(0, _executor.Calls);
        Assert.Empty(Audits);
        Assert.All(Single().Items, item => Assert.Equal(AutomationItemOutcome.NotAttempted, item.Outcome));
    }

    [Fact]
    public async Task SpaceFreedBeforeTheAttempt_IsNotCreditedToTheDeletion()
    {
        // 3 GiB lands just before the DELETE, and the deletion itself frees nothing.
        var reads = 0;

        _harness.Movies.MeasureFactory = () => Measurement(++reads == 1
                ? 50 * GiB
                : 53 * GiB,
            _harness.Clock.UtcNow);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
    }

    [Fact]
    public async Task Pause_DuringTheSettleWait_StillJudgesTheDeletion()
    {
        // Nothing is freed; a pause during the first wait does not cut the schedule short.
        _harness.Movies.MeasureFactory = () => Measurement(50 * GiB, _harness.Clock.UtcNow);

        _harness.OnWait = async (_, _) =>
        {
            await _harness.Control.SetPausedAsync(true, Now);
            _harness.RunControl.RequestStop(null, AutomationStopReason.KillSwitch);
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, outcome.StopReason);
        Assert.Equal([TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40)], _harness.Waits);
        Assert.Single(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task HostStopping_DuringTheSettleWaitWithNoGain_Latches()
    {
        using var host = new CancellationTokenSource();

        _harness.Movies.MeasureFactory = () => Measurement(50 * GiB, _harness.Clock.UtcNow);
        _harness.OnWait = (_, _) => host.CancelAsync();

        var outcome = await ExecuteAsync(host.Token);

        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, outcome.StopReason);
        Assert.Equal(AutomationItemOutcome.Deleted, Single().Items[0].Outcome);
        Assert.Single(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task AnItemWriteFailureAfterADeletion_StillRecordsTheItemDeleted()
    {
        _harness.Runs.FailNextItemWrites = 1;

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationRunStatus.Failed, outcome.Status);
        Assert.Equal([1], _executor.Deletes);

        var (run, items) = Single();
        Assert.Equal(AutomationItemOutcome.Deleted, items[0].Outcome);
        Assert.Equal(Audits[0].Id, items[0].DeletionAuditId);
        Assert.Equal(1, run.ItemsDeleted);
        Assert.Single(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task AFailedFinalWrite_LeavesTheRunRunningAndLatched()
    {
        _harness.Runs.CompleteFailure = new IOException("Synthetic write failure.");

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationRunStatus.Running, outcome.Status);
        Assert.Equal(AutomationStopReason.TargetReached, outcome.StopReason);
        Assert.Equal(3, Single().Items.Count(item => item.Outcome == AutomationItemOutcome.Deleted));
        Assert.Single(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task OutcomeWriteFailureOnAOneItemPlan_BlocksTheNextCycle()
    {
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            Limits = _harness.Movies.Policy.Limits with
            {
                MaxItemsPerRun = 1,
            },
        };

        _harness.Audits.CompleteFailure = new IOException("Synthetic write failure.");

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.MaxItemsReached, outcome.StopReason);
        Assert.Equal(DeletionAuditOutcome.Pending, Assert.Single(Audits).Outcome);

        _harness.Clock.UtcNow += TimeSpan.FromDays(2);
        _harness.Movies.UseRun(CleanRun(_harness.Clock.UtcNow.AddMinutes(-5)));

        var next = await _harness.RunAsync(AutomationRunTrigger.Scheduled, _harness.Clock.UtcNow.AddMinutes(-10));

        Assert.Equal(AutomationSkipReason.UnresolvedAttempt, next.SkipReason);
        Assert.Equal([1], _executor.Deletes);
    }

    [Fact]
    public async Task ExecuteCoolDown_HoldsTheNextScheduledRunAndADryRunDoesNotResetIt()
    {
        await ExecuteAsync();

        _harness.Clock.UtcNow += TimeSpan.FromHours(6);
        _harness.Movies.UseRun(CleanRun(_harness.Clock.UtcNow.AddMinutes(-5)));

        var held = await _harness.RunAsync(AutomationRunTrigger.Scheduled, _harness.Clock.UtcNow.AddMinutes(-10));

        Assert.Null(held.RunId);
        Assert.Equal(AutomationSkipReason.CoolDown, held.SkipReason);

        // A manual dry-run counts toward the dry-run cool-down only.
        await _harness.RunAsync();

        Assert.Equal(_harness.Clock.UtcNow - TimeSpan.FromHours(6),
            await _harness.Runs.GetLastStartAsync(AutomationLibrary.Movies, AutomationMode.Execute));
    }

    [Fact]
    public async Task Pause_BetweenItems_LeavesTheRestNotAttempted()
    {
        _executor.DeleteHandler = async item =>
        {
            if (item.ManagerId == 1)
                await _harness.Control.SetPausedAsync(true, Now);
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.KillSwitch, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
        Assert.Equal([AutomationItemOutcome.Deleted, AutomationItemOutcome.NotAttempted, AutomationItemOutcome.NotAttempted],
            Single().Items.Select(item => item.Outcome));

        Assert.Single(Audits);
    }

    [Fact]
    public async Task Pause_DuringRevalidation_IsAuditedAsCancelledWithNothingSent()
    {
        _harness.Movies.Revalidator = async (_, token) =>
        {
            await _harness.Control.SetPausedAsync(true, Now);
            _harness.RunControl.RequestStop(null, AutomationStopReason.KillSwitch);
            await Task.Delay(Timeout.Infinite, token);
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.KillSwitch, outcome.StopReason);
        Assert.Empty(_executor.Deletes);

        var entry = Assert.Single(Audits);
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.Cancelled, entry.FailureCategory);
        Assert.False(entry.DeleteRequestSent);
        Assert.Empty(await _harness.Reviews.GetUnresolvedAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task Pause_AtTheGateSlot_IsAuditedAsRefusedWithNothingSent()
    {
        // Persisted, with no in-process signal: the lease's fresh read in the gate slot must find it.
        _harness.Movies.Revalidator = (_, _) => _harness.Control.SetPausedAsync(true, Now);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.KillSwitch, outcome.StopReason);
        Assert.Empty(_executor.Deletes);

        var entry = Assert.Single(Audits);
        Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
        Assert.Equal([AutomationRunLease.PausedReason], entry.RefusalReasons);
        Assert.False(entry.DeleteRequestSent);
        Assert.Equal(AutomationItemOutcome.Refused, Single().Items[0].Outcome);
    }

    [Fact]
    public async Task Pause_AfterThePendingWrite_LetsTheDeleteCompleteThenStops()
    {
        _executor.DeleteHandler = async _ =>
        {
            await _harness.Control.SetPausedAsync(true, Now);
            _harness.RunControl.RequestStop(null, AutomationStopReason.KillSwitch);
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.KillSwitch, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
        Assert.Equal(DeletionAuditOutcome.Deleted, Assert.Single(Audits).Outcome);
        Assert.Equal(AutomationItemOutcome.Deleted, Single().Items[0].Outcome);
    }

    [Fact]
    public async Task PolicySave_MidRun_StopsWithPolicyChanged()
    {
        _executor.DeleteHandler = _ =>
        {
            _harness.Movies.Policy = _harness.Movies.Policy with
            {
                Version = 2,
            };

            return Task.CompletedTask;
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.PolicyChanged, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
    }

    [Fact]
    public async Task PolicySetToDryRun_MidRun_StopsExecutionEvenAtTheSameVersion()
    {
        _executor.DeleteHandler = _ =>
        {
            _harness.Movies.Policy = _harness.Movies.Policy with
            {
                Mode = AutomationMode.DryRun,
            };

            return Task.CompletedTask;
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.PolicyChanged, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RankingChange_MidRun_StopsWithRankingChanged(bool newRun)
    {
        _executor.DeleteHandler = _ =>
        {
            if (newRun)
                _harness.Movies.UseRun(CleanRun());
            else
                _harness.Movies.RankingPolicy = _harness.Movies.RankingPolicy with
                {
                    Version = 4,
                };

            return Task.CompletedTask;
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.RankingChanged, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
    }

    [Fact]
    public async Task HostStopping_MidRun_StopsWithHostStopping()
    {
        using var host = new CancellationTokenSource();

        _executor.DeleteHandler = _ => host.CancelAsync();

        var outcome = await ExecuteAsync(host.Token);

        Assert.Equal(AutomationStopReason.HostStopping, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
        Assert.Equal(AutomationItemOutcome.Deleted, Single().Items[0].Outcome);
    }

    [Fact]
    public async Task MaxItems_CutsThePlanAndStopsWithMaxItemsReached()
    {
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            Limits = _harness.Movies.Policy.Limits with
            {
                MaxItemsPerRun = 2,
            },
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.MaxItemsReached, outcome.StopReason);
        Assert.Equal([1, 2], _executor.Deletes);
        Assert.Equal(2, Single().Run.ItemsPlanned);
    }

    [Fact]
    public async Task MaxBytes_CountsExpectedBytesEvenWhenMoreSpaceIsFreed()
    {
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            Limits = _harness.Movies.Policy.Limits with
            {
                MaxBytesPerRun = 9 * GiB,
            },
        };

        // Each deletion frees far more than expected; the byte limit still counts the expected 4 GiB each.
        _harness.Movies.MeasureFactory = () => Measurement(50 * GiB + _executor.Deletes.Count * GiB / 2 * 5,
            _harness.Clock.UtcNow);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.MaxBytesReached, outcome.StopReason);
        Assert.Equal([1, 2], _executor.Deletes);
    }

    [Fact]
    public async Task TargetAboveTheBufferAtRunTime_Skips()
    {
        _harness.Movies.RankingPolicy = _harness.Movies.RankingPolicy with
        {
            FreeSpaceBufferBytes = 55 * GiB,
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationSkipReason.TargetAboveBuffer, outcome.SkipReason);
        Assert.Equal(0, _executor.Calls);
    }

    [Fact]
    public async Task TargetAlreadyMet_Skips()
    {
        _harness.Movies.MeasureFactory = () => Measurement(61 * GiB, _harness.Clock.UtcNow);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationSkipReason.TargetAlreadyMet, outcome.SkipReason);
        Assert.Equal(0, _executor.Calls);
    }

    [Fact]
    public async Task NoGainAfterTheSettleSchedule_StopsWithSpaceNotReclaimedAndLatches()
    {
        _harness.Movies.MeasureFactory = () => Measurement(50 * GiB, _harness.Clock.UtcNow);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);

        // Offsets 0 s, 20 s and 60 s from the DELETE's completion: waits of 20 s, then 40 s.
        Assert.Equal([TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(40)], _harness.Waits);
        Assert.Single(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
        Assert.True(AutomationStopRules.Latches(outcome.StopReason!.Value));
    }

    [Fact]
    public async Task ADelayedGainInsideTheSchedule_Continues()
    {
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            Limits = _harness.Movies.Policy.Limits with
            {
                MaxItemsPerRun = 1,
            },
        };

        // The space appears only once 20 seconds have passed.
        var deletedAt = (DateTimeOffset?)null;

        _executor.DeleteHandler = _ =>
        {
            deletedAt = _harness.Clock.UtcNow;

            return Task.CompletedTask;
        };

        _harness.Movies.MeasureFactory = () => Measurement(
            deletedAt is { } at && _harness.Clock.UtcNow - at >= TimeSpan.FromSeconds(20)
                ? 54 * GiB
                : 50 * GiB,
            _harness.Clock.UtcNow);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.MaxItemsReached, outcome.StopReason);
        Assert.Equal([TimeSpan.FromSeconds(20)], _harness.Waits);
        Assert.Equal(54 * GiB, Single().Items[0].FreeBytesAfter);
    }

    [Fact]
    public async Task AFailedReadingAfterADeletion_StopsWithMeasurementUnavailable()
    {
        _executor.DeleteHandler = _ =>
        {
            _harness.Movies.MeasureFailure = new IOException("Synthetic measurement failure.");

            return Task.CompletedTask;
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.MeasurementUnavailable, outcome.StopReason);

        var (run, items) = Single();
        Assert.Equal(AutomationItemOutcome.Deleted, items[0].Outcome);
        Assert.Null(items[0].FreeBytesAfter);
        Assert.Null(run.EndFreeBytes);
        Assert.Empty(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task PendingWriteFailure_StopsWithAuditUnavailableAndLatches()
    {
        _harness.Audits.AddFailure = entry => entry.Outcome == DeletionAuditOutcome.Pending
            ? new IOException("Synthetic write failure.")
            : null;

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.AuditUnavailable, outcome.StopReason);
        Assert.Empty(_executor.Deletes);
        Assert.False(Assert.Single(Audits).DeleteRequestSent);
        Assert.Single(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Theory]
    [InlineData("http")]
    [InlineData("timeout")]
    [InlineData("timeout-during-pause")]
    public async Task DeleteFailure_StopsWithDeleteFailedAndBlocksTheNextRun(string failure)
    {
        _executor.DeleteHandler = async _ =>
        {
            if (failure == "timeout-during-pause")
            {
                await _harness.Control.SetPausedAsync(true, Now);
                _harness.RunControl.RequestStop(null, AutomationStopReason.KillSwitch);
            }

            throw failure == "http"
                ? new HttpRequestException("Synthetic failure.", null, System.Net.HttpStatusCode.InternalServerError)
                : new TaskCanceledException("Synthetic timeout.", new TimeoutException());
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.DeleteFailed, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);

        var entry = Assert.Single(Audits);
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);
        Assert.NotEqual(DeletionFailureCategory.Cancelled, entry.FailureCategory);
        Assert.Equal(AutomationItemOutcome.Failed, Single().Items[0].Outcome);

        await _harness.Control.SetPausedAsync(false, Now);
        _harness.Clock.UtcNow += TimeSpan.FromDays(2);
        _harness.Movies.UseRun(CleanRun(_harness.Clock.UtcNow.AddMinutes(-5)));

        var next = await _harness.RunAsync(AutomationRunTrigger.Scheduled, _harness.Clock.UtcNow.AddMinutes(-10));

        Assert.Equal(AutomationSkipReason.LatchedStop, next.SkipReason);
        Assert.Single(await _harness.Reviews.GetUnresolvedAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task RevalidationReadFailure_StopsWithRevalidationFailedWithoutALatchOrReview()
    {
        _harness.Movies.Revalidator = (_, _) =>
            throw new HttpRequestException("Synthetic failure.", null, System.Net.HttpStatusCode.BadGateway);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.RevalidationFailed, outcome.StopReason);
        Assert.Empty(_executor.Deletes);

        var entry = Assert.Single(Audits);
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.False(entry.DeleteRequestSent);
        Assert.Empty(await _harness.Reviews.GetUnresolvedAsync(AutomationLibrary.Movies));
        Assert.Empty(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task OutcomeWriteFailure_LeavesAPendingEntryThatStopsTheRunAtTheNextItem()
    {
        _harness.Audits.CompleteFailure = new IOException("Synthetic write failure.");

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.UnresolvedAttempt, outcome.StopReason);
        Assert.Equal([1], _executor.Deletes);
        Assert.Equal(DeletionAuditOutcome.Pending, Assert.Single(Audits).Outcome);
        Assert.Equal([AutomationItemOutcome.Deleted, AutomationItemOutcome.NotAttempted, AutomationItemOutcome.NotAttempted],
            Single().Items.Select(item => item.Outcome));
    }

    [Fact]
    public async Task ThreeConsecutiveRefusals_StopTheRun()
    {
        _harness.Movies.Preview = Preview(Movie(1), Movie(2), Movie(3), Movie(4));
        _harness.Movies.Revalidator = (_, _) => throw new DeletionRefusedException(["Synthetic veto."]);

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationStopReason.ConsecutiveRefusals, outcome.StopReason);
        Assert.Equal(3, Audits.Count);
        Assert.All(Audits, entry => Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome));
        Assert.Empty(_executor.Deletes);
    }

    [Fact]
    public async Task IdentityChange_ContinuesWithTheNextItem()
    {
        _harness.Movies.Revalidator = (item, _) => item.ManagerId == 1
            ? throw new DeletionIdentityChangedException("Synthetic change.")
            : Task.CompletedTask;

        var outcome = await ExecuteAsync();

        // The refused item still used its place in the strict-prefix plan, so the run ends short of the target.
        Assert.Equal(AutomationStopReason.PlanExhausted, outcome.StopReason);
        Assert.Equal([2, 3], _executor.Deletes);
        Assert.Equal(AutomationItemOutcome.IdentityChanged, Single().Items[0].Outcome);
    }

    [Fact]
    public async Task BusyTarget_IsRecordedAndSkippedWithoutCountingAsARefusal()
    {
        _harness.Locks = new(TimeSpan.FromMilliseconds(50));

        await using var held = await _harness.Locks.AcquireAsync(DeletionTargetKey.For(DeletionMediaKind.Movie, 1),
            CancellationToken.None);

        _harness.Movies.Preview = Preview(Movie(1), Movie(2), Movie(3), Movie(4));
        _harness.Movies.Policy = _harness.Movies.Policy with
        {
            TargetFreeBytes = 100 * GiB,
        };

        _harness.Movies.Revalidator = (item, _) => item.ManagerId == 1
            ? Task.CompletedTask
            : throw new DeletionRefusedException(["Synthetic veto."]);

        var outcome = await ExecuteAsync();

        // Busy, then three refusals: the busy item did not count toward them, so the run stops only after item 4.
        Assert.Equal(AutomationStopReason.ConsecutiveRefusals, outcome.StopReason);

        var items = Single().Items;
        Assert.Equal(AutomationItemOutcome.Busy, items[0].Outcome);
        Assert.NotNull(items[0].DeletionAuditId);
        Assert.Equal(AutomationItemOutcome.Refused, items[3].Outcome);

        var busy = Audits.Single(entry => entry.ManagerId == 1);
        Assert.Equal(DeletionAuditOutcome.Refused, busy.Outcome);
        Assert.Equal([DeletionTargetBusyException.BusyReason], busy.RefusalReasons);
        Assert.False(busy.DeleteRequestSent);
        Assert.Empty(_executor.Deletes);
        Assert.DoesNotContain(_harness.Movies.Revalidations, revalidation => revalidation.Item.ManagerId == 1);
    }

    [Fact]
    public async Task ALeaseCheckThatCannotRead_FailsTheRunAndLatches()
    {
        _harness.Reviews.Failure = new IOException("Synthetic read failure.");

        // The step 2 read fails first; let it pass once, then fail in the lease.
        var reads = 0;
        var failure = _harness.Reviews.Failure;
        _harness.Reviews.Failure = null;

        _harness.Movies.Revalidator = (_, _) =>
        {
            if (++reads == 1)
                _harness.Reviews.Failure = failure;

            return Task.CompletedTask;
        };

        var outcome = await ExecuteAsync();

        Assert.Equal(AutomationRunStatus.Failed, outcome.Status);
        Assert.Empty(_executor.Deletes);
        Assert.Equal(DeletionAuditOutcome.Refused, Assert.Single(Audits).Outcome);
        Assert.Single(await _harness.Runs.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies));
    }

    [Fact]
    public async Task Crash_AfterThePendingWrite_BlocksUntilTheRunIsAcknowledgedAndTheAttemptReviewed()
    {
        // The outcome write and every later run-store write fail, as if the process died after the DELETE.
        _harness.Audits.CompleteFailure = new IOException("Synthetic crash.");
        _harness.Runs.FailItemsAfter = 0;
        _harness.Runs.CompleteFailure = new IOException("Synthetic crash.");

        await ExecuteAsync();

        Assert.Equal(AutomationRunStatus.Running, _harness.Runs.SingleRun().Status);
        Assert.Equal(DeletionAuditOutcome.Pending, Assert.Single(Audits).Outcome);

        // Restart: new runner and scope, same stores. The sweep marks the run Interrupted.
        _harness.Audits.CompleteFailure = null;
        _harness.Runs.FailItemsAfter = null;
        _harness.Runs.CompleteFailure = null;
        Assert.Equal(1, await _harness.Runs.MarkInterruptedAsync(Now));

        var crashed = _harness.Runs.SingleRun();
        Assert.Equal(AutomationRunStatus.Interrupted, crashed.Status);

        _harness.Clock.UtcNow += TimeSpan.FromDays(2);

        // The preview measures as the provider does: now, with the space the earlier DELETE freed.
        _harness.Movies.PreviewFactory = () => Preview() with
        {
            FreeBytes = 50 * GiB + _executor.Deletes.Count * 4 * GiB,
            AsOfUtc = _harness.Clock.UtcNow,
        };

        async Task<AutomationRunOutcome> NextCycleAsync()
        {
            _harness.Movies.UseRun(CleanRun(_harness.Clock.UtcNow.AddMinutes(-5)));

            return await _harness.RunAsync(AutomationRunTrigger.Scheduled, _harness.Clock.UtcNow.AddMinutes(-10));
        }

        Assert.Equal(AutomationSkipReason.LatchedStop, (await NextCycleAsync()).SkipReason);

        await _harness.Runs.AcknowledgeAsync(crashed.Id, _harness.Clock.UtcNow);

        Assert.Equal(AutomationSkipReason.UnresolvedAttempt, (await NextCycleAsync()).SkipReason);

        await _harness.Reviews.ReviewAsync(Audits[0].Id, DeletionAuditResolution.ConfirmedNotDeleted);

        var resumed = await NextCycleAsync();

        Assert.Null(resumed.SkipReason);
        Assert.Equal(AutomationMode.Execute, _harness.Runs.Runs.Single(run => run.Id == resumed.RunId).Mode);
        Assert.Equal([1, 1], _executor.Deletes.Take(2));
    }

    [Fact]
    public async Task Tv_ExecutesWholeSeriesThroughTheTvExecutor()
    {
        _harness.Television.Policy = _harness.Movies.Policy;
        _harness.Television.Preview = Preview(Series(11), Series(12), Series(13));
        var tv = (AuditingExecutor)_harness.TelevisionExecutor;
        _harness.Television.MeasureFactory = () => Measurement(50 * GiB + tv.Deletes.Count * 4 * GiB, _harness.Clock.UtcNow);

        var outcome = await _harness.RunAsync(AutomationRunTrigger.Scheduled, library: AutomationLibrary.Television);

        Assert.Equal(AutomationStopReason.TargetReached, outcome.StopReason);
        Assert.Equal([11, 12, 13], tv.Deletes);
        Assert.Empty(_executor.Deletes);
        Assert.All(Audits, entry => Assert.Equal(DeletionMediaKind.Series, entry.MediaKind));
    }

    private static AutomationPreviewItem Series(int id) =>
        new(new SeriesPlanKey(id, 700 + id, 800 + id), id, 800 + id, 700 + id, $"Synthetic series {id}", 4 * GiB, 10);

    private static DeletionAuditEntry Entry(DeletionMediaKind kind, DeletionAuditOutcome outcome, bool sent) =>
        new()
        {
            Id = Guid.NewGuid(),
            MediaKind = kind,
            ManagerId = 500,
            TmdbId = 900,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now.AddDays(-3),
            Outcome = outcome,
            DeleteRequestSent = sent,
            SeasonNumber = kind == DeletionMediaKind.Season
                ? 1
                : null,
        };

    private static AutomationRunRecord SeededRun(AutomationRunStatus status, AutomationStopReason? reason) =>
        new()
        {
            Id = Guid.NewGuid(),
            Library = AutomationLibrary.Movies,
            Mode = AutomationMode.Execute,
            Trigger = AutomationRunTrigger.Scheduled,
            Status = status,
            StopReason = reason,
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 1,
            StartedUtc = Now.AddDays(-3),
        };
}
