using System.Globalization;
using System.Text.RegularExpressions;
using Cleanarr.Application.Storage;
using Cleanarr.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Interaction coverage for the fully populated scenario: navigation, the independent service-status
///     checks, the Radarr inventory table (including a calculated, Tautulli-derived column), and the
///     ranking page's run summary, storage recommendation, sorting, and per-row score explanation.
///     Every test here is read-only, so they safely share one seeded host.
/// </summary>
[Collection(Collections.Populated)]
public sealed partial class PopulatedScenarioTests(PopulatedScenarioFixture fixture)
    : ScenarioTestBase<PopulatedScenarioFixture>(fixture)
{
    /// <summary>
    ///     The scenario's highest scored cleanup candidate. Only two of the seven seeded movies are
    ///     eligible, unprotected, and fully measured, so this one is stable across runs.
    /// </summary>
    private const int ScoredCandidateTmdbId = 100_002;

    [Fact]
    public Task Theme_FollowsSystemColorPreference() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.Home,
            async session =>
            {
                var page = session.Page;
                var body = page.Locator("body");

                await Expect(body)
                    .ToHaveCSSAsync("background-color", "rgb(252, 248, 255)");

                await Expect(page.Locator(".cleanarr-appbar"))
                    .ToHaveCSSAsync("background-color", "rgb(79, 70, 229)");

                // Headings and body text use the bundled fonts, so a missing or unservable font file fails here.
                await Expect(Ui.Heading(page, AppRoutes.GetExpectedHeading(AppRoutes.Home)))
                    .ToHaveCSSAsync("font-family", new Regex("^\"?Plus Jakarta Sans"));

                var fontsLoaded = await page.EvaluateAsync<bool>(
                    """
                    async () => {
                        // load() requests the matching bundled faces and resolves with them; a missing
                        // @font-face resolves empty, and a file that fails to download rejects.
                        const loaded = async font => {
                            const faces = await document.fonts.load(font);
                            return faces.length > 0 && faces.every(face => face.status === 'loaded');
                        };
                        return await loaded('800 16px "Plus Jakarta Sans"') && await loaded('400 16px Inter');
                    }
                    """);

                Assert.True(fontsLoaded, "The bundled Plus Jakarta Sans and Inter fonts did not load.");

                await page.EmulateMediaAsync(new()
                {
                    ColorScheme = ColorScheme.Dark,
                });

                await Expect(body)
                    .ToHaveCSSAsync("background-color", "rgb(19, 18, 24)");

                await session.GotoAsync(AppRoutes.Home);

                await Expect(body)
                    .ToHaveCSSAsync("background-color", "rgb(19, 18, 24)");

                // The body colour above also comes from the static prefers-color-scheme fallback. The app bar
                // colour comes only from the MudBlazor dark palette, so it shows the reloaded circuit has
                // applied the system preference and is observing changes before the preference flips back.
                await Expect(page.Locator(".cleanarr-appbar"))
                    .ToHaveCSSAsync("background-color", "rgb(42, 37, 137)");

                await page.EmulateMediaAsync(new()
                {
                    ColorScheme = ColorScheme.Light,
                });

                await Expect(body)
                    .ToHaveCSSAsync("background-color", "rgb(252, 248, 255)");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Navigation_ReachesEveryRouteFromTheDrawer(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Home,
            async session =>
            {
                var page = session.Page;

                await Ui.NavigateAsync(page, "Service status", AppRoutes.Status, "Service status");
                await Ui.NavigateAsync(page, "Radarr", AppRoutes.Radarr, "Radarr movies");
                await Ui.NavigateAsync(page, "Movie ranking", AppRoutes.Ranking, "Movie ranking");
                await Ui.NavigateAsync(page, "TV ranking", AppRoutes.TvRanking, "TV ranking");
                await Ui.NavigateAsync(page, "Storage", AppRoutes.Storage, "Storage");
                await Ui.NavigateAsync(page, "Automation", AppRoutes.Automation, "Automation");
                await Ui.NavigateAsync(page, "Settings", AppRoutes.Settings, "Movie ranking settings");

                await Ui.NavigateAsync(page, "Deletion history", AppRoutes.DeletionHistory, "Deletion history");
                await Ui.NavigateAsync(page, "Overview", AppRoutes.Home, "Your media library, under control.");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Storage_InLegacyModeShowsEachLibraryAndNoCombinedFigure(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Storage,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("storage-not-configured"))
                    .ToHaveTextAsync(StorageOverviewText.NotConfigured);

                await Expect(page.GetByTestId("storage-legacy-movies"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("storage-legacy-tv"))
                    .ToBeVisibleAsync();

                // Legacy mode never combines the two previews and has no per-volume table.
                await Expect(page.GetByTestId("storage-volume-table"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("storage-combined"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("storage-page").GetByRole(AriaRole.Button))
                    .ToHaveTextAsync(["Refresh"]);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Navigation_ExposesAccessibleNamesAndKeyboardFocus(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Home,
            async session =>
            {
                var page = session.Page;

                await Expect(Ui.DrawerToggle(page))
                    .ToHaveAttributeAsync("aria-label", "Toggle navigation");

                await Ui.OpenNavigationAsync(page);

                foreach (var name in new[]
                         {
                             "Overview",
                             "Service status",
                             "Radarr",
                             "Movie ranking",
                             "TV ranking",
                             "Storage",
                             "Automation",
                             "Deletion history",
                             "Settings",
                         })
                    await Expect(Ui.NavigationLink(page, name))
                        .ToBeVisibleAsync();

                await Expect(Ui.NavigationMenu(page).GetByTestId("nav-section"))
                    .ToHaveTextAsync(["Libraries", "Cleanup", "System"]);

                // Each heading names its links' group for assistive technology.
                await Expect(Ui.NavigationMenu(page)
                        .GetByRole(AriaRole.Group, new() { Name = "Cleanup", Exact = true })
                        .GetByRole(AriaRole.Link))
                    .ToHaveTextAsync(["Movie ranking", "TV ranking", "Storage", "Automation", "Deletion history"]);

                var rankingLink = Ui.NavigationLink(page, "Movie ranking");
                await rankingLink.FocusAsync();

                await Expect(rankingLink)
                    .ToBeFocusedAsync();

                await page.Keyboard.PressAsync("Enter");

                await Expect(page)
                    .ToHaveURLAsync(new Regex("/ranking/movies/?$"));

                await Expect(Ui.Heading(page, "Movie ranking"))
                    .ToBeVisibleAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Status_ReportsEveryServiceAsAvailableAndRefreshes(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Status,
            async session =>
            {
                var page = session.Page;
                var refresh = Ui.Button(page, "Refresh");

                await Expect(refresh)
                    .ToBeEnabledAsync();

                foreach (var service in new[] { "radarr", "sonarr", "plex", "tautulli", "seerr" })
                    await Expect(page.GetByTestId($"service-status-{service}"))
                        .ToContainTextAsync("Available");

                await Expect(page.Locator("[data-testid^='service-status-']"))
                    .ToHaveCountAsync(5);

                await Expect(page.GetByTestId("service-status-seerr"))
                    .ToContainTextAsync("API key can view all requests");

                await refresh.ClickAsync();

                foreach (var service in new[] { "radarr", "sonarr", "plex", "tautulli", "seerr" })
                    await Expect(page.GetByTestId($"service-status-{service}"))
                        .ToContainTextAsync("Available");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Radarr_ListsSyntheticMovies(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Radarr,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("radarr-movies-table");

                await Expect(Ui.CellsFor(table, "Title"))
                    .ToHaveCountAsync(7);

                await Expect(table)
                    .ToContainTextAsync("Harbor Signal");

                await Expect(Ui.CellsFor(table, "Watched past year"))
                    .ToHaveCountAsync(7);
            });

    /// <summary>
    ///     Sorting is exercised at the desktop viewport only: below MudBlazor's <c>Sm</c> breakpoint the
    ///     table switches to its stacked layout, which hides the header row - and with it the only sort
    ///     control the page offers - so there is no mobile sort interaction to drive.
    /// </summary>
    [Fact]
    public Task Radarr_SortsSourceAndCalculatedColumns() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.Radarr,
            async session =>
            {
                var table = session.Page.GetByTestId("radarr-movies-table");

                await Expect(Ui.CellsFor(table, "Title"))
                    .ToHaveCountAsync(7);

                // Source column: sorted straight from the Radarr payload.
                await Ui.SortByAsync(table, "Title");

                var ascendingTitles = await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Title"));
                Assert.Equal("Glass Meridian", ascendingTitles[0]);
                Assert.Equal("Silent Foundry", ascendingTitles[^1]);

                await Ui.SortByAsync(table, "Title", SortOrder.Descending);

                var descendingTitles = await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Title"));
                Assert.Equal("Silent Foundry", descendingTitles[0]);
                Assert.Equal("Glass Meridian", descendingTitles[^1]);

                // Calculated column: derived in the page from Tautulli watch history, not from Radarr.
                await Ui.SortByAsync(table, "Watched past year");

                var ascendingCounts = await ReadIntegersAsync(Ui.CellsFor(table, "Watched past year"));
                Assert.Equal(ascendingCounts.OrderBy(count => count), ascendingCounts);

                await Ui.SortByAsync(table, "Watched past year", SortOrder.Descending);

                var descendingCounts = await ReadIntegersAsync(Ui.CellsFor(table, "Watched past year"));
                Assert.Equal(descendingCounts.OrderByDescending(count => count), descendingCounts);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ShowsCompletedRunRecommendationAndSnapshots(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                var latestRun = page.GetByTestId("ranking-latest-run");

                await Expect(latestRun)
                    .ToContainTextAsync("Completed");

                await Expect(latestRun)
                    .ToContainTextAsync("Policy version");

                // Storage measurement is deterministic in this scenario, so the recommendation panel must
                // render its measured state rather than the unavailable/stale warnings.
                var recommendation = page.GetByTestId("ranking-recommendation");

                await Expect(recommendation)
                    .ToContainTextAsync("Current free space");

                await Expect(recommendation)
                    .ToContainTextAsync("Free-space buffer target");

                await Expect(recommendation)
                    .ToContainTextAsync("Projected free space");

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(7);

                await Expect(table)
                    .ToContainTextAsync("Rankable");

                await Expect(table)
                    .ToContainTextAsync("Protected");
            });

    /// <summary>
    ///     Sorting is exercised at the desktop viewport only, for the reason documented on
    ///     <see cref="Radarr_SortsSourceAndCalculatedColumns" />. TMDb #100002 is the scenario's highest
    ///     scored candidate, so descending order must surface it first.
    /// </summary>
    [Fact]
    public Task Ranking_SortsByScore() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var table = session.Page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(7);

                // Ascending puts every unscored (ineligible/protected/incomplete) snapshot first.
                await Ui.SortByAsync(table, "Score");

                var ascendingScores = await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Score"));
                Assert.Equal("\u2014", ascendingScores[0]);

                // Descending puts the highest scored cleanup candidate first.
                await Ui.SortByAsync(table, "Score", SortOrder.Descending);

                var descendingScores = await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Score"));
                Assert.Matches(@"^\d+\.\d{3}$", descendingScores[0]);

                var topMovie = (await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Movie")))[0];

                Assert.Equal(ScoredCandidateTmdbId,
                    int.Parse(TmdbIdPattern()
                            .Match(topMovie)
                            .Groups[1].Value,
                        CultureInfo.InvariantCulture));
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ExplainsAScoredCandidateAndCollapsesAgain(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                var details = await Ui.ExpandRankingRowAsync(page, ScoredCandidateTmdbId);

                await Expect(details)
                    .ToContainTextAsync("Score breakdown");

                await Expect(details)
                    .ToContainTextAsync("Contribution");

                await Expect(details)
                    .ToContainTextAsync("Director for Silent Foundry");

                await Expect(details)
                    .ToContainTextAsync("Lead performer for Silent Foundry");

                await Expect(details.GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Protect movie",
                            Exact = true,
                        }))
                    .ToBeVisibleAsync();

                var toggle = Ui.RankingRowToggle(page, ScoredCandidateTmdbId);
                await toggle.ClickAsync();

                await Expect(toggle)
                    .ToHaveAttributeAsync("aria-expanded", "false");

                await Expect(Ui.RankingRowDetails(page, ScoredCandidateTmdbId))
                    .ToHaveCountAsync(0);
            });

    /// <summary>
    ///     The details show each movie's Seerr requests from the latest run: the synthetic requester by name, the
    ///     email-shaped requester by Seerr user ID only, and an explicit "No Seerr requests." for an unrequested movie.
    /// </summary>
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ShowsSeerrRequesterContext(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                var recent = await Ui.ExpandRankingRowAsync(page, 100_001);

                await Expect(recent.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync(new Regex(@"^Last requested \S+ by Synthetic Requester A; 1 request\.$"));

                var emailShaped = await Ui.ExpandRankingRowAsync(page, 100_002);

                await Expect(emailShaped.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync(new Regex(@"^Last requested \S+ by Seerr user #7003; 1 request\.$"));

                await Expect(emailShaped)
                    .Not
                    .ToContainTextAsync("@");

                var unrequested = await Ui.ExpandRankingRowAsync(page, 100_003);

                await Expect(unrequested.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync("No Seerr requests.");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ExplainsRadarrListProtection(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var details = await Ui.ExpandRankingRowAsync(session.Page, 100_001);

                await Expect(details)
                    .ToContainTextAsync("Present on one or more enabled Radarr import lists.");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RankingSettings_ShowsPersistedPolicyVersionAndProtectionRules(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("movie-policy-version"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByLabel("Protect movies on enabled Radarr import lists"))
                    .ToBeCheckedAsync();

                var rulesTable = page.GetByTestId("scoring-rules-table");

                await Expect(Ui.CellsFor(rulesTable, "Rule")
                        .First)
                    .ToBeVisibleAsync();

                var protectionTable = page.GetByTestId("protection-rules-table");

                await Expect(protectionTable)
                    .ToContainTextAsync("Manually protected synthetic title");

                await Expect(protectionTable)
                    .ToContainTextAsync("Manual");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Settings_TabsFollowTheUrl(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Settings,
            async session =>
            {
                var page = session.Page;

                await Expect(Ui.Heading(page, "Settings"))
                    .ToBeVisibleAsync();

                await Expect(Ui.Tab(page, "Movie ranking"))
                    .ToHaveAttributeAsync("aria-selected", "true");

                foreach (var (tab, route, heading) in new[]
                         {
                             ("TV ranking", AppRoutes.TvRankingSettings, "TV ranking settings"),
                             ("Movie automation", AppRoutes.AutomationMovieSettings, "Movie automation settings"),
                             ("TV automation", AppRoutes.AutomationTvSettings, "TV automation settings"),
                             ("Movie ranking", AppRoutes.RankingSettings, "Movie ranking settings"),
                         })
                {
                    await Ui.SelectTabAsync(page, tab);

                    await Expect(page)
                        .ToHaveURLAsync(new Regex($"{Regex.Escape(route)}$"));

                    await Expect(page)
                        .ToHaveTitleAsync(heading);

                    await Expect(Ui.Tab(page, tab))
                        .ToHaveAttributeAsync("aria-selected", "true");

                    await Expect(Ui.Heading(page, heading))
                        .ToBeVisibleAsync();
                }

                // Only the active tab is rendered, so each tab's test IDs stay unique on the page.
                await Expect(page.GetByTestId("protection-rules-table"))
                    .ToHaveCountAsync(1);

                // The browser's back button returns to the previous tab.
                await page.GoBackAsync();

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.AutomationTvSettings)}$"));

                await Expect(Ui.Heading(page, "TV automation settings"))
                    .ToBeVisibleAsync();

                // A reload keeps the tab.
                await page.ReloadAsync();
                await session.WaitForInteractiveAsync();

                await Expect(Ui.Tab(page, "TV automation"))
                    .ToHaveAttributeAsync("aria-selected", "true");
            });

    [Theory]
    [InlineData(AppRoutes.LegacyTvRankingSettings, "TV ranking", AppRoutes.TvRankingSettings)]
    [InlineData(AppRoutes.LegacyAutomationMovieSettings, "Movie automation", AppRoutes.AutomationMovieSettings)]
    public Task Settings_OldRouteLandsOnItsTab(string legacyRoute, string tab, string route) =>
        RunAsync(Viewport.Desktop,
            legacyRoute,
            async session =>
            {
                var page = session.Page;

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(route)}$"));

                await Expect(Ui.Tab(page, tab))
                    .ToHaveAttributeAsync("aria-selected", "true");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Settings_AskBeforeATabSwitchDropsUnsavedEdits(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;
                var grace = page.GetByLabel("Post-release grace period (days)");

                await Expect(page.GetByTestId("movie-policy-version"))
                    .ToBeVisibleAsync();

                var original = await grace.InputValueAsync();
                var edited = original == "45" ? "46" : "45";

                // Switching with nothing edited needs no confirmation.
                await Ui.SelectTabAsync(page, "TV ranking");
                await Expect(page).ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.TvRankingSettings)}$"));
                await Ui.SelectTabAsync(page, "Movie ranking");
                await Expect(page).ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.RankingSettings)}$"));

                await Ui.FillFieldAsync(grace, edited);

                await Ui.SelectTabAsync(page, "TV ranking");

                var dialog = page.GetByRole(AriaRole.Dialog);

                await Expect(dialog)
                    .ToContainTextAsync("Discard unsaved changes?");

                await dialog.GetByRole(AriaRole.Button, new() { Name = "Keep editing", Exact = true }).ClickAsync();

                await Expect(dialog)
                    .ToBeHiddenAsync();

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.RankingSettings)}$"));

                await Expect(Ui.Tab(page, "Movie ranking"))
                    .ToHaveAttributeAsync("aria-selected", "true");

                await Expect(grace)
                    .ToHaveValueAsync(edited);

                // A phone switches sections through a select, which must show the section that stayed open.
                if (viewport == Viewport.Mobile)
                    await Expect(page.GetByTestId("settings-section-select"))
                        .ToHaveValueAsync("Movie ranking");

                // A drawer link is stopped the same way.
                await Ui.OpenNavigationAsync(page);
                await Ui.NavigationLink(page, "Service status").ClickAsync();

                await Expect(dialog)
                    .ToContainTextAsync("Discard unsaved changes?");

                await dialog.GetByRole(AriaRole.Button, new() { Name = "Keep editing", Exact = true }).ClickAsync();

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.RankingSettings)}$"));

                await Ui.SelectTabAsync(page, "TV ranking");

                await dialog.GetByRole(AriaRole.Button, new() { Name = "Discard changes", Exact = true }).ClickAsync();

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.TvRankingSettings)}$"));

                await Expect(Ui.Heading(page, "TV ranking settings"))
                    .ToBeVisibleAsync();

                // Nothing was saved: the movie tab loads the stored policy again.
                await Ui.SelectTabAsync(page, "Movie ranking");

                await Expect(grace)
                    .ToHaveValueAsync(original);
            });

    [Fact]
    public Task Settings_BackAsksForAnEditStillInAFocusedField() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.TvRankingSettings,
            async session =>
            {
                var page = session.Page;
                var dialog = page.GetByRole(AriaRole.Dialog);

                await Ui.SelectTabAsync(page, "Movie ranking");

                await Expect(page.GetByTestId("movie-policy-version"))
                    .ToBeVisibleAsync();

                var grace = page.GetByLabel("Post-release grace period (days)");
                var edited = await grace.InputValueAsync() == "45" ? "46" : "45";

                // No Tab: the field keeps focus, so its value has not reached the model yet.
                await grace.ClickAsync();
                await grace.FillAsync(edited);
                await page.EvaluateAsync("() => history.back()");

                await Expect(dialog)
                    .ToContainTextAsync("Discard unsaved changes?");

                // A second Back replaces the pending navigation, and with it the first prompt.
                await page.EvaluateAsync("() => history.back()");

                await Expect(dialog)
                    .ToHaveCountAsync(1);

                await dialog.GetByRole(AriaRole.Button, new() { Name = "Keep editing", Exact = true }).ClickAsync();

                await Expect(dialog)
                    .ToHaveCountAsync(0);

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.RankingSettings)}$"));

                await Expect(grace)
                    .ToHaveValueAsync(edited);
            });

    /// <summary>Extracts the TMDb identifier from a ranking table's movie cell (e.g. "TMDb #100001").</summary>
    [GeneratedRegex(@"TMDb #(\d+)")]
    private static partial Regex TmdbIdPattern();

    private static async Task<IReadOnlyList<int>> ReadIntegersAsync(ILocator cells)
    {
        var texts = await Ui.ReadCellTextsAsync(cells);

        return
        [
            .. texts.Select(text =>
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                    ? value
                    : throw new InvalidOperationException($"Expected an integer cell value but found '{text}'.")),
        ];
    }

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RecycleBin_ConfiguredInRadarr_IsWarnedOnTheMovieRankingPage(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var warning = session.Page.GetByTestId("ranking-recycle-bin-warning");

                await Expect(warning)
                    .ToHaveTextAsync(RecycleBinText.Warning("Radarr", RecycleBinState.Configured)!);

                await Expect(warning)
                    .ToHaveAttributeAsync("data-state", "configured");

                // The warning sits in the storage recommendation card and changes nothing in it.
                await Expect(session.Page.GetByTestId("ranking-recommendation").GetByTestId("ranking-recycle-bin-warning"))
                    .ToHaveCountAsync(1);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RecycleBin_ConfiguredInSonarr_IsWarnedOnTheTvRankingPage(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var warning = session.Page.GetByTestId("tv-recycle-bin-warning");

                await Expect(warning)
                    .ToHaveTextAsync(RecycleBinText.Warning("Sonarr", RecycleBinState.Configured)!);

                await Expect(warning)
                    .ToHaveAttributeAsync("data-state", "configured");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RecycleBin_ConfiguredInBoth_IsWarnedOnTheStoragePage(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Storage,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("storage-recycle-bin-radarr"))
                    .ToHaveTextAsync(RecycleBinText.Warning("Radarr", RecycleBinState.Configured)!);

                await Expect(page.GetByTestId("storage-recycle-bin-sonarr"))
                    .ToHaveTextAsync(RecycleBinText.Warning("Sonarr", RecycleBinState.Configured)!);

                await Expect(page.GetByTestId("storage-legacy"))
                    .ToBeVisibleAsync();
            });
}
