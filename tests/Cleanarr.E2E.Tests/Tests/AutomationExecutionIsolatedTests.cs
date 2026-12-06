using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Ranking;
using Cleanarr.Domain.Automation;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Radarr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Automated execution (design 08 PR 4) with the host's master switch on. Each test starts its own Automation host.
///     Runs are set up through the application services, as the scheduler would run them; the browser checks what the
///     pages show and drives the confirmations. Every deletion goes to the fake Radarr only.
/// </summary>
[Collection(Collections.Isolated)]
public sealed partial class AutomationExecutionIsolatedTests(IsolatedHostFixture fixture) : E2ETestBase
{
    private const long Gibibyte = 1024L * 1024 * 1024;

    // The Automation scenario's seeded movie policy is a dry run of 5 items with this byte limit and target.
    private const long SeededMaxBytes = 100 * Gibibyte;
    private const long SeededTarget = 250 * Gibibyte;

    [Fact]
    public Task ExecuteRun_ShowsAutomatedAuditEntriesAndDeletedItems() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.DeletionHistory,
            async host =>
            {
                await PrepareExecuteAsync(host, 2);
                await RunScheduledCycleAsync(host);
            },
            async (session, host) =>
            {
                var page = session.Page;
                var radarr = Radarr(host);
                var run = await GetExecuteRunAsync(host);

                Assert.Equal(2, radarr.DeletedMovieIds.Count);

                var table = page.GetByTestId("deletion-audit-table");
                var runLabel = run.Id.ToString("N")[..8];

                await Expect(Ui.CellsFor(table, "Action"))
                    .ToHaveTextAsync([
                        $"Automated · run {runLabel} · automation policy v{run.AutomationPolicyVersion}",
                        $"Automated · run {runLabel} · automation policy v{run.AutomationPolicyVersion}",
                    ]);

                await Expect(Ui.CellsFor(table, "Outcome"))
                    .ToContainTextAsync(["Deleted", "Deleted"]);

                await Expect(page.GetByTestId("needs-review"))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.AutomationRun(run.Id));

