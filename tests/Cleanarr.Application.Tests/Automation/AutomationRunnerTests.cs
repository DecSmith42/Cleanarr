using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Domain.Automation;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Automation;

/// <summary>The dry-run runner once it has a plan: item outcomes, the projection, stop reasons and the per-item check.</summary>
public sealed class AutomationRunnerTests
{
    [Fact]
    public async Task EveryItemWouldDelete_ProjectsToTheTargetAndCompletes()
    {
        var harness = new RunnerHarness();

        var outcome = await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(new(run.Id, AutomationRunStatus.Completed, AutomationStopReason.TargetProjected, null), outcome);
        Assert.Equal(AutomationRunStatus.Completed, run.Status);
        Assert.Equal(AutomationStopReason.TargetProjected, run.StopReason);
        Assert.Equal(AutomationMode.DryRun, run.Mode);
        Assert.Equal(AutomationRunTrigger.ManualDryRun, run.Trigger);
        Assert.Equal(AutomationRunWarnings.None, run.Warnings);
        Assert.Equal(1, run.AutomationPolicyVersion);
        Assert.Equal(harness.Movies.LatestCompletedRun!.RunId, run.RankingRunId);
        Assert.Equal(3, run.RankingPolicyVersion);
        Assert.Equal(5, run.MaxItemsPerRun);
        Assert.Equal(100 * GiB, run.MaxBytesPerRun);
        Assert.Equal(60 * GiB, run.TargetFreeBytes);
        Assert.Equal(50 * GiB, run.StartFreeBytes);
        Assert.Equal(1_000 * GiB, run.StartTotalBytes);
        Assert.Equal(Now.AddMinutes(-1), run.StartMeasuredUtc);
        Assert.Equal(3, run.ItemsPlanned);
        Assert.Equal(3, run.ItemsDeleted);
        Assert.Equal(12 * GiB, run.ExpectedBytesDeleted);

        // The projection: start free bytes plus the expected bytes of each WouldDelete item, never a measurement.
        Assert.Equal(62 * GiB, run.EndFreeBytes);
        Assert.All(items, item => Assert.Equal(AutomationItemOutcome.WouldDelete, item.Outcome));
        Assert.Equal([0, 1, 2], items.Select(item => item.Position));
        Assert.Equal([54 * GiB, 58 * GiB, 62 * GiB], items.Select(item => item.ProjectedFreeBytesAfter));
        Assert.Equal([4 * GiB, 8 * GiB, 12 * GiB], items.Select(item => item.CumulativeExpectedBytes));
        Assert.Equal([601, 602, 603], items.Select(item => item.TmdbId));
        Assert.All(items, item => Assert.Null(item.FreeBytesAfter));
        Assert.All(items, item => Assert.Null(item.DeletionAuditId));

        Assert.Equal([harness.Movies.LatestCompletedRun.RunId], harness.Movies.PreviewRunIds);

        // Each item goes through revalidation with a throwaway automated context pinned to the run.
        Assert.Equal([1, 2, 3], harness.Movies.Revalidations.Select(entry => entry.Item.ManagerId));

        Assert.All(harness.Movies.Revalidations,
            entry =>
            {
                Assert.Equal(DeletionTrigger.Automated, entry.Audit.Trigger);
                Assert.Equal(run.Id, entry.Audit.AutomationRunId);
                Assert.Equal(1, entry.Audit.AutomationPolicyVersion);
                Assert.Equal(entry.Item.TmdbId, entry.Audit.TmdbId);
            });

        Assert.Empty(harness.Audits.Entries);
        Assert.Null(harness.RunControl.ActiveLibrary);
        Assert.Null(harness.RunControl.ActiveRunId);
    }

