using Cleanarr.E2E.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Coverage for the protected/incomplete scenario: every snapshot the ranking page can classify as
///     rankable, protected, ineligible, or incomplete is present, and each one must explain itself when
///     expanded. Protection is a hard veto, so the reason a title is not a cleanup candidate has to be
///     visible in the UI rather than implied by an absent score.
/// </summary>
[Collection(Collections.ProtectedIncomplete)]
public sealed class ProtectedIncompleteScenarioTests(ProtectedIncompleteScenarioFixture fixture)
    : ScenarioTestBase<ProtectedIncompleteScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ShowsRankableProtectedAndIneligibleSnapshots(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(7);

                var statuses = await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Status"));
                Assert.Contains("Rankable", statuses);
                Assert.Contains("Protected", statuses);
                Assert.Contains("Ineligible", statuses);
            });

    /// <summary>
    ///     Sorting by status must group the snapshots by the page's own status ranking (rankable, then
    ///     protected, then ineligible, then incomplete) so a reviewer can scan the actionable rows first.
    ///     Desktop only: below MudBlazor's <c>Sm</c> breakpoint the table stacks and hides its header row,
    ///     which is the only sort control the page offers.
    /// </summary>
    [Fact]
    public Task Ranking_SortsSnapshotsByStatusRank() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var table = session.Page.GetByTestId("ranking-snapshot-table");

                await Ui.SortByAsync(table, "Status");

                var ranks = (await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Status")))
                    .Select(StatusRank)
                    .ToList();

                Assert.Equal(7, ranks.Count);
                Assert.Equal([.. ranks.Order()], ranks);
                Assert.Equal(0, ranks[0]);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ExplainsWhyAProtectedSnapshotIsNotACandidate(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                // TMDb #300002 is the scenario's post-release-grace candidate: eligible, but protected, and
                // therefore deliberately unscored.
                var details = await Ui.ExpandRankingRowAsync(page, 300_002);

                await Expect(details)
                    .ToContainTextAsync("Protection");

                await Expect(details)
                    .ToContainTextAsync(
                        "No score was calculated for this movie (ineligible, protected, or missing/stale required data).");

                var toggle = Ui.RankingRowToggle(page, 300_002);
                await toggle.ClickAsync();

                await Expect(toggle)
                    .ToHaveAttributeAsync("aria-expanded", "false");

                await Expect(Ui.RankingRowDetails(page, 300_002))
                    .ToHaveCountAsync(0);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Ranking_ExplainsAnIneligibleSnapshot(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                // TMDb #300003 has no file to reclaim, so it is ineligible and must say why.
                var details = await Ui.ExpandRankingRowAsync(session.Page, 300_003);

                await Expect(details)
                    .ToContainTextAsync("Eligibility");

                // Seerr is not configured and the movie request rule is off, so there is no requests block.
                await Expect(details.GetByTestId("seerr-request-details"))
                    .ToHaveCountAsync(0);
            });

    private static int StatusRank(string status) =>
        status switch
        {
            "Rankable" => 0,
            "Protected" => 1,
            "Ineligible" => 2,
            _ => 3,
        };
}
