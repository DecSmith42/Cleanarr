using System.Globalization;
using System.Text.RegularExpressions;
using Cleanarr.Application.Television;
using Cleanarr.E2E.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

[Collection(Collections.Populated)]
public sealed class TvPopulatedScenarioTests(PopulatedScenarioFixture fixture)
    : ScenarioTestBase<PopulatedScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RankingLinks_UseCanonicalMovieAndTvRoutes(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Home,
            async session =>
            {
                var page = session.Page;

                await Ui.NavigateAsync(page, "Movie ranking", AppRoutes.Ranking, "Movie ranking");
                await page.GetByRole(AriaRole.Link, new() { Name = "Movie settings", Exact = true }).ClickAsync();

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.RankingSettings)}$"));

                await Expect(Ui.Heading(page, "Movie ranking settings"))
                    .ToBeVisibleAsync();

                await Ui.NavigateAsync(page, "TV ranking", AppRoutes.TvRanking, "TV ranking");
                await page.GetByRole(AriaRole.Link, new() { Name = "TV settings", Exact = true }).ClickAsync();

                await Expect(page)
                    .ToHaveURLAsync(new Regex($"{Regex.Escape(AppRoutes.TvRankingSettings)}$"));

                await Expect(Ui.Heading(page, "TV ranking settings"))
                    .ToBeVisibleAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task WholeSeriesRanking_ShowsOneCandidatePerSeriesAndExplicitDeleteControls(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("tv-ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Series"))
                    .ToHaveCountAsync(9);

                await Expect(table)
                    .ToContainTextAsync("Cobalt Observatory");

                await Expect(table)
                    .ToContainTextAsync("Moss Archive");

                await Expect(table)
                    .ToContainTextAsync("Silver Estuary");

                await Expect(page.GetByTestId("delete-ranking-series")
                        .First)
                    .ToBeVisibleAsync();

                await Expect(Ui.Button(page, "Delete recommendations"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByText("preview",
                            new()
                            {
                                Exact = false,
                            })
                        .First)
                    .ToBeVisibleAsync();

                await page
                    .Locator("[aria-controls=\"tv-series-details-100001\"]")
                    .ClickAsync();

                var details = page.Locator("#tv-series-details-100001");

                await Expect(details)
                    .ToContainTextAsync("3 stored files covering 4 episodes");

                await Expect(details)
                    .ToContainTextAsync("Creator for Cobalt Observatory");

                await Expect(details)
                    .ToContainTextAsync("TV score breakdown");

                await Expect(details)
                    .ToContainTextAsync("Whole-series storage impact");

                await Expect(details.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync(new Regex(@"^Last requested \S+ by Synthetic Requester B; 1 request\.$"));

                var baseline = table
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = page.Locator("[aria-controls=\"tv-series-details-100001\"]"),
                    });

                await Expect(Ui.CellsFor(baseline, "Episode plays"))
                    .ToHaveTextAsync("4");

                await Expect(Ui.CellsFor(baseline, "Distinct viewers"))
                    .ToHaveTextAsync("2");

                if (viewport == Viewport.Mobile)
                {
                    var dimensions = await table
                        .Locator(".mud-table-container")
                        .First
                        .EvaluateAsync<double[]>("element => [element.scrollWidth, element.clientWidth]");

                    Assert.True(dimensions[0] <= dimensions[1] + 1,
                        $"Outer TV ranking table overflows: scrollWidth={dimensions[0]}, clientWidth={dimensions[1]}.");

                    var bounds = await table
                        .Locator("td[data-label]")
                        .EvaluateAllAsync<double[][]>("""
                                                      cells => cells.map(cell => {
                                                          const box = cell.getBoundingClientRect();
                                                          const range = document.createRange();
                                                          range.selectNodeContents(cell);
                                                          const content = range.getBoundingClientRect();
                                                          return [box.left, box.right, content.left, content.right, window.innerWidth];
                                                      })
                                                      """);

                    Assert.NotEmpty(bounds);

                    Assert.All(bounds,
                        box =>
                        {
                            Assert.True(box[0] >= -1 && box[1] <= box[4] + 1,
                                $"TV value cell is outside viewport: left={box[0]}, right={box[1]}, viewport={box[4]}.");

                            Assert.True(box[2] >= -1 && box[3] <= box[4] + 1,
                                $"TV cell content is outside viewport: left={box[2]}, right={box[3]}, viewport={box[4]}.");
                        });
                }
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task TvSettings_HasSevenRulesAndExplicitImportListLimitation(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRankingSettings,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("tv-scoring-rules-table");

                // Six whole-series rules plus the requester rule (design 09), which is off by default.
                await Expect(Ui.CellsFor(table, "Rule"))
                    .ToHaveCountAsync(7);

                await Expect(table)
                    .ToContainTextAsync("Episode plays");

                await Expect(page.GetByLabel("Enable Requester has not watched"))
                    .Not
                    .ToBeCheckedAsync();

                await Expect(table)
                    .Not
                    .ToContainTextAsync("Critic");

                await Expect(page.GetByTestId("protect-continuing-series"))
                    .ToBeCheckedAsync();

                await Expect(page
                        .GetByText(new Regex("import.list.*not (implemented|supported)", RegexOptions.IgnoreCase))
                        .First)
                    .ToBeVisibleAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SeasonTable_ShowsProtectedSpecialsAndOffersSeasonDeletionOnlyInTheSeasonDetails(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByText("season deletion is not available",
                            new()
                            {
                                Exact = false,
                            }))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByText("Deleting a season is a separate action from its row",
                            new()
                            {
                                Exact = false,
                            })
                        .First)
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-season-diagnostics"))
                    .ToContainTextAsync("Season diagnostics:");

                var details = await ExpandSeriesAsync(page, 100_001);
                var seasons = details.GetByTestId("tv-season-table");

                await Expect(seasons)
                    .ToBeVisibleAsync();

                await Expect(details)
                    .ToContainTextAsync("Deleting a season removes only the files it owns.");

                await Expect(details.GetByTestId("tv-season-numbering"))
                    .ToHaveCountAsync(0);

                var rows = seasons.GetByTestId("tv-season-row");

                await Expect(rows)
                    .ToHaveCountAsync(3);

                var specials = seasons.Locator("[data-testid=\"tv-season-row\"][data-season=\"0\"]");

                await Expect(specials)
                    .ToContainTextAsync("Specials (season 0)");

                await Expect(specials.GetByTestId("tv-season-status"))
                    .ToHaveTextAsync("Protected");

                await Expect(seasons.Locator("[data-testid=\"tv-season-row\"][data-season=\"1\"]"))
                    .ToContainTextAsync("Season 1");

                // Collapsed rows have only expand toggles; the actions sit in a season's own details.
                await Expect(seasons.GetByRole(AriaRole.Button))
                    .ToHaveCountAsync(3);

                await Expect(seasons.GetByTestId("delete-ranking-season"))
                    .ToHaveCountAsync(0);

                await specials
                    .GetByTestId("tv-season-row-toggle")
                    .ClickAsync();

                var specialsDetails = seasons.GetByTestId("tv-season-row-details");

                await Expect(specialsDetails)
                    .ToHaveCountAsync(1);

                // A protected season still offers the attempt, which the service revalidates and refuses; nothing
                // previews a season from the table.
                await Expect(specialsDetails.GetByTestId("delete-ranking-season"))
                    .ToHaveTextAsync("Delete");

                await Expect(specialsDetails.GetByRole(AriaRole.Button,
                        new()
                        {
                            NameRegex = new Regex("preview", RegexOptions.IgnoreCase),
                        }))
                    .ToHaveCountAsync(0);

                await Expect(specialsDetails.GetByTestId("tv-season-finding")
                        .Filter(new()
                        {
                            HasText = "season-specials-protected",
                        }))
                    .ToHaveCountAsync(1);

                if (viewport == Viewport.Mobile)
                {
                    var dimensions = await page
                        .GetByTestId("tv-ranking-snapshot-table")
                        .Locator(".mud-table-container")
                        .First
                        .EvaluateAsync<double[]>("element => [element.scrollWidth, element.clientWidth]");

                    Assert.True(dimensions[0] <= dimensions[1] + 1,
                        $"TV ranking table overflows with seasons open: scrollWidth={dimensions[0]}, " +
                        $"clientWidth={dimensions[1]}.");

                    // The season table may be wider than a phone, but then it scrolls in its own container.
                    var season = await seasons.EvaluateAsync<string[]>("""
                                                                      element => {
                                                                          const container = element.matches('.mud-table-container')
                                                                              ? element
                                                                              : element.querySelector('.mud-table-container') ??
                                                                                element.closest('.mud-table-container');
                                                                          return [String(container.scrollWidth), String(container.clientWidth),
                                                                              getComputedStyle(container).overflowX];
                                                                      }
                                                                      """);

                    Assert.True(double.Parse(season[0], CultureInfo.InvariantCulture) <=
                                double.Parse(season[1], CultureInfo.InvariantCulture) + 1 ||
                                season[2] is "auto" or "scroll",
                        $"Season table is clipped: scrollWidth={season[0]}, clientWidth={season[1]}, " +
                        $"overflow-x={season[2]}.");
                }
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SeasonTable_ExplainsNumberingMismatchAndCrossSeasonFiles(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;
                var mismatch = await ExpandSeriesAsync(page, 100_009);

                await Expect(mismatch.GetByTestId("tv-season-numbering"))
                    .ToHaveTextAsync("Plex and Sonarr season numbering could not be matched; season watch activity " +
                                     "is unavailable for this series.");

                var mismatchSeason = mismatch.Locator("[data-testid=\"tv-season-row\"][data-season=\"1\"]");

                await Expect(mismatchSeason.GetByTestId("tv-season-status"))
                    .ToHaveTextAsync("Protected");

                await Expect(mismatchSeason)
                    .ToContainTextAsync("Unknown");

                var crossSeason = await ExpandSeriesAsync(page, 100_008);
                var shared = crossSeason.Locator("[data-testid=\"tv-season-row\"][data-season=\"2\"]");

                await shared
                    .GetByTestId("tv-season-row-toggle")
                    .ClickAsync();

                await Expect(crossSeason
                        .GetByTestId("tv-season-row-details")
                        .GetByTestId("tv-season-finding")
                        .Filter(new()
                        {
                            HasText = "season-file-spans-seasons",
                        }))
                    .ToHaveCountAsync(1);

                // Only the episode in the file season 2 owns counts as covered; the shared-file episode does not.
                await Expect(crossSeason.GetByTestId("tv-season-row-details"))
                    .ToContainTextAsync("1 season-owned files covering 1 of 2 episodes; 2 have a file, shared " +
                                        "files included.");

                await Expect(crossSeason.GetByTestId("tv-season-numbering"))
                    .ToHaveCountAsync(0);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task TvSettings_ShowsSeasonCandidatesSection(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRankingSettings,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByText("Season candidates",
                            new()
                            {
                                Exact = true,
                            }))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-season-candidates-switch"))
                    .ToBeCheckedAsync();

                await Expect(page.GetByTestId("tv-season-specials-switch"))
                    .ToBeCheckedAsync();

                await Expect(page.GetByTestId("tv-season-specials-warning"))
                    .ToHaveCountAsync(0);

                var rules = page.GetByTestId("tv-season-rules-table");

                await Expect(Ui.CellsFor(rules, "Season rule"))
                    .ToHaveCountAsync(6);

                await Expect(rules)
                    .ToContainTextAsync("Series audience rating");

                // Unsaved: the warning follows the switch, and the shared policy is not changed.
                await page
                    .GetByTestId("tv-season-specials-switch")
                    .UncheckAsync();

                await Expect(page.GetByTestId("tv-season-specials-warning"))
                    .ToBeVisibleAsync();

                // Active-series season candidates (design 06 D14) are off by default; the note follows the switch.
                await Expect(page.GetByTestId("tv-season-active-series-switch"))
                    .Not.ToBeCheckedAsync();

                await Expect(page.GetByTestId("tv-season-active-series-note"))
                    .ToHaveCountAsync(0);

                await page
                    .GetByTestId("tv-season-active-series-switch")
                    .CheckAsync();

                await Expect(page.GetByTestId("tv-season-active-series-note"))
                    .ToBeVisibleAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SeasonPreviewToggle_ShowsSeasonRanksAsAnAlternativeWithItsOwnBulkDelete(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                TvSeasonRankingItem first;

                await using (var scope = Fixture.Host.Services.CreateAsyncScope())
                {
                    var overview = await scope
                        .ServiceProvider
                        .GetRequiredService<ITvRankingQueryService>()
                        .GetOverviewAsync();

                    Assert.True(overview.SeasonRecommendations.IsAvailable, overview.SeasonRecommendations.UnavailableReason);
                    first = Assert.IsType<TvSeasonRankingItem>(overview.SeasonRecommendations.Items.FirstOrDefault());
                }

                // Whole series is the default preview, and the only one with a delete action.
                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToContainTextAsync("This is an alternative to the other preview, not additional savings.");

                await Expect(Ui.Button(page, "Delete recommendations"))
                    .ToBeVisibleAsync();

                await page
                    .GetByTestId("tv-preview-toggle-seasons")
                    .ClickAsync();

                var seasonPreview = page.GetByTestId("tv-season-recommendation");

                await Expect(seasonPreview)
                    .ToBeVisibleAsync();

                await Expect(seasonPreview)
                    .ToContainTextAsync("This is an alternative to the other preview, not additional savings.");

                await Expect(page.GetByTestId("tv-season-recommendation-count"))
                    .ToContainTextAsync("selected season(s)");

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToHaveCountAsync(0);

                await Expect(Ui.Button(page, "Delete recommendations"))
                    .ToHaveCountAsync(0);

                await Expect(Ui.Button(page, "Delete season recommendations"))
                    .ToBeVisibleAsync();

                await Expect(Ui
                        .CellsFor(page.GetByTestId("tv-ranking-snapshot-table"), "Recommended")
                        .First)
                    .ToHaveTextAsync("-");

                var details = await ExpandSeriesAsync(page, first.SonarrId);

                await Expect(details
                        .Locator($"[data-testid=\"tv-season-row\"][data-season=\"{first.SeasonNumber}\"]")
                        .GetByTestId("tv-season-rank"))
                    .ToHaveTextAsync("#1");

                await page
                    .GetByTestId("tv-preview-toggle-series")
                    .ClickAsync();

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToBeVisibleAsync();

                await Expect(details.GetByTestId("tv-season-rank"))
                    .ToHaveCountAsync(0);
            });

    private static async Task<ILocator> ExpandSeriesAsync(IPage page, int sonarrId)
    {
        await page
            .Locator($"[aria-controls=\"tv-series-details-{sonarrId}\"]")
            .ClickAsync();

        var details = page.Locator($"#tv-series-details-{sonarrId}");

        await Expect(details)
            .ToBeVisibleAsync();

        return details;
    }
}

