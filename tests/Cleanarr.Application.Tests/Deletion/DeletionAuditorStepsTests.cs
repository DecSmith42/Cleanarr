using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Tests.Automation;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Deletion;

/// <summary>
///     <see cref="DeletionAuditor.ExecuteStepsAsync" />, the multi-step season attempt (design 06 sections 11.3 and 12).
///     The single-request path keeps its own tests in <see cref="DeletionAuditorTests" />.
/// </summary>
public sealed class DeletionAuditorStepsTests
{
    private const int SeriesId = 7;
    private static readonly DateTimeOffset Now = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly HttpRequestException ConnectionReset = new("Connection reset.");

    private readonly MutableClock _clock = new(Now);
    private readonly LiveDeletionAttempts _live = new();
    private readonly List<string> _sent = [];
    private readonly MemoryDeletionAuditStore _store = new();

    [Fact]
    public async Task EveryStepSucceeds_UnmonitorsFirstThenDeletesEachFileAndRecordsDeleted()
    {
        var result = await RunAsync(Plan(true, 7001, 7002));

        Assert.Equal(["monitor", "file:7001", "file:7002"], _sent);
        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.True(result.OutcomeRecorded);
        Assert.Null(result.FailureCategory);
        Assert.Equal(new DeletionPostCheck(0, 0), result.PostCheck);

        Assert.Equal(["add-steps", "sent:0", "result:0", "sent:1", "result:1", "sent:2", "result:2", "complete-steps"],
            _store.Writes);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Season, entry.MediaKind);
        Assert.Equal(SeriesId, entry.ManagerId);
        Assert.True(entry.DeleteRequestSent);
        Assert.Equal(0, entry.PostCheckRemainingFileCount);
        Assert.Equal(0, entry.PostCheckNewFileCount);
        Assert.Equal(Now, entry.CompletedUtc);
        Assert.All(entry.Steps, step => Assert.Equal(DeletionStepState.Succeeded, step.State));
        Assert.Equal(entry.Steps, result.Steps);
    }

    [Fact]
    public async Task WriteAhead_RecordsEveryStepPlannedWithFileIdsSizesAndAnEpisodeCountOnly()
    {
        IReadOnlyList<DeletionAuditStep>? planned = null;
        bool? sentFlag = null;

        _store.AddWithStepsFailure = entry =>
        {
            planned = entry.Steps;
            sentFlag = entry.DeleteRequestSent;

            return null;
        };

        var context = Context(DeletionMonitoringChoice.UnmonitorSeasonEpisodes);

        await RunAsync(Plan(true, 7001, 7002),
            context: context,
            revalidate: plan =>
            {
                context.Title = "Synthetic Series";
                context.RecycleBinConfigured = true;
                context.SonarrAutoUnmonitor = false;

                return plan;
            });

        Assert.False(sentFlag);
        Assert.NotNull(planned);
        Assert.All(planned, step => Assert.Equal(DeletionStepState.Planned, step.State));
        Assert.Equal([0, 1, 2], planned.Select(step => step.Position));

        Assert.Equal([DeletionStepKind.UnmonitorEpisodes, DeletionStepKind.DeleteEpisodeFile, DeletionStepKind.DeleteEpisodeFile],
            planned.Select(step => step.Kind));

        Assert.Equal(3, planned[0].EpisodeCount);
        Assert.Null(planned[0].EpisodeFileId);
        Assert.Equal([7001, 7002], planned.Skip(1).Select(step => step.EpisodeFileId!.Value));
        Assert.Equal([1001L, 1002L], planned.Skip(1).Select(step => step.SizeBytes!.Value));
        Assert.All(planned.Skip(1), step => Assert.Null(step.EpisodeCount));

        var entry = _store.Single();
        Assert.Equal(2, entry.SeasonNumber);
        Assert.Equal(DeletionMonitoringChoice.UnmonitorSeasonEpisodes, entry.MonitoringChoice);
        Assert.True(entry.RecycleBinConfigured);
        Assert.False(entry.SonarrAutoUnmonitor);
        Assert.Equal("Synthetic Series", entry.Title);
        Assert.Equal(101, entry.TvdbId);
    }

    [Fact]
    public async Task LeaveUnchanged_SendsNoMonitoringStep()
    {
        var result = await RunAsync(Plan(false, 7001), Context(DeletionMonitoringChoice.LeaveUnchanged));

        Assert.Equal(["file:7001"], _sent);
        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Equal(DeletionMonitoringChoice.LeaveUnchanged, _store.Single().MonitoringChoice);
    }

    [Fact]
    public async Task DeleteRequestSent_StaysFalseThroughTheUnmonitorStepAndBecomesTrueWithTheFirstFileStep()
    {
        var flagWhileSending = new List<bool>();

        await RunAsync(Plan(true, 7001, 7002),
            execute: step =>
            {
                flagWhileSending.Add(_store.Single().DeleteRequestSent);

                return DeletionStepResult.Succeeded;
            });

        Assert.Equal([false, true, true], flagWhileSending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnmonitorFailureOrUnknown_DeletesNothingAndRecordsFailedWithNoDeleteSent(bool throws)
    {
        var result = await RunAsync(Plan(true, 7001, 7002),
            execute: step => throws
                ? throw ConnectionReset
                : DeletionStepResult.Failed(DeletionFailureCategory.ServiceUnavailable));

        Assert.Equal(["monitor"], _sent);
        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.False(entry.DeleteRequestSent);
        Assert.Equal(DeletionFailureCategory.ServiceUnavailable, entry.FailureCategory);
        Assert.Null(entry.PostCheckRemainingFileCount);

        Assert.Equal(throws
                ? DeletionStepState.Unknown
                : DeletionStepState.Failed,
            entry.Steps[0].State);

        Assert.All(entry.Steps.Skip(1), step =>
        {
            Assert.Equal(DeletionStepState.NotAttempted, step.State);
            Assert.Equal(DeletionFailureCategory.ServiceUnavailable, step.FailureCategory);
        });

        Assert.False(DeletionAttemptResolution.MayNeedReview(entry.Outcome, entry.DeleteRequestSent));
    }

    [Fact]
    public async Task AFaultOnALaterFile_LeavesTheEarlierFilesDeletedAndTheRestNotAttempted()
    {
        var result = await RunAsync(Plan(true, 7001, 7002, 7003),
            execute: step => step.EpisodeFileId == 7002
                ? DeletionStepResult.Failed(DeletionFailureCategory.ServiceUnavailable)
                : DeletionStepResult.Succeeded);

        Assert.Equal(["monitor", "file:7001", "file:7002"], _sent);
        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Incomplete, entry.Outcome);
        Assert.True(entry.DeleteRequestSent);

        Assert.Equal([DeletionStepState.Succeeded, DeletionStepState.Succeeded, DeletionStepState.Failed, DeletionStepState.NotAttempted],
            entry.Steps.Select(step => step.State));

        Assert.True(DeletionAttemptResolution.MayNeedReview(entry.Outcome, entry.DeleteRequestSent));
    }

    [Fact]
    public async Task AThrownFileStep_IsUnknownAndStopsTheAttempt()
    {
        var result = await RunAsync(Plan(false, 7001, 7002),
            Context(DeletionMonitoringChoice.LeaveUnchanged),
            execute: step => throw new TaskCanceledException("The request timed out."));

        Assert.Equal(["file:7001"], _sent);
        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
        Assert.Equal(DeletionFailureCategory.Timeout, result.FailureCategory);

        Assert.Equal([DeletionStepState.Unknown, DeletionStepState.NotAttempted],
            _store.Single().Steps.Select(step => step.State));
    }

    [Theory]
    [InlineData(true, DeletionFailureCategory.Timeout)]
    [InlineData(false, DeletionFailureCategory.ServiceUnavailable)]
    public async Task AStatuslessClientError_IsUnknownAndATimeoutMarkerIsRecordedAsTimeout(
        bool timedOut,
        DeletionFailureCategory expected)
    {
        var result = await RunAsync(Plan(false, 7001),
            Context(DeletionMonitoringChoice.LeaveUnchanged),
            execute: _ => throw new HttpRequestException("The Sonarr request failed.",
                timedOut
                    ? new TimeoutException()
                    : null));

        Assert.Equal(expected, result.FailureCategory);
        Assert.Equal(DeletionStepState.Unknown, _store.Single().Steps[0].State);
    }

    [Fact]
    public async Task TheFirstFileFailing_IsFailedWithTheDeleteRecordedAsSent()
    {
        var result = await RunAsync(Plan(true, 7001, 7002),
            execute: step => step.Kind == DeletionStepKind.DeleteEpisodeFile
                ? DeletionStepResult.Failed(DeletionFailureCategory.ServiceUnavailable)
                : DeletionStepResult.Succeeded);

        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);

        var entry = _store.Single();
        Assert.True(entry.DeleteRequestSent);
        Assert.True(DeletionAttemptResolution.MayNeedReview(entry.Outcome, entry.DeleteRequestSent));
    }

    [Fact]
    public async Task AlreadyAbsentFiles_CountAsGone()
    {
        var result = await RunAsync(Plan(false, 7001, 7002),
            Context(DeletionMonitoringChoice.LeaveUnchanged),
            execute: step => DeletionStepResult.AlreadyAbsent);

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
    }

    [Fact]
    public async Task AlreadyAbsentFromTheUnmonitorStep_IsUnreadableAndCountsAsUnknown()
    {
        var result = await RunAsync(Plan(true, 7001),
            execute: step => DeletionStepResult.AlreadyAbsent);

        Assert.Equal(["monitor"], _sent);
        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);
        Assert.Equal(DeletionStepState.Unknown, _store.Single().Steps[0].State);
    }

    [Theory]
    [InlineData(1, DeletionAuditOutcome.Incomplete)]
    [InlineData(0, DeletionAuditOutcome.Deleted)]
    public async Task PostCheck_ARemainingTargetedFileDowngradesDeleted(int remaining, DeletionAuditOutcome expected)
    {
        var result = await RunAsync(Plan(true, 7001, 7002), postCheck: () => new DeletionPostCheck(remaining, 1));

        Assert.Equal(expected, result.Outcome);

        var entry = _store.Single();
        Assert.Equal(remaining, entry.PostCheckRemainingFileCount);
        Assert.Equal(1, entry.PostCheckNewFileCount);
    }

    [Fact]
    public async Task PostCheck_ThatFails_DoesNotDowngradeDeleted()
    {
        var result = await RunAsync(Plan(true, 7001), postCheck: () => throw ConnectionReset);

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.Null(result.PostCheck);
        Assert.Null(_store.Single().PostCheckRemainingFileCount);
    }

    [Fact]
    public async Task PostCheck_DoesNotRunWhenNoFileDeleteWasSent()
    {
        var postChecks = 0;

        await RunAsync(Plan(true, 7001),
            execute: step => DeletionStepResult.Failed(DeletionFailureCategory.ServiceUnavailable),
            postCheck: () =>
            {
                postChecks++;

                return new(0, 0);
            });

        Assert.Equal(0, postChecks);
    }

    [Fact]
    public async Task WriteAheadFailure_SendsNothingAndBlocksTheAttempt()
    {
        var recheckCalls = 0;
        _store.AddWithStepsFailure = _ => new IOException("Disk full.");

        await Assert.ThrowsAsync<DeletionAuditUnavailableException>(() => RunAsync(Plan(true, 7001),
            recheck: _ =>
            {
                recheckCalls++;

                return Task.CompletedTask;
            }));

        Assert.Empty(_sent);
        Assert.Equal(0, recheckCalls);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.AuditUnavailable, entry.FailureCategory);
        Assert.False(entry.DeleteRequestSent);
        Assert.Empty(entry.Steps);
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task PlannedToSentWriteFailure_SendsThatStepAndNothingAfterIt()
    {
        _store.MarkSentFailure = position => position == 2
            ? new IOException("Database locked.")
            : null;

        var result = await RunAsync(Plan(true, 7001, 7002, 7003));

        Assert.Equal(["monitor", "file:7001"], _sent);
        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
        Assert.Equal(DeletionFailureCategory.AuditUnavailable, result.FailureCategory);

        Assert.Equal([DeletionStepState.Succeeded, DeletionStepState.Succeeded, DeletionStepState.NotAttempted, DeletionStepState.NotAttempted],
            _store.Single().Steps.Select(step => step.State));
    }

    [Fact]
    public async Task PlannedToSentWriteFailureOnTheFirstFile_SendsNoFileAndRecordsFailed()
    {
        _store.MarkSentFailure = position => position == 1
            ? new IOException("Database locked.")
            : null;

        var result = await RunAsync(Plan(true, 7001));

        Assert.Equal(["monitor"], _sent);
        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);
        Assert.False(_store.Single().DeleteRequestSent);
    }

    [Fact]
    public async Task SentToResultWriteFailure_StopsWithTheStepLeftSent()
    {
        _store.RecordResultFailure = position => position == 1
            ? new IOException("Database locked.")
            : null;

        var result = await RunAsync(Plan(true, 7001, 7002));

        Assert.Equal(["monitor", "file:7001"], _sent);
        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
        Assert.Equal(DeletionFailureCategory.AuditUnavailable, result.FailureCategory);

        Assert.Equal([DeletionStepState.Succeeded, DeletionStepState.Sent, DeletionStepState.NotAttempted],
            _store.Single().Steps.Select(step => step.State));

        Assert.Equal(DeletionStepState.Sent, result.Steps[1].State);
    }

    [Fact]
    public async Task NotAttemptedWriteFailure_StillRecordsTheOutcome()
    {
        _store.NotAttemptedFailure = new IOException("Database locked.");

        var result = await RunAsync(Plan(true, 7001, 7002),
            execute: step => step.EpisodeFileId == 7001
                ? DeletionStepResult.Failed(DeletionFailureCategory.ServiceUnavailable)
                : DeletionStepResult.Succeeded);

        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);
        Assert.True(result.OutcomeRecorded);
        Assert.Equal(DeletionStepState.Planned, _store.Single().Steps[2].State);
    }

    [Fact]
    public async Task FinalWriteFailure_LeavesTheEntryPendingAndSaysSo()
    {
        _store.CompleteStepsFailure = new IOException("Database locked.");

        var result = await RunAsync(Plan(true, 7001));

        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
        Assert.False(result.OutcomeRecorded);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Pending, entry.Outcome);
        Assert.All(entry.Steps, step => Assert.Equal(DeletionStepState.Succeeded, step.State));
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task CancellationBetweenSteps_SendsNothingMoreAndRecordsTheStop()
    {
        using var cancellation = new CancellationTokenSource();

        var result = await RunAsync(Plan(true, 7001, 7002),
            execute: step =>
            {
                if (step.EpisodeFileId == 7001)
                    cancellation.Cancel();

                return DeletionStepResult.Succeeded;
            },
            cancellationToken: cancellation.Token);

        Assert.Equal(["monitor", "file:7001"], _sent);
        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
        Assert.Equal(DeletionFailureCategory.Cancelled, result.FailureCategory);

        var entry = _store.Single();
        Assert.Equal(DeletionStepState.NotAttempted, entry.Steps[2].State);
        Assert.Equal(DeletionFailureCategory.Cancelled, entry.Steps[2].FailureCategory);
    }

    [Fact]
    public async Task CancellationAfterTheUnmonitorStep_RecordsFailedWithNoDeleteSent()
    {
        using var cancellation = new CancellationTokenSource();

        var result = await RunAsync(Plan(true, 7001),
            execute: step =>
            {
                cancellation.Cancel();

                return DeletionStepResult.Succeeded;
            },
            cancellationToken: cancellation.Token);

        Assert.Equal(["monitor"], _sent);
        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);
        Assert.False(_store.Single().DeleteRequestSent);
    }

    [Fact]
    public async Task ThrownSessionGate_IsAuditedAsRefusedWithNoStepsAndSendsNothing()
    {
        var refusal = new DeletionRefusedException(["session-ended: The admin session has ended."]);

        var thrown = await Assert.ThrowsAsync<DeletionRefusedException>(() =>
            RunAsync(Plan(true, 7001), gate: new ThrowingGate(refusal)));

        Assert.Same(refusal, thrown);
        Assert.Empty(_sent);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
        Assert.Equal(refusal.Reasons, entry.RefusalReasons);
        Assert.Empty(entry.Steps);
        Assert.False(entry.DeleteRequestSent);
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task RevalidationRefusal_IsAuditedWithNoStepsAndRethrown()
    {
        var refusal = new DeletionRefusedException(["season-already-clean: Nothing to delete."]);

        var thrown = await Assert.ThrowsAsync<DeletionRefusedException>(() =>
            RunAsync(Plan(true, 7001), revalidate: _ => throw refusal));

        Assert.Same(refusal, thrown);
        Assert.Empty(_sent);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Season, entry.MediaKind);
        Assert.Empty(entry.Steps);
    }

    [Fact]
    public async Task LiveAttempt_IsRegisteredFromBeforeTheWriteAheadUntilAfterTheFinalWriteAcrossEveryStep()
    {
        var liveDuringRevalidation = true;
        var liveAtWriteAhead = false;
        var liveWhileSending = new List<bool>();
        var liveAtFinalWrite = false;

        _store.AddWithStepsFailure = entry =>
        {
            liveAtWriteAhead = _live
                .Snapshot()
                .Contains(entry.Id);

            return null;
        };

        _store.OnCompleteSteps = () => liveAtFinalWrite = _live
            .Snapshot()
            .Contains(_store.Single().Id);

        await RunAsync(Plan(true, 7001, 7002),
            revalidate: plan =>
            {
                liveDuringRevalidation = _live
                    .Snapshot()
                    .Count > 0;

                return plan;
            },
            execute: step =>
            {
                liveWhileSending.Add(_live
                    .Snapshot()
                    .Contains(_store.Single().Id));

                return DeletionStepResult.Succeeded;
            });

        Assert.False(liveDuringRevalidation);
        Assert.True(liveAtWriteAhead);
        Assert.Equal([true, true, true], liveWhileSending);
        Assert.True(liveAtFinalWrite);
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task RecheckRefusalBeforeTheFirstFile_RefusesWithNoDeleteSentEvenAfterTheUnmonitorStep()
    {
        var result = await RunAsync(Plan(true, 7001, 7002),
            recheck: _ => throw new DeletionRefusedException(["season-files-changed: Sonarr changed."]));

        Assert.Equal(["monitor"], _sent);
        Assert.Equal(DeletionAuditOutcome.Refused, result.Outcome);
        Assert.Equal(DeletionFailureCategory.ConditionsChanged, result.FailureCategory);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
        Assert.False(entry.DeleteRequestSent);
        Assert.Equal(DeletionFailureCategory.ConditionsChanged, entry.FailureCategory);
        Assert.Equal([DeletionStepRefusals.ChangedDuringAttempt], entry.RefusalReasons);
        Assert.Equal(DeletionStepState.Succeeded, entry.Steps[0].State);

        Assert.All(entry.Steps.Skip(1), step =>
        {
            Assert.Equal(DeletionStepState.NotAttempted, step.State);
            Assert.Equal(DeletionFailureCategory.ConditionsChanged, step.FailureCategory);
        });

        Assert.Contains("complete-refused", _store.Writes);
        Assert.False(DeletionAttemptResolution.MayNeedReview(entry.Outcome, entry.DeleteRequestSent));
    }

    [Fact]
    public async Task RecheckRefusalAfterADeletedFile_IsIncompleteWithNoRefusalReason()
    {
        var result = await RunAsync(Plan(true, 7001, 7002),
            recheck: step => step.EpisodeFileId == 7002
                ? throw new DeletionRefusedException(["season-episodes-changed: Sonarr changed."])
                : Task.CompletedTask);

        Assert.Equal(["monitor", "file:7001"], _sent);
        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);

        var entry = _store.Single();
        Assert.Equal(DeletionFailureCategory.ConditionsChanged, entry.FailureCategory);
        Assert.Empty(entry.RefusalReasons);
        Assert.Equal(DeletionStepState.NotAttempted, entry.Steps[2].State);
    }

    [Fact]
    public async Task RecheckReadFailure_IsFailedWithTheReadsCategory()
    {
        var result = await RunAsync(Plan(true, 7001), recheck: _ => throw ConnectionReset);

        Assert.Equal(["monitor"], _sent);
        Assert.Equal(DeletionAuditOutcome.Failed, result.Outcome);
        Assert.Equal(DeletionFailureCategory.ServiceUnavailable, result.FailureCategory);
        Assert.Empty(_store.Single().RefusalReasons);
    }

    [Fact]
    public async Task Recheck_RunsBeforeEachFileStepOnlyAndNeverForTheUnmonitorStep()
    {
        var rechecked = new List<int?>();

        await RunAsync(Plan(true, 7001, 7002),
            recheck: step =>
            {
                rechecked.Add(step.EpisodeFileId);
                Assert.Equal([DeletionStepState.Planned], _store.Single().Steps.Where(s => s.EpisodeFileId == step.EpisodeFileId).Select(s => s.State));

                return Task.CompletedTask;
            });

        Assert.Equal([7001, 7002], rechecked);
    }

    [Fact]
    public async Task DurationCap_PassedBeforeTheFirstFile_SendsNothingMoreAndRefuses()
    {
        var result = await RunAsync(Plan(true, 7001, 7002),
            execute: step =>
            {
                _clock.UtcNow = Now + DeletionAuditor.SeasonAttemptMaxDuration + TimeSpan.FromSeconds(1);

                return DeletionStepResult.Succeeded;
            });

        Assert.Equal(["monitor"], _sent);
        Assert.Equal(DeletionAuditOutcome.Refused, result.Outcome);
        Assert.Equal(DeletionFailureCategory.TimeLimitReached, result.FailureCategory);

        var entry = _store.Single();
        Assert.Equal([DeletionStepRefusals.TimeLimit], entry.RefusalReasons);

        Assert.All(entry.Steps.Skip(1), step =>
        {
            Assert.Equal(DeletionStepState.NotAttempted, step.State);
            Assert.Equal(DeletionFailureCategory.TimeLimitReached, step.FailureCategory);
        });
    }

    [Fact]
    public async Task DurationCap_PassedWhileAFileWasBeingSent_DoesNotInterruptItAndStopsTheNext()
    {
        var result = await RunAsync(Plan(false, 7001, 7002, 7003),
            Context(DeletionMonitoringChoice.LeaveUnchanged),
            execute: step =>
            {
                if (step.EpisodeFileId == 7002)
                    _clock.UtcNow = Now + DeletionAuditor.SeasonAttemptMaxDuration + TimeSpan.FromSeconds(1);

                return DeletionStepResult.Succeeded;
            });

        Assert.Equal(["file:7001", "file:7002"], _sent);
        Assert.Equal(DeletionAuditOutcome.Incomplete, result.Outcome);
        Assert.Equal(DeletionFailureCategory.TimeLimitReached, result.FailureCategory);

        Assert.Equal([DeletionStepState.Succeeded, DeletionStepState.Succeeded, DeletionStepState.NotAttempted],
            _store.Single().Steps.Select(step => step.State));
    }

    [Fact]
    public async Task DurationCap_IsMeasuredFromRevalidationStartAndAllowsExactlyTheLimit()
    {
        var result = await RunAsync(Plan(false, 7001),
            Context(DeletionMonitoringChoice.LeaveUnchanged),
            recheck: _ =>
            {
                _clock.UtcNow = Now + DeletionAuditor.SeasonAttemptMaxDuration;

                return Task.CompletedTask;
            });

        Assert.Equal(["file:7001"], _sent);
        Assert.Equal(DeletionAuditOutcome.Deleted, result.Outcome);
    }

    [Fact]
    public async Task DurationCap_IsCheckedAfterTheRecheck()
    {
        var result = await RunAsync(Plan(false, 7001),
            Context(DeletionMonitoringChoice.LeaveUnchanged),
            recheck: _ =>
            {
                _clock.UtcNow = Now + DeletionAuditor.SeasonAttemptMaxDuration + TimeSpan.FromTicks(1);

                return Task.CompletedTask;
            });

        Assert.Empty(_sent);
        Assert.Equal(DeletionAuditOutcome.Refused, result.Outcome);
        Assert.Equal(DeletionFailureCategory.TimeLimitReached, result.FailureCategory);
    }

    public static TheoryData<string> InvalidPlans =>
        new()
        {
            "no-steps",
            "no-files",
            "duplicate-file",
            "monitor-not-first",
            "two-monitors",
            "choice-mismatch",
            "no-choice",
            "null-plan",
            "start-in-the-future",
            "start-before-the-attempt",
        };

    [Theory]
    [MemberData(nameof(InvalidPlans))]
    public async Task AnInvalidPlan_IsAuditedAsFailedAndSendsNothing(string kind)
    {
        var monitor = DeletionStep.UnmonitorEpisodes([11, 12, 13]);
        var file = DeletionStep.DeleteEpisodeFile(7001, 1001, [11]);
        var context = Context(DeletionMonitoringChoice.UnmonitorSeasonEpisodes);

        DeletionPlan? plan = kind switch
        {
            "no-steps" => new(Now, []),
            "no-files" => new(Now, [monitor]),
            "duplicate-file" => new(Now, [monitor, file, file]),
            "monitor-not-first" => new(Now, [file, monitor]),
            "two-monitors" => new(Now, [monitor, monitor, file]),
            "choice-mismatch" => new(Now, [file]),
            "no-choice" => new(Now, [monitor, file]),
            "start-in-the-future" => new(Now.AddTicks(1), [monitor, file]),
            "start-before-the-attempt" => new(Now.AddTicks(-1), [monitor, file]),
            _ => null,
        };

        if (kind == "no-choice")
            context.MonitoringChoice = null;

        await Assert.ThrowsAsync<ArgumentException>(() => RunAsync(plan!, context));

        Assert.Empty(_sent);

        var entry = _store.Single();
        Assert.Equal(DeletionAuditOutcome.Failed, entry.Outcome);
        Assert.Equal(DeletionFailureCategory.Unexpected, entry.FailureCategory);
        Assert.Empty(entry.Steps);
        Assert.Empty(_live.Snapshot());
    }

    [Fact]
    public async Task AWholeSeriesContext_IsRefusedBeforeAnythingHappens()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteStepsAsync(new(DeletionMediaKind.Series, SeriesId, DeletionTrigger.SingleRow),
                () => Task.FromResult(Plan(true, 7001)),
                _ => Task.CompletedTask,
                _ => Task.FromResult(DeletionStepResult.Succeeded),
                () => Task.FromResult<DeletionPostCheck?>(null),
                CancellationToken.None));

        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task ASeasonContext_IsRefusedByTheSingleRequestPath()
    {
        var deletes = 0;

        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteAsync(Context(DeletionMonitoringChoice.LeaveUnchanged),
                () => Task.CompletedTask,
                () =>
                {
                    deletes++;

                    return Task.CompletedTask;
                },
                CancellationToken.None));

        Assert.Equal(0, deletes);
        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task AnAutomatedContext_IsRefusedBeforeTheLockOrAnything()
    {
        var revalidations = 0;

        await Assert.ThrowsAsync<ArgumentException>(() => Auditor()
            .ExecuteStepsAsync(new(DeletionMediaKind.Season, SeriesId, Guid.NewGuid(), 1),
                () =>
                {
                    revalidations++;

                    return Task.FromResult(Plan(true, 7001));
                },
                _ => Task.CompletedTask,
                _ => Task.FromResult(DeletionStepResult.Succeeded),
                () => Task.FromResult<DeletionPostCheck?>(null),
                CancellationToken.None));

        Assert.Equal(0, revalidations);
        Assert.Empty(_store.Entries);
    }

    private DeletionAuditor Auditor(IDeletionSessionGate? gate = null, DeletionTargetLocks? locks = null) =>
        new(_store,
            gate ?? new AllowingDeletionSessionGate(),
            locks ?? new DeletionTargetLocks(),
            _live,
            _clock,
            NullLogger<DeletionAuditor>.Instance);

    private Task<DeletionStepsResult> RunAsync(
        DeletionPlan plan,
        DeletionAuditContext? context = null,
        Func<DeletionPlan, DeletionPlan>? revalidate = null,
        Func<DeletionStep, Task>? recheck = null,
        Func<DeletionStep, DeletionStepResult>? execute = null,
        Func<DeletionPostCheck?>? postCheck = null,
        IDeletionSessionGate? gate = null,
        CancellationToken cancellationToken = default) =>
        Auditor(gate)
            .ExecuteStepsAsync(context ?? Context(DeletionMonitoringChoice.UnmonitorSeasonEpisodes),
                () => Task.FromResult(revalidate is null
                    ? plan
                    : revalidate(plan)),
                recheck ?? (_ => Task.CompletedTask),
                step =>
                {
                    _sent.Add(step.Kind == DeletionStepKind.UnmonitorEpisodes
                        ? "monitor"
                        : $"file:{step.EpisodeFileId}");

                    return Task.FromResult(execute is null
                        ? DeletionStepResult.Succeeded
                        : execute(step));
                },
                () => Task.FromResult(postCheck is null
                    ? new DeletionPostCheck(0, 0)
                    : postCheck()),
                cancellationToken);

    internal static DeletionAuditContext Context(DeletionMonitoringChoice monitoring) =>
        new(DeletionMediaKind.Season, SeriesId, DeletionTrigger.SingleRow)
        {
            TvdbId = 101,
            SeasonNumber = 2,
            MonitoringChoice = monitoring,
        };

    internal static DeletionPlan Plan(bool unmonitor, params int[] fileIds)
    {
        var steps = new List<DeletionStep>();

        if (unmonitor)
            steps.Add(DeletionStep.UnmonitorEpisodes([11, 12, 13]));

        steps.AddRange(fileIds.Select(id => DeletionStep.DeleteEpisodeFile(id, id - 6000, [id - 6990])));

        return new(Now, steps);
    }

    private sealed class ThrowingGate(Exception exception) : IDeletionSessionGate
    {
        public Task EnsureActiveAsync(CancellationToken cancellationToken) =>
            Task.FromException(exception);
    }
}
