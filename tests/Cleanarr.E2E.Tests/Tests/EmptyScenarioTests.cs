using Cleanarr.E2E.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Empty-library coverage: a healthy, correctly configured Cleanarr with nothing to clean must show
///     explicit empty states rather than blank panels or spinners that never resolve.
/// </summary>
[Collection(Collections.Empty)]
public sealed class EmptyScenarioTests(EmptyScenarioFixture fixture) : ScenarioTestBase<EmptyScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Status_ReportsSeerrAsNotConfiguredWithoutAffectingTheOtherChecks(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Status,
            async session =>
            {
                var page = session.Page;
                var refresh = Ui.Button(page, "Refresh");

                await Expect(refresh)
                    .ToBeEnabledAsync();

                var seerr = page.GetByTestId("service-status-seerr");

                await Expect(seerr)
                    .ToContainTextAsync("Not configured");

                await Expect(seerr)
                    .ToContainTextAsync("Seerr configuration section");

                foreach (var service in new[] { "radarr", "sonarr", "plex", "tautulli" })
                    await Expect(page.GetByTestId($"service-status-{service}"))
                        .ToContainTextAsync("Available");

                // A refresh keeps Seerr unconfigured rather than leaving it checking.
                await refresh.ClickAsync();

                await Expect(refresh)
                    .ToBeEnabledAsync();

                await Expect(seerr)
                    .ToContainTextAsync("Not configured");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Radarr_ShowsTheEmptyInventoryState(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Radarr,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("radarr-movies-table");

                await Expect(table)
                    .ToContainTextAsync("No movies were returned by Radarr.");

                await Expect(Ui.CellsFor(table, "Title"))
                    .ToHaveCountAsync(0);

                await Expect(Ui.Button(page, "Refresh"))
                    .ToBeEnabledAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ShowsACompletedRunWithNoSnapshots(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("ranking-latest-run"))
                    .ToContainTextAsync("Completed");

                // Seerr is not configured and the movie request rule is off, so no Seerr failure is recorded.
                await Expect(page.GetByTestId("ranking-latest-run"))
                    .Not
                    .ToContainTextAsync("Seerr");

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(table)
                    .ToContainTextAsync("No ranking snapshots are available yet.");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(0);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RankingSettings_ShowsTheEmptyProtectionRuleState(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("protection-rules-table"))
                    .ToContainTextAsync("No active protection rules.");

                await Expect(Ui.CellsFor(page.GetByTestId("scoring-rules-table"), "Rule")
                        .First)
                    .ToBeVisibleAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RecycleBin_NotConfiguredInEither_ShowsNoWarning(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("ranking-recommendation"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("ranking-recycle-bin-warning"))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.TvRanking);

                await Expect(page.GetByTestId("tv-preview-toggle"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-recycle-bin-warning"))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.Storage);

                await Expect(page.GetByTestId("storage-legacy"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("storage-recycle-bin-radarr"))
                    .ToHaveCountAsync(0);

                await Expect(page.GetByTestId("storage-recycle-bin-sonarr"))
                    .ToHaveCountAsync(0);
            });
}