[Collection(Collections.Empty)]
public sealed class TvEmptyScenarioTests(EmptyScenarioFixture fixture) : ScenarioTestBase<EmptyScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task EmptyTvLibrary_ShowsCompletedRunAndNoCandidates(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                await Expect(session.Page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("Completed");

                await Expect(Ui.CellsFor(session.Page.GetByTestId("tv-ranking-snapshot-table"), "Series"))
                    .ToHaveCountAsync(0);

                await Expect(session.Page.GetByTestId("tv-ranking-snapshot-table"))
                    .ToContainTextAsync("No");

                // Seerr is not configured and the TV request rule is off, so no Seerr failure is recorded.
                await Expect(session.Page.GetByTestId("tv-ranking-latest-run"))
                    .Not
                    .ToContainTextAsync("Seerr");
            });
}

[Collection(Collections.ProtectedIncomplete)]
public sealed class TvProtectedIncompleteScenarioTests(ProtectedIncompleteScenarioFixture fixture)
    : ScenarioTestBase<ProtectedIncompleteScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task MissingTvStorage_WithholdsPreviewButKeepsRankedSeries(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("tv-ranking-snapshot-table"))
                    .ToContainTextAsync("Cobalt Observatory");

                await Expect(page
                        .GetByText(new Regex("storage.*(unavailable|not configured|missing|not been measured)",
                            RegexOptions.IgnoreCase))
                        .First)
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-ranking-snapshot-table"))
                    .ToContainTextAsync("Opal Chronicle");

                var incomplete = page
                    .GetByTestId("tv-ranking-snapshot-table")
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = page.Locator("[aria-controls=\"tv-series-details-100006\"]"),
                    });

                await Expect(Ui.CellsFor(incomplete, "Reclaimable"))
                    .ToHaveTextAsync("Unknown");

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .Not
                    .ToContainTextAsync("selected candidate(s)");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SeasonTable_ExplainsUnavailableInventoryWhenSeasonsAreOn(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                // Season ranking is on in this scenario, but the series' Sonarr inventory is inconsistent, so it has
                // no season rows; the page must not tell the admin to turn season ranking on.
                await page
                    .Locator("[aria-controls=\"tv-series-details-100006\"]")
                    .ClickAsync();

                var details = page.Locator("#tv-series-details-100006");

                await Expect(details.GetByTestId("tv-season-none"))
                    .ToContainTextAsync("Sonarr episode inventory was unavailable or empty");

                await Expect(details.GetByTestId("tv-season-none"))
                    .Not
                    .ToContainTextAsync("Turn on season candidates");
            });
}

