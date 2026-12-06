using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Cleanarr.Application.Automation;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Automation coverage that changes persisted state: dry-runs, pause and resume, and policy saves. Each test starts
///     its own Automation host, so no other test sees its runs, its policy versions or its kill switch. A dry-run never
///     sends a deletion, so every movie stays in the fake Radarr.
/// </summary>
[Collection(Collections.Isolated)]
public sealed partial class AutomationIsolatedTests(IsolatedHostFixture fixture) : E2ETestBase
{
    private const int RefusedTmdbId = 800_002;
    private const string RefusedTitle = "Copperline Drift";

    [Fact]
    public async Task Scenario_ManualDryRunPlansItemsAndRefusesTheChangedMovie()
    {
        await using var host = await fixture.StartHostAsync(E2EScenario.Automation);

        var outcome = await host
            .Host
            .Services
            .GetRequiredService<IAutomationScheduler>()
            .TriggerAutomationDryRunAsync(AutomationLibrary.Movies);

        Assert.Null(outcome.SkipReason);
        Assert.NotNull(outcome.RunId);

        await using var scope = host.Host.Services.CreateAsyncScope();

        var detail = await scope
            .ServiceProvider
            .GetRequiredService<IAutomationQueryService>()
            .GetRunAsync(outcome.RunId.Value);

        Assert.NotNull(detail);
        Assert.Equal(AutomationRunStatus.Completed, detail.Run.Status);
        Assert.Equal(AutomationRunTrigger.ManualDryRun, detail.Run.Trigger);

        var refused = Assert.Single(detail.Items, item => item.Outcome == AutomationItemOutcome.WouldRefuse);
        Assert.Equal(RefusedTmdbId, refused.TmdbId);
        Assert.NotEmpty(refused.Reasons);

        Assert.Equal(3, detail.Items.Count(item => item.Outcome == AutomationItemOutcome.WouldDelete));
    }

