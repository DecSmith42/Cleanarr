using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Notifications;
using Cleanarr.Domain.Automation;
using Cleanarr.Notifications;

namespace Cleanarr.Application.Tests.Notifications;

/// <summary>Design 10 section 13.2: the dispatcher's ticks over the automation test doubles.</summary>
public sealed class NotificationDispatcherTests
{
    private readonly NotificationHarness _harness = new();

    private RecordingNotificationClient Client =>
        _harness.Recorded;

    private static readonly TimeSpan Tick = NotificationLimits.TickInterval;

    private Task<NotificationTickResult> TickAsync(NotificationDispatcher dispatcher, CancellationToken stopping = default) =>
        dispatcher.RunTickAsync(stopping);

    private void Advance(TimeSpan by) =>
        _harness.Clock.UtcNow += by;

    [Fact]
    public async Task ADeletedRun_IsSentOnce_AcrossTicksAndARestart()
    {
        var run = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var dispatcher = _harness.CreateDispatcher();

        await TickAsync(dispatcher);
        Advance(Tick);
        await TickAsync(dispatcher);

        // A restart: a new dispatcher over the same rows.
        Advance(Tick);
        await TickAsync(_harness.CreateDispatcher());

        var message = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.RunDeleted, message.Kind);
        Assert.Equal(run.Id, Assert.Single(message.Runs!).RunId);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Sent, send.Status);
        Assert.Equal(message.SendId, send.Id);

        var row = Assert.Single(_harness.Store.Events);
        Assert.Equal(NotificationEventKeys.Run(run.Id), row.EventKey);
        Assert.Equal(NotificationEventStatus.Carried, row.Status);
        Assert.Equal(send.Id, row.SendId);
    }

    [Fact]
    public async Task TwoOverlappingDispatchers_SendEachEventOnce()
    {
        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var first = _harness.CreateDispatcher();
        var second = _harness.CreateDispatcher();

        await Task.WhenAll(TickAsync(first), TickAsync(second));

        Assert.Single(Client.Messages);
        Assert.Single(_harness.Store.Events);
    }

    [Fact]
    public async Task AKeyTakenBetweenDetectionAndInsert_IsDroppedAndNothingIsSent()
    {
        var run = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        // The second dispatcher detects the same run while the first is mid-send, so its insert fails on the key.
        var second = _harness.CreateDispatcher();
        var secondTick = (Task<NotificationTickResult>?)null;

        Client.OnSend = async _ =>
        {
            Client.OnSend = null;
            secondTick = TickAsync(second);
            await secondTick;
        };

        await TickAsync(_harness.CreateDispatcher());

        Assert.NotNull(secondTick);
        Assert.Single(Client.Messages);
        Assert.Equal(NotificationEventKeys.Run(run.Id), Assert.Single(_harness.Store.Events).EventKey);
    }

    [Fact]
    public async Task NoTickWork_WhileAnAutomationRunIsActive()
    {
        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        using (_harness.Automation.RunControl.Register(AutomationLibrary.Movies, Guid.NewGuid(), new()))
        {
            var result = await TickAsync(_harness.CreateDispatcher());

            Assert.True(result.SkippedActiveRun);
        }

        Assert.Empty(Client.Messages);
        Assert.Empty(_harness.Store.Events);
        Assert.Empty(_harness.Store.Channels);
        Assert.Equal(0, _harness.Reviews.UnresolvedReads);
    }

    [Fact]
    public async Task WithNoChannelEnabled_NothingIsReadOrSent()
    {
        await _harness.SaveSettingsAsync(settings => settings with { TelegramEnabled = false });

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        await TickAsync(_harness.CreateDispatcher());

        Assert.Empty(Client.Messages);
        Assert.Empty(_harness.Store.Channels);
        Assert.Equal(0, _harness.Reviews.UnresolvedReads);
    }

    [Fact]
    public async Task SkippedAndManualRuns_SendNothing()
    {
        _harness.SeedRun(AutomationMode.Execute, AutomationRunStatus.Skipped);

        _harness.SeedRun(AutomationMode.DryRun,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetProjected,
            trigger: AutomationRunTrigger.ManualDryRun,
            outcomes: [AutomationItemOutcome.WouldDelete]);

        await _harness.SaveSettingsAsync(settings => settings with { DryRunResults = true });
        await TickAsync(_harness.CreateDispatcher());

        Assert.Empty(Client.Messages);
        Assert.Empty(_harness.Store.Events);
    }

    [Fact]
    public async Task ScheduledDryRunResults_AreSentOnlyWhenEnabled_AndSilently()
    {
        _harness.SeedRun(AutomationMode.DryRun,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetProjected,
            outcomes: [AutomationItemOutcome.WouldDelete]);

        var dispatcher = _harness.CreateDispatcher();
        await TickAsync(dispatcher);

        Assert.Empty(Client.Messages);
        Assert.Empty(_harness.Store.Events);

        await _harness.SaveSettingsAsync(settings => settings with { DryRunResults = true });
        Advance(Tick);
        await TickAsync(dispatcher);

        var message = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.DryRunResults, message.Kind);
        Assert.True(NotificationTextFormatter.IsSilent(message));
        Assert.Equal(1, Assert.Single(_harness.Store.Sends).SettingsVersion);
    }

    [Fact]
    public async Task AnInterruptedExecuteRunWithDeletedItems_IsOneLatchedInterruptedMessage_WithItsToggleOff()
    {
        await _harness.SaveSettingsAsync(settings => settings with
        {
            RunInterrupted = false,
            RunDeleted = false,
            RunNeedsAttention = false,
        });

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Interrupted,
            outcomes: [AutomationItemOutcome.Deleted, AutomationItemOutcome.NotAttempted]);

        await TickAsync(_harness.CreateDispatcher());

        var message = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.RunInterrupted, message.Kind);

        var run = Assert.Single(message.Runs!);
        Assert.True(run.Latched);
        Assert.Equal(1, run.Counts.Deleted);
        Assert.False(NotificationTextFormatter.IsSilent(message));
        Assert.StartsWith(NotificationText.LatchedLine, NotificationTextFormatter.Format(message));
    }

    [Fact]
    public async Task TwoRunsOfOneKindInOneTick_AreOneMessage()
    {
        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            library: AutomationLibrary.Television,
            outcomes: [AutomationItemOutcome.Deleted]);

        await TickAsync(_harness.CreateDispatcher());

        var message = Assert.Single(Client.Messages);
        Assert.Equal(2, message.Runs!.Count);
        Assert.Single(_harness.Store.Sends);
        Assert.Equal(2, _harness.Store.Events.Count);
        Assert.All(_harness.Store.Events, row => Assert.Equal(message.SendId, row.SendId));
    }

    [Fact]
    public async Task KillSwitch_ARepeatSendsNothing_PauseThenResumeSendsTwo()
    {
        var dispatcher = _harness.CreateDispatcher();

        await _harness.Control.SetPausedAsync(false, _harness.Clock.UtcNow);
        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Empty(Client.Messages);

        await _harness.Control.SetPausedAsync(true, _harness.Clock.UtcNow);
        await _harness.Control.SetPausedAsync(true, _harness.Clock.UtcNow);
        Advance(Tick);
        await TickAsync(dispatcher);

        await _harness.Control.SetPausedAsync(false, _harness.Clock.UtcNow);
        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Equal([NotificationKind.AutomationPaused, NotificationKind.AutomationResumed],
            Client.Messages.Select(message => message.Kind));

        Assert.True(Client.Messages[0].Control!.Paused);
        Assert.False(Client.Messages[1].Control!.Paused);
        Assert.Equal(2, _harness.Store.Events.Count);
    }

    [Fact]
    public async Task UnresolvedAttempts_NotifyOnlyOnTheSecondConsecutiveSighting_AndOnce()
    {
        var entry = await _harness.AddUnresolvedAsync();
        var dispatcher = _harness.CreateDispatcher();

        await TickAsync(dispatcher);
        Assert.Empty(Client.Messages);

        Advance(Tick);
        await TickAsync(dispatcher);

        var message = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.AttemptsNeedReview, message.Kind);

        var summary = Assert.Single(message.Unresolved!);
        Assert.Equal(NotificationLibrary.Movies, summary.Library);
        Assert.Equal(1, summary.Pending);
        Assert.Equal(NotificationEventKeys.Unresolved(entry.Id), Assert.Single(_harness.Store.Events).EventKey);

        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Single(Client.Messages);
        Assert.Equal(0, _harness.Reviews.HintReads);
    }

    [Fact]
    public async Task ARestart_DelaysAnUnresolvedAttemptByOneTick_AndNeverLosesIt()
    {
        await _harness.AddUnresolvedAsync();

        await TickAsync(_harness.CreateDispatcher());
        Advance(Tick);

        var restarted = _harness.CreateDispatcher();
        await TickAsync(restarted);
        Assert.Empty(Client.Messages);

        Advance(Tick);
        await TickAsync(restarted);
        Assert.Single(Client.Messages);
    }

    [Fact]
    public async Task APendingAttemptHeldByALiveAttempt_NeverNotifies()
    {
        var entry = await _harness.AddUnresolvedAsync();
        using var live = _harness.Automation.Live.Register(entry.Id);
        var dispatcher = _harness.CreateDispatcher();

        await TickAsync(dispatcher);
        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Empty(Client.Messages);
    }

    [Fact]
    public async Task AnAttemptReviewedBeforeTheSecondSighting_SendsNothing()
    {
        var entry = await _harness.AddUnresolvedAsync(DeletionAuditOutcome.Failed);
        var dispatcher = _harness.CreateDispatcher();

        await TickAsync(dispatcher);
        await _harness.Reviews.ReviewAsync(entry.Id, DeletionAuditResolution.ConfirmedDeleted);
        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Empty(Client.Messages);
    }

    [Fact]
    public async Task AFailedUnresolvedRead_StillSendsRunEvents_AndKeepsTheSightings()
    {
        await _harness.AddUnresolvedAsync();
        var dispatcher = _harness.CreateDispatcher();

        await TickAsync(dispatcher);

        _harness.Reviews.Failure = new InvalidOperationException("Synthetic read failure.");

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Equal(NotificationKind.RunDeleted, Assert.Single(Client.Messages).Kind);

        _harness.Reviews.Failure = null;
        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Equal(NotificationKind.AttemptsNeedReview, Client.Messages[^1].Kind);
    }

    [Fact]
    public async Task EnablingAChannel_NeverReplaysHistory()
    {
        // Completed an hour before this process started: before the channel's first-enabled time.
        _harness.ProcessStart = _harness.Clock.UtcNow;

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            completedAgo: TimeSpan.FromHours(1),
            outcomes: [AutomationItemOutcome.Deleted]);

        await TickAsync(_harness.CreateDispatcher());

        Assert.Empty(Client.Messages);
        Assert.Empty(_harness.Store.Events);
        Assert.Equal(_harness.ProcessStart, _harness.Store.Channels[NotificationChannelKind.Telegram]);
    }

    [Fact]
    public async Task ARunInterruptedByTheSweepOfTheFirstStart_IsAnnounced()
    {
        // The process starts, then its sweep marks the run left Running by the last process as Interrupted.
        _harness.ProcessStart = _harness.Clock.UtcNow;

        _harness.Runs.Seed(new()
        {
            Id = Guid.NewGuid(),
            Library = AutomationLibrary.Movies,
            Mode = AutomationMode.Execute,
            Trigger = AutomationRunTrigger.Scheduled,
            Status = AutomationRunStatus.Running,
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 5,
            StartedUtc = _harness.Clock.UtcNow.AddDays(-3),
        });

        Advance(TimeSpan.FromSeconds(5));
        await _harness.Runs.MarkInterruptedAsync(_harness.Clock.UtcNow);

        Advance(Tick);
        await TickAsync(_harness.CreateDispatcher());

        var message = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.RunInterrupted, message.Kind);
        Assert.True(Assert.Single(message.Runs!).Latched);
    }

    [Fact]
    public async Task AnEventFirstSeenPastTheMaximumAge_IsRecordedExpired_AndNotSent()
    {
        // The channel was enabled two days ago, then the process was down for more than a day.
        _harness.ProcessStart = _harness.Clock.UtcNow.AddDays(-2);

        var run = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            completedAgo: TimeSpan.FromHours(30),
            outcomes: [AutomationItemOutcome.Deleted]);

        var result = await TickAsync(_harness.CreateDispatcher());

        Assert.Empty(Client.Messages);
        Assert.Equal(1, result.Expired);

        var row = Assert.Single(_harness.Store.Events);
        Assert.Equal(NotificationEventKeys.Run(run.Id), row.EventKey);
        Assert.Equal(NotificationEventStatus.Expired, row.Status);
        Assert.Null(row.SendId);
        Assert.Empty(_harness.Store.Sends);
    }

    [Fact]
    public async Task TheHourlyLimit_HoldsEvents_ThenOneDigestCarriesThem_WithNoNewEvent()
    {
        var dispatcher = _harness.CreateDispatcher();

        // Twelve sends this hour already.
        for (var index = 0; index < NotificationLimits.SendsPerHour; index++)
            _harness.Store.SeedSend(Sent(_harness.Clock.UtcNow.AddMinutes(-30)));

        await _harness.Control.SetPausedAsync(true, _harness.Clock.UtcNow);
        await _harness.Control.SetPausedAsync(false, _harness.Clock.UtcNow);

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var held = await TickAsync(dispatcher);

        Assert.Empty(Client.Messages);
        Assert.Equal(3, held.Held);
        Assert.All(_harness.Store.Events, row => Assert.Equal(NotificationEventStatus.Held, row.Status));

        // Still full a minute later: nothing.
        Advance(Tick);
        await TickAsync(dispatcher);
        Assert.Empty(Client.Messages);

        // Half an hour on, the old sends leave the window: one digest, no new event needed.
        Advance(TimeSpan.FromMinutes(30));
        await TickAsync(dispatcher);

        var digest = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.Digest, digest.Kind);
        Assert.Equal(3, digest.Digest!.Sum(line => line.Count));

        var send = _harness.Store.Send(digest.SendId);
        Assert.Equal(NotificationKind.Digest, send.Kind);
        Assert.All(_harness.Store.Events, row =>
        {
            Assert.Equal(NotificationEventStatus.Carried, row.Status);
            Assert.Equal(send.Id, row.SendId);
        });
    }

    [Fact]
    public async Task AHeldLatchedEvent_IsNamedFirstInTheDigest_AndItIsNeverSilent()
    {
        var dispatcher = _harness.CreateDispatcher();
        await _harness.SaveSettingsAsync(settings => settings with { DryRunResults = true });

        for (var index = 0; index < NotificationLimits.SendsPerHour; index++)
            _harness.Store.SeedSend(Sent(_harness.Clock.UtcNow.AddMinutes(-59)));

        _harness.SeedRun(AutomationMode.DryRun,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetProjected,
            completedAgo: TimeSpan.FromMinutes(5),
            outcomes: [AutomationItemOutcome.WouldDelete]);

        var latched = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Stopped,
            AutomationStopReason.SpaceNotReclaimed,
            library: AutomationLibrary.Television,
            outcomes: [AutomationItemOutcome.Deleted]);

        await TickAsync(dispatcher);
        Advance(TimeSpan.FromMinutes(2));
        await TickAsync(dispatcher);

        var digest = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.Digest, digest.Kind);
        Assert.Equal(NotificationKind.RunNeedsAttention, digest.Digest![0].Kind);
        Assert.Equal(latched.Id, Assert.Single(digest.Runs!).RunId);
        Assert.False(NotificationTextFormatter.IsSilent(digest));
    }

    [Fact]
    public async Task ADigestWhoseClaimChangesNoRow_SendsNothing()
    {
        var dispatcher = _harness.CreateDispatcher();

        _harness.Store.SeedEvent(new()
        {
            Channel = NotificationChannelKind.Telegram,
            EventKey = NotificationEventKeys.Control(99),
            EventKind = NotificationKind.AutomationPaused,
            CreatedUtc = _harness.Clock.UtcNow,
            Status = NotificationEventStatus.Held,
        });

        // Another tick claims the held rows first.
        _harness.Store.BeforeHeldClaim = () => _harness.Store.ClaimHeldEventsAsync(NotificationChannelKind.Telegram,
            Guid.NewGuid());

        await TickAsync(dispatcher);

        Assert.Empty(Client.Messages);

        var digest = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationKind.Digest, digest.Kind);
        Assert.Equal(NotificationSendStatus.Failed, digest.Status);
        Assert.Equal(NotificationFailureCategory.Unknown, digest.FailureCategory);
    }

    [Theory]
    [InlineData(NotificationFailureCategory.Unreachable, true)]
    [InlineData(NotificationFailureCategory.Tls, true)]
    [InlineData(NotificationFailureCategory.RateLimited, false)]
    [InlineData(NotificationFailureCategory.ServerError, false)]
    [InlineData(NotificationFailureCategory.Rejected, false)]
    [InlineData(NotificationFailureCategory.Redirected, false)]
    [InlineData(NotificationFailureCategory.Unknown, false)]
    public async Task OnlyFailuresBeforeAnyByteWasSent_AreRetried(NotificationFailureCategory category, bool retried)
    {
        Client.Result = call => call == 0
            ? NotificationSendResult.Failure(category,
                category is NotificationFailureCategory.Unreachable or NotificationFailureCategory.Tls
                    ? null
                    : 503)
            : NotificationSendResult.Success(200);

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var dispatcher = _harness.CreateDispatcher();
        await TickAsync(dispatcher);

        var failed = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Failed, failed.Status);
        Assert.Equal(category, failed.FailureCategory);
        Assert.Equal(retried, failed.NextAttemptUtc is not null);

        Advance(NotificationLimits.RetryDelay);
        await TickAsync(dispatcher);

        Assert.Equal(retried
                ? 2
                : 1,
            Client.Messages.Count);

        var send = Assert.Single(_harness.Store.Sends);

        if (retried)
        {
            Assert.Equal(NotificationSendStatus.Sent, send.Status);
            Assert.Equal(2, send.Attempts);
            Assert.Equal(send.Id, Client.Messages[1].SendId);
            Assert.Equal(NotificationKind.RunDeleted, Client.Messages[1].Kind);
        }
    }

    [Fact]
    public async Task ARetryableFailure_IsAttemptedAtMostThreeTimes()
    {
        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Unreachable);

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var dispatcher = _harness.CreateDispatcher();

        for (var tick = 0; tick < 6; tick++)
        {
            await TickAsync(dispatcher);
            Advance(NotificationLimits.RetryDelay);
        }

        Assert.Equal(NotificationLimits.MaxAttempts, Client.Messages.Count);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationLimits.MaxAttempts, send.Attempts);
        Assert.Null(send.NextAttemptUtc);
    }

    [Fact]
    public async Task Retries_TakePlacesInTheHourlyLimit()
    {
        // Eleven sends this hour, and three retryable failures due: only one request fits.
        for (var index = 0; index < NotificationLimits.SendsPerHour - 1; index++)
            _harness.Store.SeedSend(Sent(_harness.Clock.UtcNow.AddMinutes(-30)));

        for (var index = 0; index < 3; index++)
            _harness.Store.SeedSend(Sent(_harness.Clock.UtcNow.AddMinutes(-60).AddSeconds(-1)) with
            {
                Kind = NotificationKind.Test,
                Status = NotificationSendStatus.Failed,
                FailureCategory = NotificationFailureCategory.Unreachable,
                HttpStatus = null,
                NextAttemptUtc = _harness.Clock.UtcNow.AddMinutes(-1),
            });

        await TickAsync(_harness.CreateDispatcher());

        Assert.Single(Client.Messages);
        Assert.Equal(2, _harness.Store.Sends.Count(send => send.Status == NotificationSendStatus.Failed));
    }

    [Fact]
    public async Task RetriesSentOnEarlierTicks_StillTakePlacesInTheHourlyLimit()
    {
        // Ten sends this hour, and one more that has already been tried twice: twelve requests, so no room is left.
        for (var index = 0; index < NotificationLimits.SendsPerHour - 2; index++)
            _harness.Store.SeedSend(Sent(_harness.Clock.UtcNow.AddMinutes(-30)));

        _harness.Store.SeedSend(Sent(_harness.Clock.UtcNow.AddMinutes(-2)) with
        {
            LastAttemptUtc = _harness.Clock.UtcNow.AddMinutes(-1),
            Attempts = 2,
            Status = NotificationSendStatus.Failed,
            FailureCategory = NotificationFailureCategory.Unreachable,
            HttpStatus = null,
            NextAttemptUtc = _harness.Clock.UtcNow,
        });

        await TickAsync(_harness.CreateDispatcher());

        Assert.Empty(Client.Messages);
    }

    [Fact]
    public async Task ARetryOlderThanTheMaximumEventAge_IsNeverSent_HoweverLongTheProcessWasDown()
    {
        // The retry was due before the deadline, but the process was down until well after it.
        _harness.Store.SeedSend(Sent(_harness.Clock.UtcNow - NotificationLimits.MaxEventAge - TimeSpan.FromDays(2)) with
        {
            Status = NotificationSendStatus.Failed,
            FailureCategory = NotificationFailureCategory.Unreachable,
            HttpStatus = null,
            NextAttemptUtc = _harness.Clock.UtcNow - NotificationLimits.MaxEventAge - TimeSpan.FromDays(1),
        });

        await TickAsync(_harness.CreateDispatcher());

        Assert.Empty(Client.Messages);
    }

    [Fact]
    public async Task ShutdownDuringARetryClaim_StartsNoRequest_AndLeavesTheSendRetryable()
    {
        var failed = Sent(_harness.Clock.UtcNow.AddMinutes(-2)) with
        {
            Status = NotificationSendStatus.Failed,
            FailureCategory = NotificationFailureCategory.Unreachable,
            HttpStatus = null,
            NextAttemptUtc = _harness.Clock.UtcNow.AddMinutes(-1),
        };

        _harness.Store.SeedSend(failed);

        using var stopping = new CancellationTokenSource();

        _harness.Store.BeforeClaim = () =>
        {
            stopping.Cancel();

            return Task.CompletedTask;
        };

        await TickAsync(_harness.CreateDispatcher(), stopping.Token);

        Assert.Empty(Client.Messages);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Failed, send.Status);
        Assert.NotNull(send.NextAttemptUtc);
    }

    [Fact]
    public async Task TwoOverlappingClaimsOfOneRetry_SendItOnce()
    {
        Client.Result = call => call == 0
            ? NotificationSendResult.Failure(NotificationFailureCategory.Unreachable)
            : NotificationSendResult.Success(200);

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var dispatcher = _harness.CreateDispatcher();
        await TickAsync(dispatcher);
        Advance(NotificationLimits.RetryDelay);

        var failed = Assert.Single(_harness.Store.Sends);

        // Another tick (or a test send) claims the same retry between this tick's read and its claim.
        _harness.Store.BeforeClaim = () => _harness.Store.TryClaimRetryAsync(failed.Id,
            failed.Attempts,
            _harness.Clock.UtcNow);

        await TickAsync(dispatcher);

        Assert.Single(Client.Messages);
    }

    [Fact]
    public async Task ASendWhoseResultWriteFails_StaysPending_IsNeverRetried_AndLaterFailsAsUnknown()
    {
        _harness.Store.CompleteFailure = (_, _) => new InvalidOperationException("Synthetic busy database.");

        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Unreachable);

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var dispatcher = _harness.CreateDispatcher();

        await Assert.ThrowsAsync<InvalidOperationException>(() => TickAsync(dispatcher));

        Assert.Equal(NotificationSendStatus.Pending, Assert.Single(_harness.Store.Sends).Status);

        _harness.Store.CompleteFailure = (_, _) => null;

        Advance(NotificationLimits.RetryDelay);
        await TickAsync(dispatcher);

        Assert.Single(Client.Messages);
        Assert.Equal(NotificationSendStatus.Pending, Assert.Single(_harness.Store.Sends).Status);

        Advance(NotificationLimits.StalePendingAge);
        await TickAsync(dispatcher);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Failed, send.Status);
        Assert.Equal(NotificationFailureCategory.Unknown, send.FailureCategory);
        Assert.Null(send.NextAttemptUtc);
        Assert.Single(Client.Messages);
    }

    [Fact]
    public async Task APendingSendFromAnEarlierProcess_BecomesFailedUnknown_AtTheFirstTick()
    {
        var earlier = Sent(_harness.ProcessStart.AddSeconds(-30)) with
        {
            Status = NotificationSendStatus.Pending,
        };

        _harness.Store.SeedSend(earlier);
        Advance(Tick);

        await TickAsync(_harness.CreateDispatcher());

        var send = _harness.Store.Send(earlier.Id);
        Assert.Equal(NotificationSendStatus.Failed, send.Status);
        Assert.Equal(NotificationFailureCategory.Unknown, send.FailureCategory);
        Assert.Empty(Client.Messages);
    }

    [Fact]
    public async Task OnceStopping_NoNewSendStarts_AndAStartedSendFinishesAndIsRecorded()
    {
        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        await _harness.Control.SetPausedAsync(true, _harness.Clock.UtcNow);

        using var stopping = new CancellationTokenSource();

        // Shutdown begins while the first message is being sent.
        Client.OnSend = _ =>
        {
            stopping.Cancel();

            return Task.CompletedTask;
        };

        var result = await TickAsync(_harness.CreateDispatcher(), stopping.Token);

        Assert.True(result.Stopped);
        Assert.Single(Client.Messages);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Sent, send.Status);
    }

    [Fact]
    public async Task Retention_RemovesOldHistory_WithoutAnnouncingAnythingAgain()
    {
        var run = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var entry = await _harness.AddUnresolvedAsync();
        var dispatcher = _harness.CreateDispatcher();

        await TickAsync(dispatcher);
        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Equal(2, Client.Messages.Count);

        // A held row from long ago still waits for its digest.
        _harness.Store.SeedEvent(new()
        {
            Channel = NotificationChannelKind.Webhook,
            EventKey = NotificationEventKeys.Control(7),
            EventKind = NotificationKind.AutomationPaused,
            CreatedUtc = _harness.Clock.UtcNow.AddDays(-200),
            Status = NotificationEventStatus.Held,
        });

        Advance(NotificationLimits.Retention + TimeSpan.FromDays(1));
        await TickAsync(dispatcher);

        // The sends went with their run row; the still-unresolved attempt keeps its row, with no send.
        Assert.Empty(_harness.Store.Sends);
        Assert.DoesNotContain(_harness.Store.Events, row => row.EventKey == NotificationEventKeys.Run(run.Id));

        var unresolved = Assert.Single(_harness.Store.Events,
            row => row.EventKey == NotificationEventKeys.Unresolved(entry.Id));

        Assert.Null(unresolved.SendId);
        Assert.Contains(_harness.Store.Events, row => row.Status == NotificationEventStatus.Held);

        // The run is past the lookback, and the attempt is still recorded: nothing is announced again.
        Advance(Tick);
        await TickAsync(dispatcher);

        Assert.Equal(2, Client.Messages.Count);
    }

    [Fact]
    public async Task AnEventRow_StaysWhileItsSendStays()
    {
        var run = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var dispatcher = _harness.CreateDispatcher();
        await TickAsync(dispatcher);

        Advance(NotificationLimits.Retention - TimeSpan.FromDays(1));
        await TickAsync(dispatcher);

        Assert.Single(_harness.Store.Sends);
        Assert.Contains(_harness.Store.Events, row => row.EventKey == NotificationEventKeys.Run(run.Id));
    }

    [Fact]
    public async Task BothChannels_GetTheirOwnSendAndEventRow()
    {
        _harness.WebhookConfigured = true;

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        await TickAsync(_harness.CreateDispatcher());

        Assert.Single(Client.Messages);
        Assert.Single(((RecordingNotificationClient)_harness.Webhook).Messages);
        Assert.Equal(2, _harness.Store.Sends.Count);
        Assert.Equal(2, _harness.Store.Events.Count);
        Assert.Equal(2, _harness.Store.Events.Select(row => row.Channel).Distinct().Count());
    }

    [Fact]
    public async Task AClientThatThrows_IsRecordedAsUnknown_AndNotRetried()
    {
        var client = new ThrowingNotificationClient();
        _harness.Telegram = client;

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var dispatcher = _harness.CreateDispatcher();
        await TickAsync(dispatcher);
        Advance(NotificationLimits.RetryDelay);
        await TickAsync(dispatcher);

        Assert.Equal(1, client.Calls);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Failed, send.Status);
        Assert.Equal(NotificationFailureCategory.Unknown, send.FailureCategory);
    }

    private static NotificationSendRecord Sent(DateTimeOffset createdUtc) =>
        new()
        {
            Id = Guid.NewGuid(),
            Channel = NotificationChannelKind.Telegram,
            Kind = NotificationKind.Test,
            CreatedUtc = createdUtc,
            LastAttemptUtc = createdUtc,
            Attempts = 1,
            Status = NotificationSendStatus.Sent,
            HttpStatus = 200,
            SettingsVersion = 0,
        };
}
