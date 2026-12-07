using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Domain.Automation;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     The automation run store. Nothing can save an Execute policy yet, but the store does not check the mode
///     against a policy, so Execute runs are started directly.
/// </summary>
public sealed class AutomationRunRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    private AutomationRunRepository Repository => new(new TestDbContextFactory(_fixture.CreateContext));

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task StartRunAsync_KeepsACallerChosenId()
    {
        var chosen = Guid.NewGuid();

        var id = await Repository.StartRunAsync(Start() with
        {
            Id = chosen,
        });

        Assert.Equal(chosen, id);
        Assert.Equal(AutomationRunStatus.Running, (await Repository.GetAsync(chosen))?.Run.Status);
    }

    [Fact]
    public async Task StartRunAsync_SavesARunningRowWithEveryStartField()
    {
        var start = Start() with
        {
            Library = AutomationLibrary.Television,
            Mode = AutomationMode.DryRun,
            Trigger = AutomationRunTrigger.ManualDryRun,

            // A non-UTC offset is stored as the same instant.
            StartedUtc = new(2026, 12, 1, 19, 0, 0, TimeSpan.FromHours(10)),
            Warnings = AutomationRunWarnings.RankingPolicyNotApproved,
        };

        var id = await Repository.StartRunAsync(start);

        var detail = await Repository.GetAsync(id);

        Assert.NotNull(detail);
        Assert.Empty(detail.Items);

        Assert.Equivalent(new AutomationRunRecord
            {
                Id = id,
                Library = AutomationLibrary.Television,
                Mode = AutomationMode.DryRun,
                Trigger = AutomationRunTrigger.ManualDryRun,
                Status = AutomationRunStatus.Running,
                Warnings = AutomationRunWarnings.RankingPolicyNotApproved,
                AutomationPolicyVersion = start.AutomationPolicyVersion,
                RankingRunId = start.RankingRunId,
                RankingPolicyVersion = start.RankingPolicyVersion,
                MaxItemsPerRun = start.MaxItemsPerRun,
                MaxBytesPerRun = start.MaxBytesPerRun,
                TargetFreeBytes = start.TargetFreeBytes,
                StartedUtc = Now,
                StartFreeBytes = start.StartFreeBytes,
                StartTotalBytes = start.StartTotalBytes,
                StartMeasuredUtc = start.StartMeasuredUtc,
                ItemsPlanned = start.ItemsPlanned,
            },
            detail.Run,
            strict: true);

        Assert.Equal(TimeSpan.Zero, detail.Run.StartedUtc.Offset);
    }

    [Fact]
    public async Task CompleteRunAsync_MovesRunningToFinalExactlyOnceAndCountsDeletedAndWouldDeleteItems()
    {
        var id = await Repository.StartRunAsync(Start());

        await Repository.AddItemAsync(id, Item(0, AutomationItemOutcome.Deleted, 100));
        await Repository.AddItemAsync(id, Item(1, AutomationItemOutcome.WouldDelete, 200));
        await Repository.AddItemAsync(id, Item(2, AutomationItemOutcome.WouldRefuse, 400));
        await Repository.AddItemAsync(id, Item(3, AutomationItemOutcome.Refused, 800));
        await Repository.AddItemAsync(id, Item(4, AutomationItemOutcome.Failed, 1_600));
        await Repository.AddItemAsync(id, Item(5, AutomationItemOutcome.NotAttempted, 3_200));
        await Repository.AddItemAsync(id, Item(6, AutomationItemOutcome.ExcludedAntiChurn, 6_400));
        await Repository.AddItemAsync(id, Item(7, AutomationItemOutcome.Busy, 12_800));

        await Repository.CompleteRunAsync(id,
            AutomationRunStatus.Stopped,
            AutomationStopReason.ConsecutiveRefusals,
            null,
            5_000,
            Now.AddMinutes(3));

        var run = (await Repository.GetAsync(id))!.Run;

        Assert.Equal(AutomationRunStatus.Stopped, run.Status);
        Assert.Equal(AutomationStopReason.ConsecutiveRefusals, run.StopReason);
        Assert.Null(run.SkipReason);
        Assert.Equal(5_000, run.EndFreeBytes);
        Assert.Equal(Now.AddMinutes(3), run.CompletedUtc);
        Assert.Equal(2, run.ItemsDeleted);
        Assert.Equal(300, run.ExpectedBytesDeleted);

        await Assert.ThrowsAsync<AutomationRunStoreException>(() => Repository.CompleteRunAsync(id,
            AutomationRunStatus.Completed,
            AutomationStopReason.PlanExhausted,
            null,
            9_000,
            Now.AddMinutes(4)));

        Assert.Equivalent(run, (await Repository.GetAsync(id))!.Run, strict: true);
    }

    [Theory]
    [InlineData(AutomationRunStatus.Completed)]
    [InlineData(AutomationRunStatus.Stopped)]
    [InlineData(AutomationRunStatus.Failed)]
    [InlineData(AutomationRunStatus.Interrupted)]
    public async Task CompleteRunAsync_AcceptsEveryFinalStatusExceptSkipped(AutomationRunStatus status)
    {
        var id = await Repository.StartRunAsync(Start());

        await Repository.CompleteRunAsync(id, status, null, null, null, Now.AddMinutes(1));

        Assert.Equal(status, (await Repository.GetAsync(id))!.Run.Status);
    }

    [Fact]
    public async Task CompleteRunAsync_RecordsASkipReasonForARunThatStartedAndThenSkipped()
    {
        var id = await Repository.StartRunAsync(Start());

        await Repository.CompleteRunAsync(id,
            AutomationRunStatus.Completed,
            null,
            AutomationSkipReason.NoCandidates,
            null,
            Now.AddMinutes(1));

        var run = (await Repository.GetAsync(id))!.Run;
        Assert.Equal(AutomationSkipReason.NoCandidates, run.SkipReason);
        Assert.Equal(0, run.ItemsDeleted);
        Assert.Equal(0, run.ExpectedBytesDeleted);
    }

    [Theory]
    [InlineData(AutomationRunStatus.Running)]
    [InlineData(AutomationRunStatus.Skipped)]
    [InlineData((AutomationRunStatus)99)]
    public async Task CompleteRunAsync_WithANonFinalOrSkippedStatus_ThrowsAndLeavesTheRunRunning(
        AutomationRunStatus status)
    {
        var id = await Repository.StartRunAsync(Start());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.CompleteRunAsync(id, status, null, null, null, Now.AddMinutes(1)));

        var run = (await Repository.GetAsync(id))!.Run;
        Assert.Equal(AutomationRunStatus.Running, run.Status);
        Assert.Null(run.CompletedUtc);
    }

    [Fact]
    public async Task CompleteRunAsync_UnknownRun_Throws() =>
        await Assert.ThrowsAsync<AutomationRunStoreException>(() => Repository.CompleteRunAsync(Guid.NewGuid(),
            AutomationRunStatus.Completed,
            null,
            null,
            null,
            Now));

    [Fact]
    public async Task MarkInterruptedAsync_TouchesOnlyRunningRowsAndReturnsTheCount()
    {
        var running = await Repository.StartRunAsync(Start());

        var runningTv = await Repository.StartRunAsync(Start() with
        {
            Library = AutomationLibrary.Television,
        });

        var completed = await Repository.StartRunAsync(Start());
        await Repository.CompleteRunAsync(completed, AutomationRunStatus.Completed, null, null, 1, Now.AddMinutes(1));

        var skipped = await Repository.RecordSkippedAsync(Start(), AutomationSkipReason.KillSwitch);

        Assert.Equal(2, await Repository.MarkInterruptedAsync(Now.AddHours(1)));

        foreach (var id in new[] { running, runningTv })
        {
            var run = (await Repository.GetAsync(id))!.Run;
            Assert.Equal(AutomationRunStatus.Interrupted, run.Status);
            Assert.Equal(Now.AddHours(1), run.CompletedUtc);
            Assert.Null(run.StopReason);
        }

        var completedRun = (await Repository.GetAsync(completed))!.Run;
        Assert.Equal(AutomationRunStatus.Completed, completedRun.Status);
        Assert.Equal(Now.AddMinutes(1), completedRun.CompletedUtc);

        var skippedRun = (await Repository.GetAsync(skipped))!.Run;
        Assert.Equal(AutomationRunStatus.Skipped, skippedRun.Status);
        Assert.Equal(Now, skippedRun.CompletedUtc);

        Assert.Equal(0, await Repository.MarkInterruptedAsync(Now.AddHours(2)));
    }

    [Fact]
    public async Task MarkInterruptedAsync_CountsTheItemsTheRunRecordedBeforeItStopped()
    {
        var id = await Repository.StartRunAsync(Start());
        await Repository.AddItemAsync(id, Item(0, AutomationItemOutcome.WouldDelete, 10));
        await Repository.AddItemAsync(id, Item(1, AutomationItemOutcome.WouldRefuse, 20));
        await Repository.AddItemAsync(id, Item(2, AutomationItemOutcome.WouldDelete, 30));

        Assert.Equal(1, await Repository.MarkInterruptedAsync(Now.AddHours(1)));

        var run = (await Repository.GetAsync(id))!.Run;
        Assert.Equal(AutomationRunStatus.Interrupted, run.Status);
        Assert.Equal(2, run.ItemsDeleted);
        Assert.Equal(40, run.ExpectedBytesDeleted);
    }

    [Fact]
    public async Task RecordSkippedAsync_SavesAFinalSkippedRowWithReasonAndDetail()
    {
        var start = Start() with
        {
            RankingRunId = null,
            RankingPolicyVersion = null,
            StartFreeBytes = null,
            StartTotalBytes = null,
            StartMeasuredUtc = null,
        };

        var id = await Repository.RecordSkippedAsync(start,
            AutomationSkipReason.RecommendationsWithheld,
            "Storage data is stale.");

        var run = (await Repository.GetAsync(id))!.Run;

        Assert.Equal(AutomationRunStatus.Skipped, run.Status);
        Assert.Equal(AutomationSkipReason.RecommendationsWithheld, run.SkipReason);
        Assert.Equal("Storage data is stale.", run.SkipDetail);
        Assert.Null(run.StopReason);
        Assert.Equal(Now, run.CompletedUtc);
        Assert.Null(run.RankingRunId);
        Assert.Null(run.StartFreeBytes);

        // A skipped run is already final.
        await Assert.ThrowsAsync<AutomationRunStoreException>(() =>
            Repository.CompleteRunAsync(id, AutomationRunStatus.Completed, null, null, null, Now.AddMinutes(1)));
    }

    [Theory]
    [InlineData(AutomationSkipReason.ModeOff)]
    [InlineData(AutomationSkipReason.CoolDown)]
    [InlineData((AutomationSkipReason)99)]
    public async Task RecordSkippedAsync_ReasonsThatAreNeverRecorded_ThrowAndSaveNothing(AutomationSkipReason reason)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.RecordSkippedAsync(Start(), reason));

        Assert.Empty(await Repository.GetRecentAsync(10));
    }

    [Fact]
    public async Task RecordSkippedAsync_ByteLimitNotSet_RoundTripsThroughGetRecent()
    {
        var start = Start(mode: AutomationMode.DryRun) with
        {
            Trigger = AutomationRunTrigger.ManualDryRun,
            MaxBytesPerRun = null,
        };

        var id = await Repository.RecordSkippedAsync(start, AutomationSkipReason.ByteLimitNotSet);

        var run = Assert.Single(await Repository.GetRecentAsync(10));

        Assert.Equal(id, run.Id);
        Assert.Equal(AutomationRunStatus.Skipped, run.Status);
        Assert.Equal(AutomationSkipReason.ByteLimitNotSet, run.SkipReason);
        Assert.Null(run.SkipDetail);
        Assert.Null(run.MaxBytesPerRun);
    }

    [Fact]
    public async Task GetRecentAsync_ForOneLibrary_FiltersByLibraryAndSkippedNewestFirst()
    {
        var older = await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now.AddHours(-3)));
        var newer = await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now.AddHours(-2)));
        var skipped = await Repository.RecordSkippedAsync(
            Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now.AddHours(-1)),
            AutomationSkipReason.KillSwitch);
        await Repository.StartRunAsync(Start(AutomationLibrary.Television, AutomationMode.DryRun, Now));

        var withoutSkipped = await Repository.GetRecentAsync(10, AutomationLibrary.Movies, false);
        var withSkipped = await Repository.GetRecentAsync(10, AutomationLibrary.Movies, true);
        var limited = await Repository.GetRecentAsync(1, AutomationLibrary.Movies, false);

        Assert.Equal([newer, older], withoutSkipped.Select(run => run.Id));
        Assert.Equal([skipped, newer, older], withSkipped.Select(run => run.Id));
        Assert.Equal([newer], limited.Select(run => run.Id));
    }

    [Fact]
    public async Task RecordSkippedAsync_DetailOverFiveHundredCharacters_Throws()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.RecordSkippedAsync(Start(), AutomationSkipReason.RecommendationsWithheld, new('x', 501)));

        Assert.Empty(await Repository.GetRecentAsync(10));
    }

    [Fact]
    public async Task AddItemAsync_RoundTripsEveryFieldWithReasonsInOrder()
    {
        var id = await Repository.StartRunAsync(Start());

        var item = new AutomationRunItemRecord
        {
            Position = 0,
            MediaKind = DeletionMediaKind.Series,
            ManagerId = 7,
            TmdbId = 201,
            TvdbId = 101,
            Title = "Synthetic Series",
            ExpectedBytes = 1_234_567_890_123,
            CumulativeExpectedBytes = 2_234_567_890_123,
            RankingScore = 0.875,
            Outcome = AutomationItemOutcome.WouldRefuse,
            DeletionAuditId = Guid.NewGuid(),
            FreeBytesAfter = 42,
            ProjectedFreeBytesAfter = 3_000_000_000_000,
            RecordedUtc = new(2026, 12, 1, 19, 5, 0, TimeSpan.FromHours(10)),
            Reasons = ["zeta: Synthetic last.", "alpha: Synthetic first.", "mu: Synthetic middle."],
        };

        await Repository.AddItemAsync(id, item);

        var stored = Assert.Single((await Repository.GetAsync(id))!.Items);

        Assert.Equivalent(item, stored, strict: true);
        Assert.Equal(item.RecordedUtc, stored.RecordedUtc);
        Assert.Equal(item.Reasons, stored.Reasons);
    }

    [Fact]
    public async Task AddItemAsync_WithNullableFieldsUnset_RoundTripsNulls()
    {
        var id = await Repository.StartRunAsync(Start());

        await Repository.AddItemAsync(id, Item(0, AutomationItemOutcome.NotAttempted, 10));

        var stored = Assert.Single((await Repository.GetAsync(id))!.Items);
        Assert.Null(stored.TvdbId);
        Assert.Null(stored.Title);
        Assert.Null(stored.DeletionAuditId);
        Assert.Null(stored.FreeBytesAfter);
        Assert.Null(stored.ProjectedFreeBytesAfter);
        Assert.Empty(stored.Reasons);
    }

    [Fact]
    public async Task AddItemAsync_UnknownRun_Throws()
    {
        await Assert.ThrowsAsync<AutomationRunStoreException>(() =>
            Repository.AddItemAsync(Guid.NewGuid(), Item(0, AutomationItemOutcome.WouldDelete, 10)));

        await using var db = _fixture.CreateContext();
        Assert.Equal(0, await db.Set<AutomationRunItemEntity>().CountAsync());
    }

    [Fact]
    public async Task AddItemAsync_DuplicatePosition_ThrowsAndKeepsTheFirst()
    {
        var id = await Repository.StartRunAsync(Start());
        await Repository.AddItemAsync(id, Item(0, AutomationItemOutcome.WouldDelete, 10));

        await Assert.ThrowsAsync<AutomationRunStoreException>(() =>
            Repository.AddItemAsync(id, Item(0, AutomationItemOutcome.WouldRefuse, 20)));

        var stored = Assert.Single((await Repository.GetAsync(id))!.Items);
        Assert.Equal(AutomationItemOutcome.WouldDelete, stored.Outcome);
        Assert.Equal(10, stored.ExpectedBytes);
    }

    [Fact]
    public async Task AddItemAsync_RejectsANegativePositionAndUnknownEnums()
    {
        var id = await Repository.StartRunAsync(Start());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.AddItemAsync(id, Item(-1, AutomationItemOutcome.WouldDelete, 10)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            Repository.AddItemAsync(id, Item(0, (AutomationItemOutcome)99, 10)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.AddItemAsync(id,
            Item(0, AutomationItemOutcome.WouldDelete, 10) with
            {
                MediaKind = (DeletionMediaKind)99,
            }));

        Assert.Empty((await Repository.GetAsync(id))!.Items);
    }

    [Fact]
    public async Task GetAsync_ReturnsItemsInPositionOrderAndNullForAnUnknownRun()
    {
        var id = await Repository.StartRunAsync(Start());
        var other = await Repository.StartRunAsync(Start());

        await Repository.AddItemAsync(id, Item(2, AutomationItemOutcome.WouldDelete, 30));
        await Repository.AddItemAsync(id, Item(0, AutomationItemOutcome.WouldDelete, 10));
        await Repository.AddItemAsync(other, Item(0, AutomationItemOutcome.WouldDelete, 99));
        await Repository.AddItemAsync(id, Item(1, AutomationItemOutcome.WouldDelete, 20));

        var detail = await Repository.GetAsync(id);

        Assert.Equal([0, 1, 2], detail!.Items.Select(i => i.Position));
        Assert.Equal([10L, 20L, 30L], detail.Items.Select(i => i.ExpectedBytes));
        Assert.Null(await Repository.GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task GetLastStartAsync_ReturnsTheLatestNonSkippedStartOfTheLibraryAndMode()
    {
        Assert.Null(await Repository.GetLastStartAsync(AutomationLibrary.Movies, AutomationMode.DryRun));

        var first = await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now));
        await Repository.CompleteRunAsync(first, AutomationRunStatus.Completed, null, null, null, Now.AddMinutes(1));

        // Left Running, as a failed run-store write would leave it: it still counts toward the cool-down.
        await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now.AddHours(2)));

        await Repository.RecordSkippedAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now.AddHours(3)),
            AutomationSkipReason.KillSwitch);

        await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.Execute, Now.AddHours(4)));
        await Repository.StartRunAsync(Start(AutomationLibrary.Television, AutomationMode.DryRun, Now.AddHours(5)));

        await Repository.RecordSkippedAsync(Start(AutomationLibrary.Television, AutomationMode.Execute, Now),
            AutomationSkipReason.LatchedStop);

        Assert.Equal(Now.AddHours(2),
            await Repository.GetLastStartAsync(AutomationLibrary.Movies, AutomationMode.DryRun));

        Assert.Equal(Now.AddHours(4),
            await Repository.GetLastStartAsync(AutomationLibrary.Movies, AutomationMode.Execute));

        Assert.Equal(Now.AddHours(5),
            await Repository.GetLastStartAsync(AutomationLibrary.Television, AutomationMode.DryRun));

        Assert.Null(await Repository.GetLastStartAsync(AutomationLibrary.Television, AutomationMode.Execute));
    }

    [Fact]
    public async Task GetLastStartAsync_OrdersByStartTimeNotInsertionOrder()
    {
        await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now.AddHours(5)));
        await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now));

        Assert.Equal(Now.AddHours(5),
            await Repository.GetLastStartAsync(AutomationLibrary.Movies, AutomationMode.DryRun));
    }

    [Fact]
    public async Task GetUnacknowledgedBlockingRunsAsync_ReturnsOnlyUnreviewedLatchedExecuteRuns()
    {
        // Runs the startup sweep interrupts.
        var interrupted = await StartExecuteAsync();
        await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now));
        Assert.Equal(2, await Repository.MarkInterruptedAsync(Now.AddMinutes(1)));

        var failed = await FinishExecuteAsync(AutomationRunStatus.Failed, null);
        var running = await StartExecuteAsync();
        var spaceNotReclaimed = await FinishExecuteAsync(AutomationRunStatus.Stopped,
            AutomationStopReason.SpaceNotReclaimed);
        var deleteFailed = await FinishExecuteAsync(AutomationRunStatus.Stopped, AutomationStopReason.DeleteFailed);
        var auditUnavailable = await FinishExecuteAsync(AutomationRunStatus.Stopped,
            AutomationStopReason.AuditUnavailable);

        // Not blocking: a stop reason that does not latch, a clean end, or a skip.
        foreach (var reason in Enum
                     .GetValues<AutomationStopReason>()
                     .Where(reason => !AutomationStopRules.Latches(reason)))
            await FinishExecuteAsync(AutomationRunStatus.Stopped, reason);

        await FinishExecuteAsync(AutomationRunStatus.Stopped, null);
        await FinishExecuteAsync(AutomationRunStatus.Completed, AutomationStopReason.PlanExhausted);
        await Repository.RecordSkippedAsync(Start(), AutomationSkipReason.LatchedStop);

        // Not blocking: dry runs, whatever happened to them.
        foreach (var status in new[] { AutomationRunStatus.Failed, AutomationRunStatus.Stopped })
        {
            var dryRun = await Repository.StartRunAsync(Start(AutomationLibrary.Movies,
                AutomationMode.DryRun,
                Now));

            await Repository.CompleteRunAsync(dryRun,
                status,
                AutomationStopReason.DeleteFailed,
                null,
                null,
                Now.AddMinutes(2));
        }

        await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now));

        // Not blocking for movies: a TV run.
        var tvFailed = await Repository.StartRunAsync(Start(AutomationLibrary.Television,
            AutomationMode.Execute,
            Now));

        await Repository.CompleteRunAsync(tvFailed, AutomationRunStatus.Failed, null, null, null, Now.AddMinutes(2));

        // Not blocking: an acknowledged run.
        var acknowledged = await FinishExecuteAsync(AutomationRunStatus.Failed, null);
        await Repository.AcknowledgeAsync(acknowledged, Now.AddMinutes(3));

        var blocking = await Repository.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies);

        Assert.Equal([interrupted, failed, running, spaceNotReclaimed, deleteFailed, auditUnavailable],
            blocking.Select(run => run.Id));

        Assert.All(blocking, run => Assert.Null(run.AcknowledgedUtc));

        Assert.Equal([tvFailed],
            (await Repository.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Television)).Select(run => run.Id));

        // Acknowledging a run unblocks it.
        await Repository.AcknowledgeAsync(running, Now.AddMinutes(4));
        await Repository.AcknowledgeAsync(interrupted, Now.AddMinutes(4));

        Assert.Equal([failed, spaceNotReclaimed, deleteFailed, auditUnavailable],
            (await Repository.GetUnacknowledgedBlockingRunsAsync(AutomationLibrary.Movies)).Select(run => run.Id));
    }

    [Fact]
    public async Task AcknowledgeAsync_RejectsAnUnknownRunAndASecondAcknowledgement()
    {
        await Assert.ThrowsAsync<AutomationRunStoreException>(() =>
            Repository.AcknowledgeAsync(Guid.NewGuid(), Now));

        var id = await FinishExecuteAsync(AutomationRunStatus.Failed, null);
        await Repository.AcknowledgeAsync(id, Now.AddMinutes(1));

        await Assert.ThrowsAsync<AutomationRunStoreException>(() => Repository.AcknowledgeAsync(id, Now.AddMinutes(2)));

        Assert.Equal(Now.AddMinutes(1), (await Repository.GetAsync(id))!.Run.AcknowledgedUtc);

        await using var db = _fixture.CreateContext();
        Assert.Equal(1, await db.Set<AutomationRunReviewEntity>().CountAsync());
    }

    [Fact]
    public async Task GetRecentAsync_ReturnsTheNewestRunsFirstWithTheirAcknowledgement()
    {
        var middle = await Repository.StartRunAsync(Start(AutomationLibrary.Movies,
            AutomationMode.Execute,
            Now.AddHours(1)));

        var newest = await Repository.RecordSkippedAsync(Start(AutomationLibrary.Television,
                AutomationMode.DryRun,
                Now.AddHours(2)),
            AutomationSkipReason.NoCandidates);

        var oldest = await Repository.StartRunAsync(Start(AutomationLibrary.Movies, AutomationMode.DryRun, Now));

        await Repository.CompleteRunAsync(middle, AutomationRunStatus.Failed, null, null, null, Now.AddHours(1));
        await Repository.AcknowledgeAsync(middle, Now.AddHours(3));

        var recent = await Repository.GetRecentAsync(10);

        Assert.Equal([newest, middle, oldest], recent.Select(run => run.Id));
        Assert.Equal(new DateTimeOffset?[] { null, Now.AddHours(3), null }, recent.Select(run => run.AcknowledgedUtc));

        Assert.Equal([newest, middle], (await Repository.GetRecentAsync(2)).Select(run => run.Id));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Repository.GetRecentAsync(0));
    }

    [Fact]
    public async Task GetFinishedSinceAsync_ReturnsRunsCompletedAtOrAfterTheTimeInCompletionOrderWithOutcomeCounts()
    {
        // Started two days before the window; the startup sweep completes it inside the window.
        var interrupted = await Repository.StartRunAsync(Start(startedUtc: Now.AddDays(-2)));
        await Repository.AddItemAsync(interrupted, Item(0, AutomationItemOutcome.Deleted, 10));
        Assert.Equal(1, await Repository.MarkInterruptedAsync(Now.AddMinutes(2)));

        var before = await Repository.StartRunAsync(Start(startedUtc: Now.AddMinutes(-10)));
        await Repository.CompleteRunAsync(before, AutomationRunStatus.Completed, null, null, null, Now.AddSeconds(-1));

        var later = await Repository.StartRunAsync(Start(AutomationLibrary.Television,
            AutomationMode.DryRun,
            Now.AddMinutes(-5)));

        await Repository.AddItemAsync(later, Item(0, AutomationItemOutcome.WouldDelete, 10));
        await Repository.AddItemAsync(later, Item(1, AutomationItemOutcome.WouldDelete, 20));
        await Repository.AddItemAsync(later, Item(2, AutomationItemOutcome.WouldRefuse, 30));

        await Repository.CompleteRunAsync(later,
            AutomationRunStatus.Completed,
            AutomationStopReason.PlanExhausted,
            null,
            null,
            Now.AddMinutes(3));

        // Completed exactly at the start of the window.
        var atSince = await Repository.StartRunAsync(Start(startedUtc: Now.AddMinutes(-1)));
        await Repository.AddItemAsync(atSince, Item(0, AutomationItemOutcome.Deleted, 10));
        await Repository.AddItemAsync(atSince, Item(1, AutomationItemOutcome.Failed, 20));
        await Repository.AddItemAsync(atSince, Item(2, AutomationItemOutcome.Deleted, 30));

        await Repository.CompleteRunAsync(atSince,
            AutomationRunStatus.Stopped,
            AutomationStopReason.DeleteFailed,
            null,
            null,
            Now);

        // Neither a skipped run nor one still running is finished.
        await Repository.RecordSkippedAsync(Start(startedUtc: Now.AddMinutes(1)), AutomationSkipReason.KillSwitch);
        await Repository.StartRunAsync(Start(startedUtc: Now.AddMinutes(4)));

        var finished = await Repository.GetFinishedSinceAsync(Now);

        Assert.Equal([atSince, interrupted, later], finished.Select(run => run.Run.Id));

        Assert.Equal(AutomationRunStatus.Stopped, finished[0].Run.Status);
        Assert.Equal(2, finished[0].Count(AutomationItemOutcome.Deleted));
        Assert.Equal(1, finished[0].Count(AutomationItemOutcome.Failed));
        Assert.Equal(0, finished[0].Count(AutomationItemOutcome.Refused));
        Assert.Equal(2, finished[0].OutcomeCounts.Count);

        Assert.Equal(AutomationRunStatus.Interrupted, finished[1].Run.Status);
        Assert.Equal(Now.AddDays(-2), finished[1].Run.StartedUtc);
        Assert.Equal(Now.AddMinutes(2), finished[1].Run.CompletedUtc);
        Assert.Equal(1, finished[1].Count(AutomationItemOutcome.Deleted));

        Assert.Equal(AutomationMode.DryRun, finished[2].Run.Mode);
        Assert.Equal(2, finished[2].Count(AutomationItemOutcome.WouldDelete));
        Assert.Equal(1, finished[2].Count(AutomationItemOutcome.WouldRefuse));

        Assert.Empty(await Repository.GetFinishedSinceAsync(Now.AddMinutes(3).AddTicks(1)));
    }

    [Fact]
    public async Task GetFinishedSinceAsync_BoundsTheCompletionTimeInTheSqlRead()
    {
        var old = await Repository.StartRunAsync(Start(startedUtc: Now.AddDays(-3)));
        await Repository.CompleteRunAsync(old, AutomationRunStatus.Completed, null, null, null, Now.AddDays(-3));

        var recent = await Repository.StartRunAsync(Start(startedUtc: Now.AddMinutes(-1)));
        await Repository.CompleteRunAsync(recent, AutomationRunStatus.Completed, null, null, null, Now);

        var commands = new List<string>();
        var repository = new AutomationRunRepository(new TestDbContextFactory(() => _fixture.CreateContext(commands.Add)));

        var finished = await repository.GetFinishedSinceAsync(Now);

        Assert.Equal([recent], finished.Select(run => run.Run.Id));

        // The run read compares the completion time in SQL, so the old run never leaves the database.
        var runRead = Assert.Single(commands, command => command.Contains("FROM \"AutomationRuns\"", StringComparison.Ordinal));
        Assert.Contains("strftime('%s', \"CompletedUtc\")", runRead, StringComparison.Ordinal);

        // Every completion time this store writes is one SQLite can parse, so the bound applies to all of them.
        await using var db = _fixture.CreateContext();

        var unparsed = await db
            .Database
            .SqlQueryRaw<int>(
                "SELECT COUNT(*) AS Value FROM \"AutomationRuns\" WHERE \"CompletedUtc\" IS NOT NULL AND strftime('%s', \"CompletedUtc\") IS NULL")
            .SingleAsync();

        Assert.Equal(0, unparsed);
    }

    [Fact]
    public async Task GetFinishedSinceAsync_KeepsTheExactWindowAcrossFractionsAndOffsets()
    {
        var since = Now.AddTicks(5_000_000);

        var tickBefore = await FinishAtAsync(since.AddTicks(-1));
        var atSince = await FinishAtAsync(since);
        var tickAfter = await FinishAtAsync(since.AddTicks(1));
        var secondBefore = await FinishAtAsync(since.AddSeconds(-1));

        // Rows written with an offset: the text of the first sorts before the window's start although its instant is
        // inside it, so a text comparison would drop it; the second is the reverse.
        var behindUtc = await FinishAtAsync(Now);
        await SetCompletedTextAsync(behindUtc, "2026-12-01 01:00:00.5000001-08:00");

        var aheadOfUtc = await FinishAtAsync(Now);
        await SetCompletedTextAsync(aheadOfUtc, "2026-12-01 19:00:00.4999999+10:00");

        var finished = await Repository.GetFinishedSinceAsync(since);

        Assert.Equal([atSince, tickAfter, behindUtc], finished.Select(run => run.Run.Id));
        Assert.DoesNotContain(tickBefore, finished.Select(run => run.Run.Id));
        Assert.DoesNotContain(secondBefore, finished.Select(run => run.Run.Id));
        Assert.DoesNotContain(aheadOfUtc, finished.Select(run => run.Run.Id));
        Assert.Equal(since.AddTicks(1), finished[2].Run.CompletedUtc);
    }

    private async Task<Guid> FinishAtAsync(DateTimeOffset completedUtc)
    {
        var id = await Repository.StartRunAsync(Start(startedUtc: completedUtc.AddMinutes(-1)));
        await Repository.CompleteRunAsync(id, AutomationRunStatus.Completed, null, null, null, completedUtc);

        return id;
    }

    private async Task SetCompletedTextAsync(Guid runId, string text)
    {
        await using var db = _fixture.CreateContext();

        Assert.Equal(1,
            await db.Database.ExecuteSqlAsync(
                $"UPDATE \"AutomationRuns\" SET \"CompletedUtc\" = {text} WHERE \"Id\" = {runId}"));
    }

    private async Task<Guid> StartExecuteAsync() =>
        await Repository.StartRunAsync(Start());

    private async Task<Guid> FinishExecuteAsync(AutomationRunStatus status, AutomationStopReason? reason)
    {
        var id = await StartExecuteAsync();
        await Repository.CompleteRunAsync(id, status, reason, null, null, Now.AddMinutes(2));

        return id;
    }

    private static AutomationRunStart Start(
        AutomationLibrary library = AutomationLibrary.Movies,
        AutomationMode mode = AutomationMode.Execute,
        DateTimeOffset? startedUtc = null) =>
        new()
        {
            Library = library,
            Mode = mode,
            Trigger = AutomationRunTrigger.Scheduled,
            StartedUtc = startedUtc ?? Now,
            AutomationPolicyVersion = 3,
            RankingRunId = Guid.NewGuid(),
            RankingPolicyVersion = 5,
            MaxItemsPerRun = 4,
            MaxBytesPerRun = 50_000,
            TargetFreeBytes = 20_000,
            StartFreeBytes = 10_000,
            StartTotalBytes = 100_000,
            StartMeasuredUtc = (startedUtc ?? Now).AddSeconds(-30),
            ItemsPlanned = 2,
        };

    private static AutomationRunItemRecord Item(int position, AutomationItemOutcome outcome, long bytes) =>
        new()
        {
            Position = position,
            MediaKind = DeletionMediaKind.Movie,
            ManagerId = 40 + position,
            TmdbId = 600 + position,
            ExpectedBytes = bytes,
            CumulativeExpectedBytes = bytes,
            RankingScore = 1,
            Outcome = outcome,
            RecordedUtc = Now,
        };
}
