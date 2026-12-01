using System.Text.RegularExpressions;
using Cleanarr.E2E.Tests.Infrastructure;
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
                await Ui.NavigateAsync(session.Page, "Movie ranking", AppRoutes.Ranking, "Movie ranking");

                await Ui.NavigateAsync(session.Page,
                    "Movie ranking settings",
                    AppRoutes.RankingSettings,
                    "Movie ranking settings");

                await Ui.NavigateAsync(session.Page, "TV ranking", AppRoutes.TvRanking, "TV ranking");

                await Ui.NavigateAsync(session.Page,
                    "TV ranking settings",
                    AppRoutes.TvRankingSettings,
                    "TV ranking settings");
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
                    .ToHaveCountAsync(7);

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
    public Task TvSettings_HasSixRulesAndExplicitImportListLimitation(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRankingSettings,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("tv-scoring-rules-table");

                await Expect(Ui.CellsFor(table, "Rule"))
                    .ToHaveCountAsync(6);

                await Expect(table)
                    .ToContainTextAsync("Episode plays");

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
                    .ToHaveCountAsync(7);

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
                             "Velvet Signal (2018)",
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
