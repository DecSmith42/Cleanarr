using Cleanarr.Application.Automation;
using Cleanarr.Application.Notifications;
using Cleanarr.Domain.Automation;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Notifications;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Design 10 section 13.5 through the production composition: the E2E host's recording sink stands in for the
///     Telegram client, and a scheduled dry run of the Automation scenario reaches it only when its event is switched on.
/// </summary>
public sealed class NotificationSinkTests
{
    [Fact]
    public async Task DefaultHost_ConfiguresNoChannel_AndRegistersNoDispatcher()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Automation);

        var configuration = host.Services.GetRequiredService<NotificationConfiguration>();

        Assert.False(configuration.AnyChannel);
        Assert.Null(host.Services.GetService<NotificationDispatcher>());
        Assert.Null(host.Services.GetService<ITelegramNotificationClient>());

        await using var scope = host.Services.CreateAsyncScope();

        var view = await scope
            .ServiceProvider
            .GetRequiredService<INotificationSettingsService>()
            .GetAsync();

        Assert.False(view.AnyChannelConfigured);
    }

    [Fact]
    public async Task ScheduledDryRun_ReachesTheSink_OnlyWhenDryRunResultsIsOn()
    {
        var sink = new RecordingNotificationSink();

        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Automation,
            new E2EHostOptions
            {
                NotificationSink = sink,
            });

        Assert.Same(sink, host.Services.GetRequiredService<ITelegramNotificationClient>());
        Assert.True(host.Services.GetRequiredService<NotificationConfiguration>().IsConfigured(NotificationChannelKind.Telegram));
        Assert.False(host.Services.GetRequiredService<NotificationConfiguration>().IsConfigured(NotificationChannelKind.Webhook));

        await AutomationExecutionTests.RunScheduledCycleAsync(host);

        var dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();

        // Dry-run results are off by default.
        await dispatcher.RunTickAsync(CancellationToken.None);
        Assert.Empty(sink.Messages);

        await using var scope = host.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<INotificationSettingsService>();

        await settings.SaveAsync(NotificationSettings.Default with { DryRunResults = true });
        await dispatcher.RunTickAsync(CancellationToken.None);

        var message = Assert.Single(sink.Messages);
        Assert.Equal(NotificationKind.DryRunResults, message.Kind);

        var run = Assert.Single(message.Runs!);
        Assert.Equal(NotificationLibrary.Movies, run.Library);
        Assert.Equal(AutomationMode.DryRun, run.Mode);
        Assert.True(run.Counts.WouldDelete > 0);

        var query = scope.ServiceProvider.GetRequiredService<IAutomationQueryService>();
        var overview = await query.GetOverviewAsync();
        var record = Assert.Single(overview.RecentRuns, candidate => candidate.Trigger == AutomationRunTrigger.Scheduled &&
                                                                     candidate.Mode == AutomationMode.DryRun);
        Assert.Equal(record.Id, run.RunId);

        var view = await settings.GetAsync();
        var entry = Assert.Single(view.History);
        Assert.Equal(NotificationKind.DryRunResults, entry.Send.Kind);
        Assert.Equal(NotificationSendStatus.Sent, entry.Send.Status);
        Assert.Equal([record.Id], entry.RunIds);

        // Once sent, a later tick sends nothing more.
        await dispatcher.RunTickAsync(CancellationToken.None);
        Assert.Single(sink.Messages);
    }
}
