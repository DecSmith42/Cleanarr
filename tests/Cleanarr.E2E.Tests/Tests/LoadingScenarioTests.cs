using Cleanarr.E2E.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Coverage for the deliberately slow scenario. The fake integration clients are delayed so a loading
///     state is observable without any sleep in the test: an explicit refresh restarts the delayed work,
///     which must disable the control and show progress until the data arrives.
/// </summary>
[Collection(Collections.Loading)]
public sealed class LoadingScenarioTests(LoadingScenarioFixture fixture)
    : ScenarioTestBase<LoadingScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Status_DisablesRefreshAndShowsProgressWhileProbing(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Status,
            async session =>
            {
                var page = session.Page;
                var refresh = Ui.Button(page, "Refresh");

                // Wait for the initial (delayed) load to settle before starting a deterministic new one.
                await Expect(refresh)
                    .ToBeEnabledAsync();

                await refresh.ClickAsync();

                await Expect(refresh)
                    .ToBeDisabledAsync();

                await Expect(Ui.ProgressIndicator(page)
                        .First)
                    .ToBeVisibleAsync();

                await Expect(refresh)
                    .ToBeEnabledAsync();

                await Expect(page.GetByTestId("service-status-radarr"))
                    .ToContainTextAsync("Available");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Radarr_DisablesRefreshAndShowsProgressWhileLoading(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Radarr,
            async session =>
            {
                var page = session.Page;
                var refresh = Ui.Button(page, "Refresh");

                await Expect(refresh)
                    .ToBeEnabledAsync();

                await refresh.ClickAsync();

                await Expect(refresh)
                    .ToBeDisabledAsync();

                await Expect(Ui.ProgressIndicator(page)
                        .First)
                    .ToBeVisibleAsync();

                await Expect(refresh)
                    .ToBeEnabledAsync();

                var table = page.GetByTestId("radarr-movies-table");

                await Expect(Ui.CellsFor(table, "Title"))
                    .ToHaveCountAsync(3);

                await Expect(table)
                    .ToContainTextAsync("Tidewater Ledger");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_WarnsThatNoRunHasCompletedYet(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("ranking-latest-run"))
                    .ToContainTextAsync("No ranking run has completed yet.");

                await Expect(Ui.Button(page, "Run ranking now"))
                    .ToBeEnabledAsync();
            });
}
