using System.Globalization;
using System.Text.Json;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Notifications;
using Cleanarr.Domain.Automation;
using Cleanarr.Notifications;

namespace Cleanarr.Application.Tests.Notifications;

/// <summary>Design 10 section 11: the settings tab's service, its test send and the /automation delivery line.</summary>
public sealed class NotificationSettingsServiceTests
{
    private readonly NotificationHarness _harness = new();

    private RecordingNotificationClient Client =>
        _harness.Recorded;

    [Fact]
    public async Task View_ShowsWhichChannelsAreConfigured_AndNoConfiguredValue()
    {
        _harness.WebhookConfigured = true;
        _harness.Webhook = new RecordingNotificationClient();

        var view = await _harness
            .CreateSettingsService()
            .GetAsync();

        Assert.Equal(0, view.Settings.Version);
        Assert.True(view.AnyChannelConfigured);
        Assert.False(view.AllowTitles);
        Assert.Equal([NotificationChannelKind.Telegram, NotificationChannelKind.Webhook],
            view.Channels.Select(channel => channel.Channel));
        Assert.All(view.Channels, channel => Assert.True(channel.Configured));
        Assert.All(view.Channels, channel => Assert.False(channel.UsesPlainHttp));

        var serialized = JsonSerializer.Serialize(view);

        Assert.DoesNotContain("CLEANARR-TEST-TOKEN", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(NotificationHarness.DistinctiveChatId.ToString(CultureInfo.InvariantCulture)[1..],
            serialized,
            StringComparison.Ordinal);
        Assert.DoesNotContain("CLEANARR-HOOK", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("receiver.home.example", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task View_WithNoChannel_IsReadOnly_AndSavingIsRefused()
    {
        _harness.TelegramConfigured = false;
        var service = _harness.CreateSettingsService();

        var view = await service.GetAsync();

        Assert.False(view.AnyChannelConfigured);
        Assert.All(view.Channels, channel => Assert.False(channel.Configured));

        await Assert.ThrowsAsync<NotificationSettingsException>(() =>
            service.SaveAsync(NotificationSettings.Default with { DryRunResults = true }));

        Assert.Equal(0, (await _harness.Store.GetSettingsAsync()).Version);
    }

    [Fact]
    public async Task Save_CreatesAVersion_AndKeepsTheSwitchesTheTabShowsDisabled()
    {
        // Titles are not allowed by configuration, and the webhook is not configured.
        await _harness.SaveSettingsAsync(settings => settings with { WebhookEnabled = false });

        var saved = await _harness
            .CreateSettingsService()
            .SaveAsync(NotificationSettings.Default with
            {
                DryRunResults = true,
                RunDeleted = false,
                IncludeTitles = true,
                WebhookEnabled = true,
                TelegramEnabled = false,
            });

        Assert.Equal(2, saved.Version);
        Assert.True(saved.DryRunResults);
        Assert.False(saved.RunDeleted);
        Assert.False(saved.TelegramEnabled);
        Assert.False(saved.IncludeTitles);
        Assert.False(saved.WebhookEnabled);
        Assert.Equal(saved, await _harness.Store.GetSettingsAsync());
    }

    [Fact]
    public async Task Save_StoresTheTitleSwitch_OnlyWhenTheConfigurationAllowsTitles()
    {
        _harness.AllowTitles = true;

        var saved = await _harness
            .CreateSettingsService()
            .SaveAsync(NotificationSettings.Default with { IncludeTitles = true });

        Assert.True(saved.IncludeTitles);
    }

    [Fact]
    public async Task TestSend_SendsTheFixedMessage_AndRecordsItLikeAnyOtherSend()
    {
        var service = _harness.CreateSettingsService();

        var result = await service.SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(NotificationTestOutcome.Sent, result.Outcome);

        var message = Assert.Single(Client.Messages);
        Assert.Equal(NotificationKind.Test, message.Kind);
        Assert.Null(message.Runs);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(message.SendId, send.Id);
        Assert.Equal(NotificationKind.Test, send.Kind);
        Assert.Equal(NotificationSendStatus.Sent, send.Status);
        Assert.Equal(1, send.Attempts);

        var row = Assert.Single(_harness.Store.Events);
        Assert.StartsWith(NotificationEventKeys.TestPrefix, row.EventKey, StringComparison.Ordinal);
        Assert.Equal(NotificationEventStatus.Carried, row.Status);
        Assert.Equal(send.Id, row.SendId);

        var view = await service.GetAsync();
        var entry = Assert.Single(view.History);
        Assert.Equal(send.Id, entry.Send.Id);
        Assert.Equal(1, entry.EventCount);
        Assert.Empty(entry.RunIds);

        var telegram = view.Channels.Single(channel => channel.Channel == NotificationChannelKind.Telegram);
        Assert.Equal(send.CreatedUtc + NotificationLimits.TestCooldown, telegram.TestAvailableUtc);
    }

    [Fact]
    public async Task TestSend_IsAllowedWhileTheChannelSwitchIsOff()
    {
        await _harness.SaveSettingsAsync(settings => settings with { TelegramEnabled = false });

        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(NotificationTestOutcome.Sent, result.Outcome);
        Assert.Single(Client.Messages);
    }

    [Fact]
    public async Task TestSend_ToAnUnconfiguredChannel_SendsNothing()
    {
        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Webhook);

        Assert.Equal(NotificationTestOutcome.NotConfigured, result.Outcome);
        Assert.Empty(_harness.Store.Sends);
        Assert.Empty(Client.Messages);
    }

    [Fact]
    public async Task TestSend_WhileAnAutomationRunIsActive_SendsNothing()
    {
        using (_harness.Automation.RunControl.Register(AutomationLibrary.Movies, Guid.NewGuid(), new()))
        {
            var result = await _harness
                .CreateSettingsService()
                .SendTestAsync(NotificationChannelKind.Telegram);

            Assert.Equal(NotificationTestOutcome.RunActive, result.Outcome);
        }

        Assert.Empty(_harness.Store.Sends);
        Assert.Empty(Client.Messages);
    }

    [Fact]
    public async Task TestSend_AtMostOncePer30Seconds_PerChannel()
    {
        var service = _harness.CreateSettingsService();

        Assert.Equal(NotificationTestOutcome.Sent, (await service.SendTestAsync(NotificationChannelKind.Telegram)).Outcome);

        _harness.Clock.UtcNow += TimeSpan.FromSeconds(29);
        Assert.Equal(NotificationTestOutcome.TooSoon, (await service.SendTestAsync(NotificationChannelKind.Telegram)).Outcome);

        // A second service, as another browser tab, shares the record.
        Assert.Equal(NotificationTestOutcome.TooSoon,
            (await _harness
                .CreateSettingsService()
                .SendTestAsync(NotificationChannelKind.Telegram)).Outcome);

        _harness.Clock.UtcNow += TimeSpan.FromSeconds(1);
        Assert.Equal(NotificationTestOutcome.Sent, (await service.SendTestAsync(NotificationChannelKind.Telegram)).Outcome);

        Assert.Equal(2, Client.Messages.Count);
    }

    [Fact]
    public async Task TwoTestsAtOnce_SendOne()
    {
        var gate = new NotificationSendGate();
        var release = new TaskCompletionSource();

        Client.OnSend = _ => release.Task;

        var first = _harness
            .CreateSettingsService(gate)
            .SendTestAsync(NotificationChannelKind.Telegram);

        var second = _harness
            .CreateSettingsService(gate)
            .SendTestAsync(NotificationChannelKind.Telegram);

        release.SetResult();

        var outcomes = (await Task.WhenAll(first, second))
            .Select(result => result.Outcome)
            .Order()
            .ToList();

        Assert.Equal([NotificationTestOutcome.Sent, NotificationTestOutcome.TooSoon], outcomes);
        Assert.Single(Client.Messages);
    }

    [Fact]
    public async Task TestSend_WaitsForATickThatIsSending_SoTheyNeverReadTheSameHourlyCount()
    {
        // Eleven sends this hour: the tick takes the last place, and the test, run only after it, finds the hour used up.
        for (var index = 0; index < NotificationLimits.SendsPerHour - 1; index++)
            _harness.Store.SeedSend(new()
            {
                Id = Guid.NewGuid(),
                Channel = NotificationChannelKind.Telegram,
                Kind = NotificationKind.RunDeleted,
                CreatedUtc = _harness.Clock.UtcNow.AddMinutes(-10),
                LastAttemptUtc = _harness.Clock.UtcNow.AddMinutes(-10),
                Attempts = 1,
                Status = NotificationSendStatus.Sent,
                SettingsVersion = 0,
            });

        await _harness.Control.SetPausedAsync(true, _harness.Clock.UtcNow);

        var release = new TaskCompletionSource<bool>();
        var test = (Task<NotificationTestResult>?)null;

        Client.OnSend = async _ =>
        {
            Client.OnSend = null;
            test = _harness
                .CreateSettingsService()
                .SendTestAsync(NotificationChannelKind.Telegram);

            await Task.Delay(TimeSpan.FromMilliseconds(200));

            // The tick holds the send gate, so the test has not got past it.
            release.SetResult(test.IsCompleted);
        };

        var tick = await _harness
            .CreateDispatcher(_harness.SendGate)
            .RunTickAsync(CancellationToken.None);

        Assert.False(await release.Task);
        Assert.Equal(1, tick.Sent);

        var result = await test!;

        Assert.Equal(NotificationTestOutcome.HourlyLimit, result.Outcome);
        Assert.Equal(NotificationKind.AutomationPaused, Assert.Single(Client.Messages).Kind);
    }

    [Fact]
    public async Task TestSend_CountsTowardTheHourlyLimit_AndIsRefusedWhenItIsUsedUp()
    {
        for (var index = 0; index < NotificationLimits.SendsPerHour; index++)
            _harness.Store.SeedSend(new()
            {
                Id = Guid.NewGuid(),
                Channel = NotificationChannelKind.Telegram,
                Kind = NotificationKind.RunDeleted,
                CreatedUtc = _harness.Clock.UtcNow.AddMinutes(-10),
                LastAttemptUtc = _harness.Clock.UtcNow.AddMinutes(-10),
                Attempts = 1,
                Status = NotificationSendStatus.Sent,
                SettingsVersion = 0,
            });

        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(NotificationTestOutcome.HourlyLimit, result.Outcome);
        Assert.Empty(Client.Messages);
        Assert.Equal(NotificationLimits.SendsPerHour, _harness.Store.Sends.Count);
    }

    [Fact]
    public async Task TestSend_ThatFailsBeforeSending_IsTriedAgainLikeAnyOtherSend()
    {
        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Unreachable);

        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(NotificationTestOutcome.Failed, result.Outcome);
        Assert.Equal(NotificationFailureCategory.Unreachable, result.FailureCategory);
        Assert.True(result.WillRetry);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Failed, send.Status);
        Assert.Equal(_harness.Clock.UtcNow + NotificationLimits.RetryDelay, send.NextAttemptUtc);
    }

    [Fact]
    public async Task TestSend_ThroughAChannelSwitchedOff_ThatFailsBeforeSending_IsNotTriedAgain()
    {
        // The dispatcher only retries on channels whose switch is on, so such a retry would wait and go out late.
        await _harness.SaveSettingsAsync(settings => settings with { TelegramEnabled = false });
        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Unreachable);

        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(NotificationTestOutcome.Failed, result.Outcome);
        Assert.False(result.WillRetry);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationSendStatus.Failed, send.Status);
        Assert.Null(send.NextAttemptUtc);
    }

    [Fact]
    public async Task TestSend_ThatAReceiverRejects_IsFinal()
    {
        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Rejected, 401);

        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(new NotificationTestResult(NotificationTestOutcome.Failed, NotificationFailureCategory.Rejected, 401),
            result);

        var send = Assert.Single(_harness.Store.Sends);
        Assert.Equal(NotificationFailureCategory.Rejected, send.FailureCategory);
        Assert.Equal(401, send.HttpStatus);
        Assert.Null(send.NextAttemptUtc);
    }

    [Fact]
    public async Task TestSend_ThroughAClientThatThrows_IsRecordedAsUnknown()
    {
        _harness.Telegram = new ThrowingNotificationClient();

        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(NotificationTestOutcome.Failed, result.Outcome);
        Assert.Equal(NotificationFailureCategory.Unknown, result.FailureCategory);
        Assert.False(result.WillRetry);
        Assert.Equal(NotificationSendStatus.Failed, Assert.Single(_harness.Store.Sends).Status);
    }

    [Fact]
    public async Task TestSend_IsNotCancelledOnceItsSendIsRecorded()
    {
        using var lifetime = new CancellationTokenSource();

        // The page closes while the request is out.
        Client.OnSend = _ =>
        {
            lifetime.Cancel();

            return Task.CompletedTask;
        };

        var result = await _harness
            .CreateSettingsService()
            .SendTestAsync(NotificationChannelKind.Telegram, lifetime.Token);

        Assert.Equal(NotificationTestOutcome.Sent, result.Outcome);
        Assert.Equal(NotificationSendStatus.Sent, Assert.Single(_harness.Store.Sends).Status);
    }

    [Fact]
    public async Task RunDeliveryFailures_ReportTheLatestRunSendPerChannel_WhenItFailed()
    {
        var run = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.ServerError, 503);

        await _harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        var service = _harness.CreateSettingsService();
        var failure = Assert.Single(await service.GetRunDeliveryFailuresAsync());

        Assert.Equal(NotificationChannelKind.Telegram, failure.Channel);
        Assert.Equal(run.Id, failure.RunId);
        Assert.Equal(NotificationFailureCategory.ServerError, failure.FailureCategory);
        Assert.Equal(503, failure.HttpStatus);
        Assert.False(failure.RetryDue);

        // A failed test send is not a run's delivery.
        _harness.Clock.UtcNow += TimeSpan.FromMinutes(1);
        await service.SendTestAsync(NotificationChannelKind.Telegram);

        Assert.Equal(run.Id, Assert.Single(await service.GetRunDeliveryFailuresAsync()).RunId);

        // A later run whose notification went out clears the line.
        Client.Result = _ => NotificationSendResult.Success(200);

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        _harness.Clock.UtcNow += TimeSpan.FromMinutes(1);

        await _harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        Assert.Empty(await service.GetRunDeliveryFailuresAsync());
    }

    [Fact]
    public async Task RunDeliveryFailure_PromisesARetry_OnlyWithinTheMaximumEventAge()
    {
        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Unreachable);

        await _harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        var service = _harness.CreateSettingsService();
        Assert.True(Assert.Single(await service.GetRunDeliveryFailuresAsync()).RetryDue);

        // Cleanarr was stopped past the window: the send keeps its next attempt time, but the dispatcher never tries it.
        _harness.Clock.UtcNow += NotificationLimits.MaxEventAge + TimeSpan.FromMinutes(1);

        var failure = Assert.Single(await service.GetRunDeliveryFailuresAsync());
        Assert.NotNull(Assert.Single(_harness.Store.Sends).NextAttemptUtc);
        Assert.False(failure.RetryDue);
    }

    [Fact]
    public async Task RetryIsPromised_OnlyWhileTheChannelIsSwitchedOn()
    {
        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Unreachable);

        await _harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        var service = _harness.CreateSettingsService();

        Assert.True(Assert.Single(await service.GetRunDeliveryFailuresAsync()).RetryDue);
        Assert.True(Assert.Single((await service.GetAsync()).History).RetryPending);

        // Switched off, the dispatcher's retry step no longer reads the channel, so nothing promises a retry.
        await service.SaveAsync(NotificationSettings.Default with { TelegramEnabled = false });

        var failure = Assert.Single(await service.GetRunDeliveryFailuresAsync());
        var entry = Assert.Single((await service.GetAsync()).History);

        Assert.NotNull(Assert.Single(_harness.Store.Sends).NextAttemptUtc);
        Assert.False(failure.RetryDue);
        Assert.False(entry.RetryPending);

        // Switched back on within the window, the send is tried again, and the promise returns.
        await service.SaveAsync(NotificationSettings.Default with { TelegramEnabled = true });

        Assert.True(Assert.Single(await service.GetRunDeliveryFailuresAsync()).RetryDue);
        Assert.True(Assert.Single((await service.GetAsync()).History).RetryPending);

        _harness.Clock.UtcNow += TimeSpan.FromMinutes(1);

        await _harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        Assert.Equal(2, Assert.Single(_harness.Store.Sends).Attempts);
    }

    [Fact]
    public async Task RetryIsNotPromised_ForAChannelNoLongerConfigured()
    {
        _harness.WebhookConfigured = true;
        _harness.Webhook = new RecordingNotificationClient();

        _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        Client.Result = _ => NotificationSendResult.Failure(NotificationFailureCategory.Unreachable);

        await _harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        Assert.True(Assert.Single(await _harness
                .CreateSettingsService()
                .GetRunDeliveryFailuresAsync())
            .RetryDue);

        // Restarted with the Telegram keys removed: the dispatcher never serves the channel, so its failed send is kept in
        // the history with no retry promised, and /automation shows no line for a channel that is not configured.
        _harness.TelegramConfigured = false;
        var service = _harness.CreateSettingsService();

        var telegram = Assert.Single((await service.GetAsync()).History,
            entry => entry.Send.Channel == NotificationChannelKind.Telegram);

        Assert.Equal(NotificationSendStatus.Failed, telegram.Send.Status);
        Assert.NotNull(telegram.Send.NextAttemptUtc);
        Assert.False(telegram.RetryPending);
        Assert.Empty(await service.GetRunDeliveryFailuresAsync());
    }

    [Fact]
    public async Task History_ListsHeldAndExpiredEvents_AndLinksTheRunsASendCarried()
    {
        var run = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            outcomes: [AutomationItemOutcome.Deleted]);

        var old = _harness.SeedRun(AutomationMode.Execute,
            AutomationRunStatus.Completed,
            AutomationStopReason.TargetReached,
            completedAgo: TimeSpan.FromHours(25),
            outcomes: [AutomationItemOutcome.Deleted]);

        // The process started before the old run, so it is in the backlog window but past the maximum event age.
        _harness.ProcessStart = _harness.Clock.UtcNow.AddDays(-2);

        await _harness
            .CreateDispatcher()
            .RunTickAsync(CancellationToken.None);

        var view = await _harness
            .CreateSettingsService()
            .GetAsync();

        var entry = Assert.Single(view.History);
        Assert.Equal(NotificationKind.RunDeleted, entry.Send.Kind);
        Assert.Equal([run.Id], entry.RunIds);

        var expired = Assert.Single(view.UnsentEvents);
        Assert.Equal(NotificationEventStatus.Expired, expired.Status);
        Assert.Equal(old.Id, expired.RunId);
    }
}
