using System.Text.RegularExpressions;
using Cleanarr.Application.Storage;
using Cleanarr.E2E.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Coverage for independently failing integrations. Cleanarr must surface a service-specific failure
///     without corrupting a combined result: the status page has to report each probe on its own, the
///     Radarr page has to keep listing the inventory it did load while reporting the Tautulli failure, and
///     the ranking page has to show the completed run's per-source failures instead of an empty screen.
/// </summary>
[Collection(Collections.IntegrationErrors)]
public sealed class IntegrationErrorsScenarioTests(IntegrationErrorsScenarioFixture fixture)
    : ScenarioTestBase<IntegrationErrorsScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Status_ReportsEveryProbeAsUnavailableIndependently(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Status,
            async session =>
            {
                var page = session.Page;

                foreach (var service in new[] { "radarr", "sonarr", "plex", "tautulli", "seerr" })
                {
                    var card = page.GetByTestId($"service-status-{service}");

                    await Expect(card)
                        .ToContainTextAsync("Unavailable");

                    await Expect(card)
                        .ToContainTextAsync("Synthetic E2E failure");
                }

                // The failures are rendered by the page, not thrown out of it: the refresh control stays
                // usable so an operator can retry after fixing the service.
                await Expect(Ui.Button(page, "Refresh"))
                    .ToBeEnabledAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Radarr_KeepsTheInventoryWhileReportingTheTautulliFailure(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Radarr,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("radarr-movies-table");

                await Expect(Ui.CellsFor(table, "Title"))
                    .ToHaveCountAsync(3);

                await Expect(table)
                    .ToContainTextAsync("Threadbare Compass");

                // The page reports the failing source explicitly rather than silently showing stale data.
                await Expect(page.GetByText(new Regex("Tautulli:"))
                        .First)
                    .ToBeVisibleAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ShowsIndependentSourceFailuresOnACompletedRun(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                var latestRun = page.GetByTestId("ranking-latest-run");

                await Expect(latestRun)
                    .ToContainTextAsync("Completed");

                await Expect(latestRun)
                    .ToContainTextAsync("Independent source failures");

                // A storage volume that cannot be measured is one more recorded failure: the run still
                // completes and the recommendation is withheld with a reason instead of breaking the page. The
                // recorded text is fixed, never the exception message, which can contain the configured path.
                await Expect(latestRun)
                    .ToContainTextAsync("Storage: The configured storage volume could not be measured.");

                await Expect(latestRun)
                    .Not
                    .ToContainTextAsync("Storage: Synthetic E2E failure");

                await Expect(page.GetByTestId("ranking-recommendation"))
                    .ToContainTextAsync("The storage volume could not be measured");

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(3);

                // Missing watch data must never read as a favourable cleanup signal: every snapshot is
                // protected rather than scored.
                var statuses = await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Status"));
                Assert.All(statuses, status => Assert.Equal("Protected", status));
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ListsTheMoviesASeerrFailureAffected(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                // The request rule is off, so the failure is informational and protects nothing on its own.
                var seerr = page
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

                foreach (var movie in new[] { "Salt Line Echo (2019)", "Threadbare Compass (2020)", "Vellum District (2021)" })
                    await Expect(seerr)
                        .ToContainTextAsync(movie);

                var details = await Ui.ExpandRankingRowAsync(page, 500_001);

                await Expect(details.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync("Request history unavailable for this ranking.");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RecycleBin_UnreadableSettings_AreReportedAsUnknownOnTheRankingPages(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var movieWarning = page.GetByTestId("ranking-recycle-bin-warning");

                // A failed read is never shown as "no recycle bin".
                await Expect(movieWarning)
                    .ToHaveTextAsync(RecycleBinText.Warning("Radarr", RecycleBinState.Unknown)!);

                await Expect(movieWarning)
                    .ToHaveAttributeAsync("data-state", "unknown");

                await session.GotoAsync(AppRoutes.TvRanking);

                var tvWarning = page.GetByTestId("tv-recycle-bin-warning");

                await Expect(tvWarning)
                    .ToHaveTextAsync(RecycleBinText.Warning("Sonarr", RecycleBinState.Unknown)!);

                await Expect(tvWarning)
                    .ToHaveAttributeAsync("data-state", "unknown");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RecycleBin_UnreadableSettings_AreReportedAsUnknownOnTheStoragePage(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Storage,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("storage-recycle-bin-radarr"))
                    .ToHaveTextAsync(RecycleBinText.Warning("Radarr", RecycleBinState.Unknown)!);

                await Expect(page.GetByTestId("storage-recycle-bin-sonarr"))
                    .ToHaveTextAsync(RecycleBinText.Warning("Sonarr", RecycleBinState.Unknown)!);
            });
}