[Collection(Collections.IntegrationErrors)]
public sealed class TvIntegrationErrorsScenarioTests(IntegrationErrorsScenarioFixture fixture)
    : ScenarioTestBase<IntegrationErrorsScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task FailedTvEnrichment_RemainsVisibleWithoutRecommendations(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                await Expect(Ui.CellsFor(page.GetByTestId("tv-ranking-snapshot-table"), "Series"))
                    .ToHaveCountAsync(9);

                await Expect(page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("Tautulli");

                await Expect(page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("TMDb");

                await page
                    .GetByText("TMDb: TV metadata or stable identity verification failed for a series.")
                    .ClickAsync();

                await Expect(page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("Cobalt Observatory");

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .Not
                    .ToContainTextAsync("selected candidate(s)");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SeerrFailure_ListsEveryAffectedSeries(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                var seerr = page
                    .GetByTestId("tv-ranking-latest-run")
                    .GetByTestId("ranking-run-warning")
                    .Filter(new()
                    {
                        HasText = "Seerr: Synthetic E2E failure: Seerr request history unavailable.",
                    });

                await Expect(seerr)
                    .ToHaveCountAsync(1);

                await seerr
                    .GetByText("Seerr: Synthetic E2E failure")
                    .ClickAsync();

                // Request history was unavailable for the whole run, so every series is listed under the failure.
                foreach (var series in new[]
                         {
                             "Cobalt Observatory (2018)", "Ember Almanac (2018)", "Moss Archive (2018)",
                             "Opal Chronicle (2018)", "Saffron Station (2018)", "Silver Estuary (2018)",
                             "Velvet Signal (2018)", "Amber Lattice (2018)", "Indigo Harbor (2018)",
                         })
                    await Expect(seerr)
                        .ToContainTextAsync(series);

                await page
                    .Locator("[aria-controls=\"tv-series-details-100001\"]")
                    .ClickAsync();

                await Expect(page
                        .Locator("#tv-series-details-100001")
                        .GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync("Request history unavailable for this ranking.");
            });
}

[Collection(Collections.Loading)]
public sealed class TvLoadingScenarioTests(LoadingScenarioFixture fixture)
    : ScenarioTestBase<LoadingScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task TvBeforeFirstRun_HasExplicitEmptyState(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                await Expect(session.Page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("No");

                await Expect(Ui.Button(session.Page, "Run ranking now"))
                    .ToBeEnabledAsync();
            });
}