    [Fact]
    public async Task RunRegistersWithRunControlWhileItemsRun()
    {
        var harness = new RunnerHarness();
        AutomationLibrary? active = null;
        Guid? activeRunId = null;

        harness.Movies.Revalidator = (_, _) =>
        {
            active = harness.RunControl.ActiveLibrary;
            activeRunId = harness.RunControl.ActiveRunId;

            return Task.CompletedTask;
        };

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationLibrary.Movies, active);
        Assert.Equal(outcome.RunId, activeRunId);
        Assert.Null(harness.RunControl.ActiveLibrary);
    }

    [Fact]
    public async Task WouldRefuse_RecordsReasonsAndAddsNothingToTheProjection()
    {
        var harness = new RunnerHarness();
        harness.Movies.Revalidator = Refuse([1], "synthetic-veto", "synthetic-data-unavailable");

        await harness.RunAsync();

        var (_, items) = harness.Single();
        Assert.Equal(AutomationItemOutcome.WouldRefuse, items[0].Outcome);
        Assert.Equal(["synthetic-veto", "synthetic-data-unavailable"], items[0].Reasons);
        Assert.Null(items[0].ProjectedFreeBytesAfter);
        Assert.Equal([AutomationItemOutcome.WouldDelete, AutomationItemOutcome.WouldDelete], items.Skip(1).Select(i => i.Outcome));
        Assert.Equal([54 * GiB, 58 * GiB], items.Skip(1).Select(item => item.ProjectedFreeBytesAfter));
        Assert.All(items.Skip(1), item => Assert.Empty(item.Reasons));
    }

    /// <summary>
    ///     Regression: the plan was cut at the projected target, but a refusal kept the projection below it. Every item
    ///     was processed, so the run must end PlanExhausted (design 08 section 8.2 step 12), not claim TargetProjected.
    /// </summary>
    [Fact]
    public async Task RefusedItemInAPlanCutAtTheTarget_EndsPlanExhaustedNotTargetProjected()
    {
        var harness = new RunnerHarness();
        harness.Movies.Revalidator = Refuse([2]);

        var outcome = await harness.RunAsync();

        var (run, _) = harness.Single();
        Assert.Equal(AutomationStopReason.PlanExhausted, outcome.StopReason);
        Assert.Equal(AutomationStopReason.PlanExhausted, run.StopReason);
        Assert.Equal(AutomationRunStatus.Completed, run.Status);
        Assert.Equal(58 * GiB, run.EndFreeBytes);
        Assert.True(run.EndFreeBytes < run.TargetFreeBytes);
    }

    [Fact]
    public async Task IdentityChanged_IsRecordedAndTheRunContinues()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = (item, _) => item.ManagerId == 2
            ? Task.FromException(new DeletionIdentityChangedException("Synthetic identity change."))
            : Task.CompletedTask;

        await harness.RunAsync();

        var (_, items) = harness.Single();

        Assert.Equal([AutomationItemOutcome.WouldDelete, AutomationItemOutcome.WouldBeIdentityChanged, AutomationItemOutcome.WouldDelete],
            items.Select(item => item.Outcome));

        Assert.Null(items[1].ProjectedFreeBytesAfter);
        Assert.Empty(items[1].Reasons);
        Assert.Equal(58 * GiB, items[2].ProjectedFreeBytesAfter);
    }

    [Fact]
    public async Task MaxItemsCut_StopsWithMaxItemsReached()
    {
        var harness = new RunnerHarness();
        harness.Movies.Policy = WithLimits(harness.Movies.Policy, maxItems: 2);

        var outcome = await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(AutomationRunStatus.Stopped, outcome.Status);
        Assert.Equal(AutomationStopReason.MaxItemsReached, run.StopReason);
        Assert.Equal(AutomationRunStatus.Stopped, run.Status);
        Assert.Equal(2, run.ItemsPlanned);
        Assert.Equal(2, items.Count);
        Assert.Equal(58 * GiB, run.EndFreeBytes);
    }

    [Fact]
    public async Task MaxBytesCut_StopsWithMaxBytesReached()
    {
        var harness = new RunnerHarness();
        harness.Movies.Policy = WithLimits(harness.Movies.Policy, maxBytes: 9 * GiB);

        await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(AutomationRunStatus.Stopped, run.Status);
        Assert.Equal(AutomationStopReason.MaxBytesReached, run.StopReason);
        Assert.Equal(2, items.Count);
    }

    [Fact]
    public async Task EveryCandidatePlannedWithoutReachingTheTarget_CompletesPlanExhausted()
    {
        var harness = new RunnerHarness();
        harness.Movies.Preview = Preview(Movie(1), Movie(2));

        var outcome = await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
        Assert.Equal(AutomationStopReason.PlanExhausted, run.StopReason);
        Assert.Equal(2, items.Count);
        Assert.Equal(58 * GiB, run.EndFreeBytes);
    }

    [Fact]
    public async Task ThreeConsecutiveRefusals_StopTheRunAndTheRestAreNotAttempted()
    {
        var harness = FiveItemHarness();
        harness.Movies.Revalidator = Refuse([1, 2, 3]);

        var outcome = await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(AutomationRunStatus.Stopped, outcome.Status);
        Assert.Equal(AutomationStopReason.ConsecutiveRefusals, run.StopReason);
        Assert.Equal(3, harness.Movies.Revalidations.Count);

        Assert.Equal([
                AutomationItemOutcome.WouldRefuse,
                AutomationItemOutcome.WouldRefuse,
                AutomationItemOutcome.WouldRefuse,
                AutomationItemOutcome.NotAttempted,
                AutomationItemOutcome.NotAttempted,
            ],
            items.Select(item => item.Outcome));

        Assert.Equal([16 * GiB, 20 * GiB], items.Skip(3).Select(item => item.CumulativeExpectedBytes));
        Assert.Equal(50 * GiB, run.EndFreeBytes);
    }

    [Fact]
    public async Task IdentityChangesCountTowardConsecutiveRefusals()
    {
        var harness = FiveItemHarness();

        harness.Movies.Revalidator = (item, _) => item.ManagerId switch
        {
            1 or 3 => Task.FromException(new DeletionRefusedException(["synthetic-veto"])),
            2 => Task.FromException(new DeletionIdentityChangedException("Synthetic identity change.")),
            _ => Task.CompletedTask,
        };

        await harness.RunAsync();

        Assert.Equal(AutomationStopReason.ConsecutiveRefusals, harness.Single().Run.StopReason);
    }

    [Fact]
    public async Task WouldDeleteResetsTheConsecutiveRefusalCount()
    {
        var harness = FiveItemHarness();
        harness.Movies.Revalidator = Refuse([1, 2, 4, 5]);

        await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(AutomationStopReason.PlanExhausted, run.StopReason);
        Assert.Equal(AutomationRunStatus.Completed, run.Status);
        Assert.DoesNotContain(items, item => item.Outcome == AutomationItemOutcome.NotAttempted);
    }

    [Fact]
    public async Task UnexpectedRevalidatorException_FailsTheRunAndRecordsTheRestNotAttempted()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = (item, _) => item.ManagerId == 2
            ? Task.FromException(new HttpRequestException("Synthetic transport failure."))
            : Task.CompletedTask;

        var outcome = await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(new(run.Id, AutomationRunStatus.Failed, null, null), outcome);
        Assert.Equal(AutomationRunStatus.Failed, run.Status);
        Assert.Null(run.StopReason);
        Assert.Null(run.EndFreeBytes);

        Assert.Equal([AutomationItemOutcome.WouldDelete, AutomationItemOutcome.NotAttempted, AutomationItemOutcome.NotAttempted],
            items.Select(item => item.Outcome));

        Assert.Null(harness.RunControl.ActiveLibrary);
    }

    [Fact]
    public async Task RunRowWriteFailure_ThrowsAndRecordsNothing()
    {
        var harness = new RunnerHarness();
        harness.Runs.StartFailure = new InvalidOperationException("Synthetic write failure.");

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.RunAsync());

        Assert.Empty(harness.Runs.Runs);
        Assert.Empty(harness.Movies.Revalidations);
        Assert.Null(harness.RunControl.ActiveLibrary);
    }

    [Fact]
    public async Task PausePersistedMidRun_StopsWithKillSwitchBeforeTheNextItem()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = async (_, _) =>
        {
            if (harness.Movies.Revalidations.Count == 1)
                await harness.Control.SetPausedAsync(true, Now);
        };

        var outcome = await harness.RunAsync();

        AssertStoppedAfterFirstItem(harness, outcome, AutomationStopReason.KillSwitch);
    }

    [Fact]
    public async Task AutomationPolicySavedMidRun_StopsWithPolicyChanged()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = (_, _) =>
        {
            harness.Movies.Policy = harness.Movies.Policy with
            {
                Version = 2,
            };

            return Task.CompletedTask;
        };

        var outcome = await harness.RunAsync();

        AssertStoppedAfterFirstItem(harness, outcome, AutomationStopReason.PolicyChanged);
    }

    [Fact]
    public async Task RankingPolicyChangedMidRun_StopsWithRankingChanged()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = (_, _) =>
        {
            harness.Movies.RankingPolicy = harness.Movies.RankingPolicy with
            {
                Version = 4,
            };

            return Task.CompletedTask;
        };

        var outcome = await harness.RunAsync();

        AssertStoppedAfterFirstItem(harness, outcome, AutomationStopReason.RankingChanged);
    }

    [Fact]
    public async Task NewCompletedRankingMidRun_StopsWithRankingChanged()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = (_, _) =>
        {
            harness.Movies.LatestCompletedRun = CleanRun(Now.AddMinutes(-5));

            return Task.CompletedTask;
        };

        var outcome = await harness.RunAsync();

        AssertStoppedAfterFirstItem(harness, outcome, AutomationStopReason.RankingChanged);
    }

    [Fact]
    public async Task HostStoppingBetweenItems_StopsWithHostStopping()
    {
        var harness = new RunnerHarness();
        using var stopping = new CancellationTokenSource();

        harness.Movies.Revalidator = async (_, _) =>
        {
            if (harness.Movies.Revalidations.Count == 1)
                await stopping.CancelAsync();
        };

        var outcome = await harness.RunAsync(hostStopping: stopping.Token);

        AssertStoppedAfterFirstItem(harness, outcome, AutomationStopReason.HostStopping);
    }

    [Fact]
    public async Task HostStoppingDuringRevalidation_CancelsItAndStopsWithHostStopping()
    {
        var harness = new RunnerHarness();
        using var stopping = new CancellationTokenSource();

        harness.Movies.Revalidator = async (_, token) =>
        {
            await stopping.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };

        var outcome = await harness.RunAsync(hostStopping: stopping.Token);

        AssertStoppedBeforeAnyItem(harness, outcome, AutomationStopReason.HostStopping);
    }

    [Theory]
    [InlineData(AutomationStopReason.PolicyChanged)]
    [InlineData(AutomationStopReason.KillSwitch)]
    public async Task RequestStopDuringRevalidation_CancelsItAndStopsWithTheRequestedReason(AutomationStopReason reason)
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = async (_, token) =>
        {
            harness.RunControl.RequestStop(AutomationLibrary.Movies, reason);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };

        var outcome = await harness.RunAsync();

        AssertStoppedBeforeAnyItem(harness, outcome, reason);
        Assert.Single(harness.Movies.Revalidations);
    }

    [Fact]
    public async Task PersistedPauseWinsOverTheRequestedReasonDuringRevalidation()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = async (_, token) =>
        {
            await harness.Control.SetPausedAsync(true, Now);
            harness.RunControl.RequestStop(AutomationLibrary.Movies, AutomationStopReason.PolicyChanged);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };

        var outcome = await harness.RunAsync();

        AssertStoppedBeforeAnyItem(harness, outcome, AutomationStopReason.KillSwitch);
    }

    [Fact]
    public async Task RequestStopBetweenItems_StopsBeforeTheNextItem()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = (_, _) =>
        {
            harness.RunControl.RequestStop(AutomationLibrary.Movies, AutomationStopReason.PolicyChanged);

            return Task.CompletedTask;
        };

        var outcome = await harness.RunAsync();

        AssertStoppedAfterFirstItem(harness, outcome, AutomationStopReason.PolicyChanged);
    }

    [Fact]
    public async Task RequestStopForTheOtherLibrary_DoesNotStopTheRun()
    {
        var harness = new RunnerHarness();

        harness.Movies.Revalidator = (_, _) =>
        {
            harness.RunControl.RequestStop(AutomationLibrary.Television, AutomationStopReason.PolicyChanged);

            return Task.CompletedTask;
        };

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationStopReason.TargetProjected, outcome.StopReason);
        Assert.Equal(3, harness.Movies.Revalidations.Count);
    }

    [Fact]
    public async Task FailingReadInThePerItemCheck_FailsTheRunNeverPasses()
    {
        var harness = new RunnerHarness();

        // The first read is the run's own gate; the second is the check before item 1; the third fails.
        harness.Control.FailAfterReads = 2;

        var outcome = await harness.RunAsync();

        var (run, items) = harness.Single();
        Assert.Equal(AutomationRunStatus.Failed, outcome.Status);
        Assert.Equal(AutomationRunStatus.Failed, run.Status);
        Assert.Single(harness.Movies.Revalidations);

        Assert.Equal([AutomationItemOutcome.WouldDelete, AutomationItemOutcome.NotAttempted, AutomationItemOutcome.NotAttempted],
            items.Select(item => item.Outcome));
    }

    [Fact]
    public async Task UnresolvedDeletionAttempt_NeverStopsADryRun()
    {
        var harness = new RunnerHarness();

        await harness.Audits.AddAsync(new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 99,
            TmdbId = 699,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now.AddDays(-1),
            Outcome = DeletionAuditOutcome.Failed,
            DeleteRequestSent = true,
        });

        await harness.Audits.AddAsync(new()
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 98,
            TmdbId = 698,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = Now.AddDays(-1),
            Outcome = DeletionAuditOutcome.Pending,
        });

        Assert.Equal(2, (await harness.Audits.GetUnresolvedSentAttemptsAsync(null)).Count);

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationStopReason.TargetProjected, outcome.StopReason);
        Assert.Equal(3, harness.Movies.Revalidations.Count);
    }

    private static void AssertStoppedAfterFirstItem(
        RunnerHarness harness,
        AutomationRunOutcome outcome,
        AutomationStopReason reason)
    {
        var (run, items) = harness.Single();
        Assert.Equal(new(run.Id, AutomationRunStatus.Stopped, reason, null), outcome);
        Assert.Equal(AutomationRunStatus.Stopped, run.Status);
        Assert.Equal(reason, run.StopReason);
        Assert.Single(harness.Movies.Revalidations);

        Assert.Equal([AutomationItemOutcome.WouldDelete, AutomationItemOutcome.NotAttempted, AutomationItemOutcome.NotAttempted],
            items.Select(item => item.Outcome));

        Assert.Equal(54 * GiB, run.EndFreeBytes);
        Assert.Null(harness.RunControl.ActiveLibrary);
    }

    private static void AssertStoppedBeforeAnyItem(
        RunnerHarness harness,
        AutomationRunOutcome outcome,
        AutomationStopReason reason)
    {
        var (run, items) = harness.Single();
        Assert.Equal(new(run.Id, AutomationRunStatus.Stopped, reason, null), outcome);
        Assert.Equal(reason, run.StopReason);
        Assert.Equal(3, items.Count);
        Assert.All(items, item => Assert.Equal(AutomationItemOutcome.NotAttempted, item.Outcome));
        Assert.Equal(50 * GiB, run.EndFreeBytes);
        Assert.Null(harness.RunControl.ActiveLibrary);
    }

    /// <summary>Five 4 GiB items against an 80 GiB target: every item is planned and the plan ends exhausted.</summary>
    private static RunnerHarness FiveItemHarness()
    {
        var harness = new RunnerHarness();
        harness.Movies.Preview = Preview(Movie(1), Movie(2), Movie(3), Movie(4), Movie(5));

        harness.Movies.Policy = harness.Movies.Policy with
        {
            TargetFreeBytes = 80 * GiB,
        };

        return harness;
    }

    internal static AutomationPolicySettings WithLimits(
        AutomationPolicySettings policy,
        int? maxItems = null,
        long? maxBytes = null) =>
        policy with
        {
            Limits = policy.Limits with
            {
                MaxItemsPerRun = maxItems ?? policy.Limits.MaxItemsPerRun,
                MaxBytesPerRun = maxBytes ?? policy.Limits.MaxBytesPerRun,
            },
        };

    internal static Func<AutomationPreviewItem, CancellationToken, Task> Refuse(
        int[] managerIds,
        params string[] reasons) =>
        (item, _) => managerIds.Contains(item.ManagerId)
            ? Task.FromException(new DeletionRefusedException(reasons.Length == 0
                ? ["synthetic-veto"]
                : reasons))
            : Task.CompletedTask;
}
