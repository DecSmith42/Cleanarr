using System.Text.RegularExpressions;
using Cleanarr.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Read-only coverage of the automation pages against the Automation scenario: the overview before any run, the
///     settings pages, the run detail's not-found state, and the ranking pages' notices. Nothing here starts a run,
///     pauses automation or saves a policy, so the tests share one seeded host.
/// </summary>
[Collection(Collections.Automation)]
public sealed class AutomationScenarioTests(AutomationScenarioFixture fixture)
    : ScenarioTestBase<AutomationScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Overview_ShowsEachLibrarysPolicyBeforeAnyRun(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Automation,
            async session =>
            {
                var page = session.Page;
                var movies = page.GetByTestId("automation-library-movies");
                var tv = page.GetByTestId("automation-library-tv");

                await Expect(movies.GetByTestId("automation-mode"))
                    .ToHaveTextAsync("Dry run");

                await Expect(tv.GetByTestId("automation-mode"))
                    .ToHaveTextAsync("Off");

                await Expect(movies)
                    .ToContainTextAsync("Up to 5 items and 100.0 GB per run");

                await Expect(movies)
                    .ToContainTextAsync("250.0 GB");

                await Expect(movies)
                    .ToContainTextAsync("1 day between runs");

                await Expect(movies.GetByTestId("automation-last-run"))
                    .ToHaveTextAsync("None yet");

                // The seed saved the policy through the settings service, so it is approved against the current one.
                await Expect(movies.GetByTestId("automation-approval-warning"))
                    .ToHaveCountAsync(0);

                await Expect(tv.GetByTestId("automation-next-eligible"))
                    .ToHaveTextAsync("None: automation is off for this library.");

                await Expect(movies.GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Run dry-run now",
                        }))
                    .ToBeEnabledAsync();

                await Expect(page.GetByTestId("automation-paused-notice"))
                    .ToHaveCountAsync(0);

                await Expect(Ui.Button(page, "Pause all automation"))
                    .ToBeEnabledAsync();

                await Expect(page.GetByTestId("automation-run-history"))
                    .ToContainTextAsync("No automation runs have been recorded.");
            });

    [Fact]
    public Task MovieSettings_OfferExecuteDisabledByTheMasterSwitch() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.AutomationMovieSettings,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("automation-policy-version"))
                    .ToContainTextAsync("Current version: v");

                await Expect(page.GetByTestId("automation-ranking-buffer"))
                    .ToContainTextAsync("free-space buffer of 300.0 GB");

                await Expect(page.GetByTestId("automation-approval-help"))
                    .ToContainTextAsync("Saving approves this policy against the current movie ranking policy");

                await Expect(page.GetByLabel("Free-space target (GB)"))
                    .ToHaveValueAsync("250");

                await page
                    .GetByTestId("automation-mode-select")
                    .ClickAsync();

                var options = page.GetByRole(AriaRole.Option);

                await Expect(options)
                    .ToHaveTextAsync(["Off", "Dry run", "Execute"]);

                // The scenario's host has the master switch off, so Execute is offered disabled, with the reason.
                await Expect(options.Filter(new()
                    {
                        HasText = "Execute",
                    }))
                    .ToHaveClassAsync(new Regex("(^| )mud-list-item-disabled( |$)"));

                await page.Keyboard.PressAsync("Escape");

                await Expect(page.GetByTestId("automation-execute-blocked"))
                    .ToHaveTextAsync("Execute is unavailable: Execution is disabled by Automation:AllowExecution.");

                await Expect(page.GetByTestId("automation-acknowledged-dry-run"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("automation-policy-history"))
                    .ToContainTextAsync("Dry run");
            });

    [Fact]
    public Task TvSettings_ShowTheTvLibrary() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.AutomationTvSettings,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("automation-ranking-buffer"))
                    .ToContainTextAsync("The TV ranking policy is v");

                await Expect(page.GetByTestId("automation-policy-version"))
                    .ToContainTextAsync("Current version: v");

                await Expect(page.GetByTestId("automation-execute-blocked"))
                    .ToHaveTextAsync("Execute is unavailable: Execution is disabled by Automation:AllowExecution.");
            });

    [Fact]
    public Task Settings_SwitchLibraryWhenSwitchingBetweenTheTwoTabs() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.AutomationMovieSettings,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("automation-policy-history"))
                    .ToContainTextAsync("Dry run");

                // Each library has its own tab and panel, so the switch must show the other library's policy.
                await Ui.SelectTabAsync(page, "TV automation");

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.AutomationTvSettings)}$"));

                await Expect(Ui.Heading(page, "TV automation settings"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("automation-ranking-buffer"))
                    .ToContainTextAsync("The TV ranking policy is v");

                await Expect(page.GetByLabel("Free-space target (GB)"))
                    .ToHaveValueAsync(string.Empty);

                await Ui.SelectTabAsync(page, "Movie automation");

                await Expect(Ui.Heading(page, "Movie automation settings"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByLabel("Free-space target (GB)"))
                    .ToHaveValueAsync("250");
            });

    [Theory]
    [InlineData(AppRoutes.Automation)]
    [InlineData(AppRoutes.AutomationMovieSettings)]
    [InlineData(AppRoutes.AutomationTvSettings)]
    [InlineData(AppRoutes.LegacyAutomationMovieSettings)]
    [InlineData(AppRoutes.LegacyAutomationTvSettings)]
    [InlineData(AppRoutes.AutomationUnknownRun)]
    public Task AnonymousAutomationRoute_RedirectsToLoginWithReturnUrl(string route) =>
        RunAnonymousAsync(Fixture.Browser,
            Fixture.Host,
            Viewport.Desktop,
            route,
            async session =>
            {
                var page = session.Page;
                var url = new Uri(page.Url);

                Assert.Equal("/login", url.AbsolutePath);
                Assert.StartsWith("?returnUrl=", url.Query, StringComparison.Ordinal);
                Assert.Equal(route, Uri.UnescapeDataString(url.Query["?returnUrl=".Length..]));

                await Expect(page.GetByTestId("login-username"))
                    .ToBeVisibleAsync();
            });

    [Fact]
    public Task RunDetail_UnknownRunSaysSo() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.AutomationUnknownRun,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("automation-run-not-found"))
                    .ToContainTextAsync("No automation run with this ID was found.");

                await Expect(page.GetByTestId("dry-run-banner"))
                    .ToHaveCountAsync(0);
            });

    [Fact]
    public Task MovieRanking_ShowsNoAutomationNoticeBeforeAnyDryRun() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("ranking-latest-run"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("automation-last-dry-run"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("automation-paused-notice"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("automation-running-notice"))
                    .ToHaveCountAsync(0);

                // The movie policy is a dry run, so there is no Execute notice.
                await Expect(page.GetByTestId("automation-execute-notice"))
                    .ToHaveCountAsync(0);
            });
}