    [Fact]
    public Task Settings_SaveCreatesANewVersionAndListsItInHistory() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.AutomationMovieSettings,
            async (session, _) =>
            {
                var page = session.Page;
                var version = await ReadPolicyVersionAsync(page);

                // A target above the 300 GB ranking buffer is refused on the page, before anything is saved.
                await Ui.FillFieldAsync(page.GetByLabel("Free-space target (GB)"), "400");

                await SaveButton(page)
                    .ClickAsync();

                await Expect(page.GetByTestId("automation-settings-error"))
                    .ToContainTextAsync("no larger than the ranking policy's free-space buffer (300.0 GB)");

                await Expect(page.GetByTestId("automation-policy-version"))
                    .ToHaveTextAsync($"Current version: v{version}");

                await Ui.FillFieldAsync(page.GetByLabel("Most items per run"), "3");
                await Ui.FillFieldAsync(page.GetByLabel("Free-space target (GB)"), "200");
                await Ui.FillFieldAsync(page.GetByLabel("Minimum gap between runs (hours)"), "36");

                await SaveButton(page)
                    .ClickAsync();

                await Expect(page.GetByTestId("automation-policy-version"))
                    .ToHaveTextAsync($"Current version: v{version + 1}");

                await Expect(page.GetByTestId("automation-settings-error"))
                    .ToHaveCountAsync(0);

                var history = page.GetByTestId("automation-policy-history");

                await Expect(Ui.CellsFor(history, "Version").First)
                    .ToHaveTextAsync($"v{version + 1}");

                await Expect(Ui.CellsFor(history, "Items per run").First)
                    .ToHaveTextAsync("3");

                await Expect(Ui.CellsFor(history, "Target").First)
                    .ToHaveTextAsync("200.0 GB");

                await Expect(Ui.CellsFor(history, "Gap").First)
                    .ToHaveTextAsync("36 hours");

                await Expect(Ui.CellsFor(history, "Version").Nth(1))
                    .ToHaveTextAsync($"v{version}");

                // Reload from persistence rather than trusting the in-memory edit model.
                await session.GotoAsync(AppRoutes.AutomationMovieSettings);

                await Expect(page.GetByLabel("Most items per run"))
                    .ToHaveValueAsync("3");

                await Expect(page.GetByLabel("Free-space target (GB)"))
                    .ToHaveValueAsync("200");

                await Expect(page.GetByLabel("Minimum gap between runs (hours)"))
                    .ToHaveValueAsync("36");

                await Expect(page.GetByTestId("automation-execute-blocked"))
                    .ToContainTextAsync("Execution is disabled by Automation:AllowExecution.");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task DryRun_FromTheOverviewShowsProjectedFiguresAndItemOutcomes(Viewport viewport) =>
        RunWithHostAsync(viewport,
            AppRoutes.Automation,
            async (session, _) =>
            {
                var page = session.Page;
                var movies = page.GetByTestId("automation-library-movies");

                await movies
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Run dry-run now",
                        })
                    .ClickAsync();

                var outcome = movies.GetByTestId("dry-run-outcome");

                await Expect(outcome)
                    .ToContainTextAsync("Dry-run completed. Every planned item was checked. Nothing was deleted.");

                await Expect(movies.GetByTestId("automation-last-run"))
                    .ToContainTextAsync("Completed");

                var history = page.GetByTestId("automation-run-history");

                await Expect(Ui.CellsFor(history, "Trigger"))
                    .ToHaveTextAsync(["Manual dry-run"]);

                await Expect(Ui.CellsFor(history, "Items"))
                    .ToHaveTextAsync(["3 of 4 would delete"]);

                await Expect(Ui.CellsFor(history, "Free at end"))
                    .ToContainTextAsync(["(projected)"]);

                await outcome
                    .GetByRole(AriaRole.Link,
                        new()
                        {
                            Name = "View the run",
                        })
                    .ClickAsync();

                await Expect(page)
                    .ToHaveURLAsync(RunRoutePattern());

                await AssertDryRunDetailAsync(page);
            });

    [Fact]
    public Task MovieRanking_NoticeLinksToTheLastDryRun() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("ranking-latest-run"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("automation-last-dry-run"))
                    .ToHaveCountAsync(0);

                var outcome = await host
                    .Services
                    .GetRequiredService<IAutomationScheduler>()
                    .TriggerAutomationDryRunAsync(AutomationLibrary.Movies);

                Assert.NotNull(outcome.RunId);

                // The notice reloads when a run ends, so the open page links the new dry-run without a reload.
                var link = page
                    .GetByTestId("automation-last-dry-run")
                    .GetByRole(AriaRole.Link,
                        new()
                        {
                            Name = "View the last automation dry-run",
                        });

                await Expect(link)
                    .ToHaveAttributeAsync("href", AppRoutes.AutomationRun(outcome.RunId.Value));

                await link.ClickAsync();

                await Expect(page)
                    .ToHaveURLAsync(RunRoutePattern());

                await AssertDryRunDetailAsync(page);
            });

    [Fact]
    public Task Pause_ShowsTheWarningSkipsDryRunsAndResumeClearsIt() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.Automation,
            async (session, _) =>
            {
                var page = session.Page;
                var movies = page.GetByTestId("automation-library-movies");

                // Stopping is one click: no confirmation.
                await Ui
                    .Button(page, "Pause all automation")
                    .ClickAsync();

                await Expect(page.GetByTestId("automation-paused-notice"))
                    .ToContainTextAsync("All automation is paused.");

                await Expect(Ui.Button(page, "Resume automation"))
                    .ToBeVisibleAsync();

                await movies
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Run dry-run now",
                        })
                    .ClickAsync();

                await Expect(movies.GetByTestId("dry-run-outcome"))
                    .ToContainTextAsync("Dry-run skipped: All automation is paused.");

                // Skipped runs are hidden by default.
                var history = page.GetByTestId("automation-run-history");

                await Expect(history)
                    .ToContainTextAsync("Every recorded run was skipped.");

                await page
                    .GetByLabel("Hide skipped runs")
                    .UncheckAsync();

                await Expect(Ui.CellsFor(history, "Status"))
                    .ToHaveTextAsync(["Skipped"]);

                await Expect(Ui.CellsFor(history, "Reason"))
                    .ToHaveTextAsync(["All automation is paused."]);

                // The ranking pages warn too.
                await session.GotoAsync(AppRoutes.Ranking);

                await Expect(page.GetByTestId("automation-paused-notice"))
                    .ToBeVisibleAsync();

                await session.GotoAsync(AppRoutes.Automation);

                await Ui
                    .Button(page, "Resume automation")
                    .ClickAsync();

                var dialog = page.GetByRole(AriaRole.Dialog);

                await Expect(dialog)
                    .ToContainTextAsync("Resume automation?");

                await dialog
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Resume",
                            Exact = true,
                        })
                    .ClickAsync();

                await Expect(dialog)
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("automation-paused-notice"))
                    .ToHaveCountAsync(0);

                await Expect(Ui.Button(page, "Pause all automation"))
                    .ToBeVisibleAsync();

                await session.GotoAsync(AppRoutes.Ranking);

                await Expect(page.GetByTestId("ranking-latest-run"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("automation-paused-notice"))
                    .ToHaveCountAsync(0);
            });

    private static async Task AssertDryRunDetailAsync(IPage page)
    {
        await Expect(Ui.Heading(page, "Automation run"))
            .ToBeVisibleAsync();

        await Expect(page.GetByTestId("dry-run-banner"))
            .ToHaveTextAsync("Dry run: nothing was deleted. Free space figures are projected.");

        await Expect(page.GetByTestId("automation-run-status"))
            .ToHaveTextAsync("Completed");

        await Expect(page.GetByTestId("automation-run-reason"))
            .ToContainTextAsync("Every planned item was checked.");

        await Expect(page.GetByTestId("automation-run-summary"))
            .ToContainTextAsync("Projected free at end");

        var items = page.GetByTestId("automation-run-items");
        var outcomes = items.GetByTestId("automation-item-outcome");

        await Expect(outcomes)
            .ToHaveCountAsync(4);

        await Expect(outcomes.Filter(new()
            {
                HasText = "Would delete",
            }))
            .ToHaveCountAsync(3);

        var refused = items
            .Locator("tr")
            .Filter(new()
            {
                HasText = RefusedTitle,
            });

        await Expect(refused.GetByTestId("automation-item-outcome"))
            .ToHaveTextAsync("Would refuse");

        await Expect(refused)
            .ToContainTextAsync("RecentlyAdded");

        // Only items the run would delete have a projected figure, and it is always labelled as projected.
        await Expect(Ui
                .CellsFor(items, "Projected free after")
                .Filter(new()
                {
                    HasText = "(projected)",
                }))
            .ToHaveCountAsync(3);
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

    [GeneratedRegex(@"/automation/runs/[0-9a-f-]{36}$")]
    private static partial Regex RunRoutePattern();

    /// <summary>Starts an Automation host and runs one browser session against it.</summary>
    private async Task RunWithHostAsync(
        Viewport viewport,
        string route,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(E2EScenario.Automation);
        await RunAsync(fixture.Browser, host.Host, viewport, route, session => body(session, host.Host), testName);
    }
}