                await Expect(Ui.Heading(page, "Automation run"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("dry-run-banner"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("automation-run-status"))
                    .ToHaveTextAsync("Stopped");

                await Expect(page.GetByTestId("automation-run-reason"))
                    .ToContainTextAsync("The limit of items per run was reached.");

                await Expect(page.GetByTestId("automation-run-summary"))
                    .ToContainTextAsync("Measured free at end");

                var items = page.GetByTestId("automation-run-items");

                await Expect(items.GetByTestId("automation-item-outcome"))
                    .ToHaveTextAsync(["Deleted", "Deleted"]);

                await Expect(Ui.CellsFor(items, "Measured free after"))
                    .ToHaveTextAsync([new Regex(@"^\d[\d,.]* GB$"), new Regex(@"^\d[\d,.]* GB$")]);

                var auditLinks = items.GetByTestId("automation-item-audit-link");

                await Expect(auditLinks)
                    .ToHaveCountAsync(2);

                await Expect(auditLinks.First)
                    .ToHaveAttributeAsync("href", AppRoutes.DeletionHistory);

                // An execute run is never offered for acknowledgement as a dry-run.
                await Expect(page.GetByTestId("acknowledge-dry-run"))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.Automation);

                var movies = page.GetByTestId("automation-library-movies");

                await Expect(movies.GetByTestId("automation-mode"))
                    .ToHaveTextAsync("Execute");

                await Expect(movies.GetByTestId("automation-latched-run"))
                    .ToHaveCountAsync(0);

                await Expect(movies.GetByTestId("automation-master-switch-off"))
                    .ToHaveCountAsync(0);

                var history = page.GetByTestId("automation-run-history");

                await Expect(Ui
                        .CellsFor(history, "Items")
                        .First)
                    .ToHaveTextAsync("2 of 2 deleted");

                await session.GotoAsync(AppRoutes.Ranking);

                await Expect(page.GetByTestId("automation-execute-notice"))
                    .ToContainTextAsync("Automation may delete recommended items, up to 2 items and 100.0 GB per run");

                await Expect(page.GetByTestId("automation-execute-disabled"))
                    .ToHaveCountAsync(0);
            });

    [Fact]
    public Task FailedDelete_LatchesTheLibraryAndAcknowledgeClearsIt() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.Automation,
            async host =>
            {
                await PrepareExecuteAsync(host, 2);

                Radarr(host)
                    .DeleteFault = new HttpRequestException("Synthetic failure.",
                    null,
                    HttpStatusCode.InternalServerError);

                await RunScheduledCycleAsync(host);
            },
            async (session, host) =>
            {
                var page = session.Page;
                var run = await GetExecuteRunAsync(host);

                Assert.Equal(AutomationStopReason.DeleteFailed, run.StopReason);
                Assert.Empty(Radarr(host).DeletedMovieIds);

                var movies = page.GetByTestId("automation-library-movies");
                var latched = movies.GetByTestId("automation-latched-run");

                await Expect(latched)
                    .ToHaveCountAsync(1);

                await Expect(latched)
                    .ToContainTextAsync("A deletion request failed, timed out or was interrupted.");

                await Expect(latched)
                    .ToContainTextAsync("Execution of movies is blocked until it is acknowledged.");

                // The DELETE was sent, so the attempt needs review as well.
                await Expect(movies.GetByTestId("automation-blocker"))
                    .ToContainTextAsync(["1 deletion attempt needs review."]);

                var acknowledge = latched.GetByRole(AriaRole.Button,
                    new()
                    {
                        Name = "Acknowledge",
                    });

                // Cancel acknowledges nothing.
                await acknowledge.ClickAsync();

                var dialog = page.GetByRole(AriaRole.Dialog);

                await Expect(dialog)
                    .ToContainTextAsync("Acknowledge this run?");

                await dialog
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Cancel",
                        })
                    .ClickAsync();

                await Expect(dialog)
                    .ToHaveCountAsync(0);

                await Expect(latched)
                    .ToHaveCountAsync(1);

                await acknowledge.ClickAsync();

                await Expect(dialog)
                    .ToContainTextAsync("may have been applied. Check in Radarr whether the item is still there");

                await dialog
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Acknowledge",
                            Exact = true,
                        })
                    .ClickAsync();

                await Expect(dialog)
                    .ToHaveCountAsync(0);

                await Expect(latched)
                    .ToHaveCountAsync(0);

                // Acknowledging the run is not a review of the attempt: that still needs one.
                await Expect(movies.GetByTestId("automation-blocker"))
                    .ToContainTextAsync(["1 deletion attempt needs review."]);

                await using var scope = host.Services.CreateAsyncScope();

                var library = Assert.Single((await scope
                            .ServiceProvider
                            .GetRequiredService<IAutomationQueryService>()
                            .GetOverviewAsync())
                        .Libraries,
                    status => status.Library == AutomationLibrary.Movies);

                Assert.NotNull(library.LatchedRuns);
                Assert.Empty(library.LatchedRuns);
            });

    [Fact]
    public Task Settings_SavingExecuteAsksFirstAndNeedsTheAcknowledgedLimits() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.AutomationMovieSettings,
            AcknowledgeSeededDryRunAsync,
            async (session, host) =>
            {
                var page = session.Page;
                var version = await ReadPolicyVersionAsync(page);

                await Expect(page.GetByTestId("automation-execute-status"))
                    .ToContainTextAsync("Execute can be saved with these limits and target.");

                await Expect(page.GetByTestId("automation-acknowledged-dry-run"))
                    .ToContainTextAsync("up to 5 items and 100.0 GB per run, with a target of 250.0 GB");

                await SelectModeAsync(page, "Execute");

                await SaveButton(page)
                    .ClickAsync();

                var dialog = page.GetByRole(AriaRole.Dialog);

                await Expect(dialog)
                    .ToContainTextAsync("Automation may delete up to 5 items and 100.0 GB per run from movies, at most " +
                                        "once every 1 day, until free space reaches 250.0 GB. Files are deleted and " +
                                        "items are not added to the import exclusion list.");

                // Cancel saves nothing.
                await dialog
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Cancel",
                        })
                    .ClickAsync();

                await Expect(dialog)
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("automation-policy-version"))
                    .ToHaveTextAsync($"Current version: v{version}");

                await SaveButton(page)
                    .ClickAsync();

                await dialog
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Save and allow deletion",
                        })
                    .ClickAsync();

                await Expect(page.GetByTestId("automation-policy-version"))
                    .ToHaveTextAsync($"Current version: v{version + 1}");

                await Expect(Ui
                        .CellsFor(page.GetByTestId("automation-policy-history"), "Mode")
                        .First)
                    .ToHaveTextAsync("Execute");

                await using (var scope = host.Services.CreateAsyncScope())
                {
                    var saved = await scope
                        .ServiceProvider
                        .GetRequiredService<IAutomationSettingsService>()
                        .GetAsync(AutomationLibrary.Movies);

                    Assert.Equal(AutomationMode.Execute, saved.Current.Mode);
                }

                // Limits that differ from the acknowledged dry-run block Execute, on the page and before any save.
                await Ui.FillFieldAsync(page.GetByLabel("Most items per run"), "3");

                await Expect(page.GetByTestId("automation-execute-blocked"))
                    .ToHaveTextAsync($"Execute is unavailable: {AutomationText.ExecuteNeedsAcknowledgedDryRunReason}");

                await SaveButton(page)
                    .ClickAsync();

                await Expect(page.GetByTestId("automation-settings-error"))
                    .ToHaveTextAsync(AutomationText.ExecuteNeedsAcknowledgedDryRunReason);

                await Expect(dialog)
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("automation-policy-version"))
                    .ToHaveTextAsync($"Current version: v{version + 1}");
            });

    [Fact]
    public Task RunDetail_AcknowledgesAReviewedDryRun() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.Automation,
            _ => Task.CompletedTask,
            async (session, host) =>
            {
                var page = session.Page;
                var runId = await TriggerDryRunAsync(host);

                await session.GotoAsync(AppRoutes.AutomationRun(runId));

                await Expect(page.GetByTestId("automation-run-acknowledged"))
                    .ToHaveCountAsync(0);

                await page
                    .GetByTestId("acknowledge-dry-run")
                    .ClickAsync();

                var dialog = page.GetByRole(AriaRole.Dialog);

                await Expect(dialog)
                    .ToContainTextAsync("I reviewed this dry-run; Execute may be saved with these limits for 7 days.");

                await dialog
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Acknowledge",
                            Exact = true,
                        })
                    .ClickAsync();

                await Expect(page.GetByTestId("automation-run-acknowledged"))
                    .ToContainTextAsync("Acknowledged:");

                await Expect(page.GetByTestId("acknowledge-dry-run"))
                    .ToHaveCountAsync(0);

                await using var scope = host.Services.CreateAsyncScope();

                var view = await scope
                    .ServiceProvider
                    .GetRequiredService<IAutomationSettingsService>()
                    .GetAsync(AutomationLibrary.Movies);

                Assert.Equal(runId, view.AcknowledgedDryRun?.Id);
                Assert.Null(view.ExecuteBlockedReason);
            });

    private static FakeRadarrClient Radarr(CleanarrE2EHost host) =>
        Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());

    private static async Task<Guid> TriggerDryRunAsync(CleanarrE2EHost host)
    {
        var outcome = await host
            .Services
            .GetRequiredService<IAutomationScheduler>()
            .TriggerAutomationDryRunAsync(AutomationLibrary.Movies);

        Assert.NotNull(outcome.RunId);
        Assert.True(outcome.Status is AutomationRunStatus.Completed or AutomationRunStatus.Stopped,
            $"The dry-run ended {outcome.Status}.");

        return outcome.RunId.Value;
    }

    /// <summary>Runs a manual dry-run under the scenario's seeded policy and acknowledges it.</summary>
    private static async Task AcknowledgeSeededDryRunAsync(CleanarrE2EHost host)
    {
        var runId = await TriggerDryRunAsync(host);

        await using var scope = host.Services.CreateAsyncScope();

        await scope
            .ServiceProvider
            .GetRequiredService<IAutomationSettingsService>()
            .AcknowledgeRunAsync(runId);
    }

    /// <summary>
    ///     Saves a dry-run policy with <paramref name="maxItems" />, runs and acknowledges a manual dry-run under it, then
    ///     saves the same limits in Execute (design 08 O3).
    /// </summary>
    private static async Task PrepareExecuteAsync(CleanarrE2EHost host, int maxItems)
    {
        var input = new AutomationPolicyInput
        {
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = maxItems,
                MaxBytesPerRun = SeededMaxBytes,
                MinimumGapBetweenRuns = TimeSpan.FromHours(24),
            },
            TargetFreeBytes = SeededTarget,
        };

        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider
                .GetRequiredService<IAutomationSettingsService>()
                .SaveAsync(AutomationLibrary.Movies, input);
        }

        var runId = await TriggerDryRunAsync(host);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<IAutomationSettingsService>();

            await settings.AcknowledgeRunAsync(runId);

            await settings.SaveAsync(AutomationLibrary.Movies,
                input with
                {
                    Mode = AutomationMode.Execute,
                });
        }
    }

    /// <summary>
    ///     Advances the scenario clock, so the cycle's movie ranking does not tie with the seeded one, and runs one
    ///     scheduled cycle, the only path that starts an execute run.
    /// </summary>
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

    private static async Task<AutomationRunRecord> GetExecuteRunAsync(CleanarrE2EHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<IAutomationQueryService>()
            .GetOverviewAsync();

        return Assert.Single(overview.RecentRuns, run => run.Mode == AutomationMode.Execute);
    }

    private static async Task SelectModeAsync(IPage page, string mode)
    {
        await page
            .GetByTestId("automation-mode-select")
            .ClickAsync();

        await page
            .GetByRole(AriaRole.Option,
                new()
                {
                    Name = mode,
                    Exact = true,
                })
            .ClickAsync();

        await Expect(page.GetByRole(AriaRole.Option))
            .ToHaveCountAsync(0);
    }

    private static ILocator SaveButton(IPage page) =>
        Ui.Button(page, "Save automation policy");

    private static async Task<int> ReadPolicyVersionAsync(IPage page)
    {
        var chip = page.GetByTestId("automation-policy-version");

        await Expect(chip)
            .ToContainTextAsync(PolicyVersionPattern());

        var match = PolicyVersionPattern()
            .Match(await chip.InnerTextAsync());

        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"Current version: v(\d+)")]
    private static partial Regex PolicyVersionPattern();

    /// <summary>
    ///     Starts an Automation host with the master switch on, runs <paramref name="arrange" /> against it before the
    ///     browser opens, and runs one browser session.
    /// </summary>
    private async Task RunWithHostAsync(
        Viewport viewport,
        string route,
        Func<CleanarrE2EHost, Task> arrange,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(E2EScenario.Automation,
            new E2EHostOptions
            {
                AllowAutomationExecution = true,
            });

        await arrange(host.Host);
        await RunAsync(fixture.Browser, host.Host, viewport, route, session => body(session, host.Host), testName);
    }
}
