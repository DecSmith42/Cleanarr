using System.Globalization;
using System.Runtime.CompilerServices;
using Cleanarr.Application.Notifications;
using Cleanarr.Application.Ranking;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     The notifications settings tab (design 10 sections 11 and 13.5). Each test starts its own Automation host; with
///     a <see cref="RecordingNotificationSink" />, the host's Telegram channel is configured with synthetic, distinctive
///     values and every message goes to the sink, never to Telegram.
/// </summary>
[Collection(Collections.Isolated)]
public sealed class NotificationIsolatedTests(IsolatedHostFixture fixture) : E2ETestBase
{
    private static readonly string DistinctiveChatDigits = RecordingNotificationSink
        .DistinctiveChatId
        .ToString(CultureInfo.InvariantCulture)
        .TrimStart('-');

    [Fact]
    public Task NotificationsTab_WithNoChannel_IsReadOnly() =>
        RunWithHostAsync(null,
            static _ => Task.CompletedTask,
            async (session, _) =>
            {
                var page = session.Page;

                await Expect(Ui.Heading(page, "Notification settings"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("notifications-read-only"))
                    .ToContainTextAsync("No notification channel is configured");

                await Expect(page
                        .GetByTestId("notification-channel-telegram")
                        .GetByTestId("notification-channel-status"))
                    .ToHaveTextAsync("Not configured");

                await Expect(page
                        .GetByTestId("notification-channel-webhook")
                        .GetByTestId("notification-channel-keys"))
                    .ToContainTextAsync("Notifications:Webhook:Url");

                await Expect(page.GetByTestId("notification-send-test"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("notification-save"))
                    .ToBeDisabledAsync();

                await Expect(page.GetByTestId("notification-history"))
                    .ToContainTextAsync("Nothing has been sent yet.");
            });

    [Fact]
    public Task NotificationsTab_SendsATest_AndShowsItInTheHistory_WithoutTheChannelSecrets()
    {
        var sink = new RecordingNotificationSink();

        return RunWithHostAsync(sink,
            static _ => Task.CompletedTask,
            async (session, _) =>
            {
                var page = session.Page;
                var telegram = page.GetByTestId("notification-channel-telegram");

                await Expect(telegram.GetByTestId("notification-channel-status"))
                    .ToHaveTextAsync("Configured");

                await Expect(page
                        .GetByTestId("notification-channel-webhook")
                        .GetByTestId("notification-channel-status"))
                    .ToHaveTextAsync("Not configured");

                await Expect(page.GetByTestId("notifications-read-only"))
                    .ToHaveCountAsync(0);

                // Titles are off in the host's configuration, so their switch is disabled with the key to set.
                await Expect(page.GetByLabel("Include the titles of deleted and would-be-deleted items"))
                    .ToBeDisabledAsync();

                await Expect(page.GetByTestId("notification-titles-disabled"))
                    .ToContainTextAsync("Notifications:AllowTitles");

                await telegram
                    .GetByTestId("notification-send-test")
                    .ClickAsync();

                await Expect(page.GetByText("Telegram test notification sent."))
                    .ToBeVisibleAsync();

                var message = Assert.Single(sink.Messages);
                Assert.Equal(NotificationKind.Test, message.Kind);

                var history = page.GetByTestId("notification-history");

                await Expect(Ui.CellsFor(history, "Kind"))
                    .ToHaveTextAsync(["Test"]);

                await Expect(Ui.CellsFor(history, "Status"))
                    .ToHaveTextAsync(["Sent"]);

                await Expect(Ui.CellsFor(history, "Channel"))
                    .ToHaveTextAsync(["Telegram"]);

                // The host clock is frozen, so the 30-second wait never ends in this test.
                await Expect(telegram.GetByTestId("notification-send-test"))
                    .ToBeDisabledAsync();

                var html = await page.ContentAsync();

                Assert.DoesNotContain("CLEANARR-TEST-TOKEN", html, StringComparison.Ordinal);
                Assert.DoesNotContain("987654321:", html, StringComparison.Ordinal);
                Assert.DoesNotContain(DistinctiveChatDigits, html, StringComparison.Ordinal);
            });
    }

    [Fact]
    public Task ScheduledDryRun_IsSentOnlyAfterDryRunResultsIsSwitchedOn()
    {
        var sink = new RecordingNotificationSink();

        return RunWithHostAsync(sink,
            async host =>
            {
                await RunScheduledCycleAsync(host);
                await TickAsync(host);

                // Dry-run results are off by default, so the finished scheduled dry run sends nothing.
                Assert.Empty(sink.Messages);
            },
            async (session, host) =>
            {
                var page = session.Page;

                await page
                    .GetByLabel("A scheduled dry run found items it would delete (sent silently on Telegram)")
                    .CheckAsync();

                await page
                    .GetByTestId("notification-save")
                    .ClickAsync();

                await Expect(page.GetByText("Notification settings saved as version 1."))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("notification-settings-version"))
                    .ToHaveTextAsync("Current version: v1");

                await TickAsync(host);

                var message = Assert.Single(sink.Messages);
                Assert.Equal(NotificationKind.DryRunResults, message.Kind);
                var runId = Assert.Single(message.Runs!).RunId;

                await page
                    .GetByTestId("notification-history-refresh")
                    .ClickAsync();

                var history = page.GetByTestId("notification-history");

                await Expect(Ui.CellsFor(history, "Kind"))
                    .ToHaveTextAsync(["Dry-run results"]);

                await Expect(Ui.CellsFor(history, "Status"))
                    .ToHaveTextAsync(["Sent"]);

                await Expect(history.GetByRole(AriaRole.Link, new() { Name = $"Run {runId.ToString("N")[..8]}" }))
                    .ToHaveAttributeAsync("href", AppRoutes.AutomationRun(runId));
            });
    }

    private static async Task RunScheduledCycleAsync(CleanarrE2EHost host)
    {
        Assert
            .IsType<ScenarioClock>(host.Services.GetRequiredService<Cleanarr.Domain.Time.IClock>())
            .Advance(TimeSpan.FromMinutes(1));

        await host
            .Services
            .GetRequiredService<RankingScheduler>()
            .RunScheduledCycleForTestsAsync(CancellationToken.None);
    }

    private static Task TickAsync(CleanarrE2EHost host) =>
        host
            .Services
            .GetRequiredService<NotificationDispatcher>()
            .RunTickAsync(CancellationToken.None);

    private async Task RunWithHostAsync(
        RecordingNotificationSink? sink,
        Func<CleanarrE2EHost, Task> arrange,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(E2EScenario.Automation,
            new E2EHostOptions
            {
                NotificationSink = sink,
            });

        await arrange(host.Host);

        await RunAsync(fixture.Browser,
            host.Host,
            Viewport.Desktop,
            AppRoutes.NotificationSettings,
            session => body(session, host.Host),
            testName);
    }
}
