using System.Globalization;
using Cleanarr.Application.Storage;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost.Scenarios;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Read-only coverage of the ranking pages in volume mode (design 07 PR 5): per-volume cards and their statuses, the
///     unallocated lists, the Volume column and per-group ranks, the run volume tables, the withheld season preview, and
///     storage run warnings that list no items. Nothing here deletes, so the tests share one seeded host; deleting and
///     refusal tests are in <see cref="MultiVolumeIsolatedTests" />.
/// </summary>
[Collection(Collections.MultiVolume)]
public sealed class MultiVolumeScenarioTests(MultiVolumeScenarioFixture fixture)
    : ScenarioTestBase<MultiVolumeScenarioFixture>(fixture)
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Movies_ShowOneCardPerVolumeGroupWithItsStatus(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var recommendation = page.GetByTestId("ranking-recommendation");

                await Expect(recommendation)
                    .ToContainTextAsync("Storage recommendations by volume");

                var diskA = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskA}");
                var diskB = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskB}");
                var diskCd = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskCAndDGroup}");

                await Expect(diskA)
                    .ToContainTextAsync("100.0 GB");

                await Expect(diskA)
                    .ToContainTextAsync("500.0 GB");

                await Expect(diskA)
                    .ToContainTextAsync("3 selected candidate(s) on this volume group.");

                await Expect(diskA.GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Delete recommendations",
                        }))
                    .ToBeEnabledAsync();

                await Expect(diskB.GetByTestId("ranking-volume-withheld"))
                    .ToHaveTextAsync("The volume could not be measured, so its recommendations are withheld.");

                await Expect(diskB.GetByRole(AriaRole.Button))
                    .ToHaveCountAsync(0);

                await Expect(diskCd)
                    .ToContainTextAsync("One filesystem: disk_c, disk_d");

                await Expect(diskCd)
                    .ToContainTextAsync("3 selected candidate(s) on this volume group.");

                // The run summary lists every configured volume, with the group each formed.
                var runVolumes = page.GetByTestId("ranking-run-volumes");

                await Expect(Ui.CellsFor(runVolumes, "Volume"))
                    .ToHaveTextAsync(["disk_a", "disk_b", "disk_c", "disk_d"]);

                await Expect(Ui.CellsFor(runVolumes, "Group"))
                    .ToHaveTextAsync(["disk_a", "None", MultiVolumeScenario.DiskCAndDGroup, MultiVolumeScenario.DiskCAndDGroup]);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Movies_ListUncountedMoviesWithTheirFindingsAndNoPaths(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var unallocated = page.GetByTestId("ranking-unallocated");

                await Expect(unallocated)
                    .ToContainTextAsync("Not counted on any volume (2)");

                await unallocated
                    .GetByText("Not counted on any volume (2)")
                    .ClickAsync();

                var items = page.GetByTestId("ranking-unallocated-item");

                await Expect(items.Filter(new()
                    {
                        HasText = "Sample Film B1",
                    }))
                    .ToContainTextAsync("On volume disk_b, whose recommendations are withheld.");

                await Expect(items.Filter(new()
                    {
                        HasText = "Sample Film Elsewhere",
                    }))
                    .ToContainTextAsync("storage-path-unmapped: No path mapping contains its folder.");

                await AssertNoPathsAsync(page);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Movies_ShowTheVolumeColumnAndPerGroupRanks(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Row(table, "Sample Film A1").GetByTestId("ranking-row-volume"))
                    .ToHaveTextAsync(MultiVolumeScenario.DiskA);

                await Expect(Row(table, "Sample Film A2").GetByTestId("ranking-row-rank"))
                    .ToHaveTextAsync("disk_a #2");

                await Expect(Row(table, "Sample Film D1").GetByTestId("ranking-row-rank"))
                    .ToHaveTextAsync($"{MultiVolumeScenario.DiskCAndDGroup} #2");

                // A protected movie is not recommended but still shows its volume.
                await Expect(Row(table, "Sample Film A4").GetByTestId("ranking-row-volume"))
                    .ToHaveTextAsync(MultiVolumeScenario.DiskA);

                // A movie on the withheld volume shows that volume; only a movie with a finding is unallocated.
                await Expect(Row(table, "Sample Film B1").GetByTestId("ranking-row-volume"))
                    .ToHaveTextAsync(MultiVolumeScenario.DiskB);

                await Expect(Row(table, "Sample Film Elsewhere").GetByTestId("ranking-row-unallocated"))
                    .ToHaveTextAsync("Unallocated");

                await AssertNoPathsAsync(page);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Tv_ShowsOneCardPerVolumeGroupTheUnallocatedSeriesAndRanks(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToContainTextAsync("Storage recommendations by volume");

                var diskA = page.GetByTestId($"tv-volume-{MultiVolumeScenario.DiskA}");
                var diskCd = page.GetByTestId($"tv-volume-{MultiVolumeScenario.DiskCAndDGroup}");

                await Expect(diskA)
                    .ToContainTextAsync("2 selected candidate(s) on this volume group.");

                await Expect(diskCd)
                    .ToContainTextAsync("One filesystem: disk_c, disk_d");

                // Sonarr maps nothing to disk_b, so the TV page has no card for it.
                await Expect(page.GetByTestId($"tv-volume-{MultiVolumeScenario.DiskB}"))
                    .ToHaveCountAsync(0);

                var unallocated = page.GetByTestId("tv-unallocated");

                await unallocated
                    .GetByText("Not counted on any volume (1)")
                    .ClickAsync();

                await Expect(page.GetByTestId("tv-unallocated-item"))
                    .ToContainTextAsync("Sample Series No Path (2018): storage-path-missing: The source reported no folder for it.");

                var table = page.GetByTestId("tv-ranking-snapshot-table");

                await Expect(Row(table, "Sample Series D1").GetByTestId("tv-row-rank"))
                    .ToHaveTextAsync($"{MultiVolumeScenario.DiskCAndDGroup} #1");

                await Expect(Row(table, "Sample Series A1").GetByTestId("tv-row-volume"))
                    .ToHaveTextAsync(MultiVolumeScenario.DiskA);

                await Expect(Row(table, "Sample Series No Path").GetByTestId("tv-row-unallocated"))
                    .ToHaveTextAsync("Unallocated");

                await Expect(Ui.CellsFor(page.GetByTestId("tv-run-volumes"), "Volume"))
                    .ToHaveCountAsync(4);

                await AssertNoPathsAsync(page);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Tv_SeasonsViewShowsTheVolumeModeReasonAndNoDelete(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;

                await page
                    .GetByTestId("tv-preview-toggle-seasons")
                    .ClickAsync();

                var seasons = page.GetByTestId("tv-season-recommendation");

                await Expect(seasons.GetByTestId("tv-season-recommendation-unavailable"))
                    .ToHaveTextAsync(StorageVolumeMode.SeasonPreviewUnavailableReason);

                await Expect(page.GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Delete recommendations",
                        }))
                    .ToHaveCountAsync(0);

                // Design 06 PR 6a: no bulk season delete while the season preview is withheld.
                await Expect(page.GetByTestId("tv-season-delete-recommendations"))
                    .ToHaveCountAsync(0);
            });

    [Fact]
    public Task Tv_StorageRunWarningsListNoSeries() =>
        RunAsync(Viewport.Desktop,
            AppRoutes.TvRanking,
            async session =>
            {
                var warnings = session
                    .Page
                    .GetByTestId("tv-ranking-latest-run")
                    .GetByTestId("ranking-run-warning");

                foreach (var source in new[] { "Storage: Storage volume 'disk_b'", "StorageAllocation: 1 series" })
                {
                    var warning = warnings.Filter(new()
                    {
                        HasText = source,
                    });

                    await Expect(warning)
                        .ToHaveCountAsync(1);

                    await warning
                        .GetByText(source)
                        .ClickAsync(new()
                        {
                            Force = true,
                        });

                    await Expect(warning)
                        .Not
                        .ToContainTextAsync("Sample Series");
                }
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task Storage_CombinesOnlyGroupsWhereBothPreviewsAreAvailable(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.Storage,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("storage-volume-table");

                await Expect(page.GetByTestId("storage-projection-text"))
                    .ToHaveTextAsync(StorageOverviewText.Projection);

                await Expect(Ui.CellsFor(table, "Volume"))
                    .ToHaveCountAsync(3);

                // disk_a and the disk_c + disk_d group hold both movies and TV, and both previews are available on each.
                foreach (var group in new[] { MultiVolumeScenario.DiskA, MultiVolumeScenario.DiskCAndDGroup })
                {
                    var row = Row(table, group);

                    await Expect(row.GetByTestId("storage-movie").GetByTestId("storage-preview-reclaim"))
                        .ToBeVisibleAsync();

                    await Expect(row.GetByTestId("storage-tv").GetByTestId("storage-preview-reclaim"))
                        .ToBeVisibleAsync();

                    await Expect(row.GetByTestId("storage-combined"))
                        .ToContainTextAsync(" GB free");

                    await Expect(row.GetByTestId("storage-combined"))
                        .Not.ToContainTextAsync("Not combined");
                }

                await Expect(Row(table, MultiVolumeScenario.DiskCAndDGroup).GetByTestId("storage-free"))
                    .ToHaveTextAsync("50.0 GB / 4,000.0 GB");

                // The combined figure adds both reclaims to the group's own free space, so it is above that free space.
                var combinedText = await Row(table, MultiVolumeScenario.DiskCAndDGroup)
                    .GetByTestId("storage-combined")
                    .InnerTextAsync();

                Assert.True(double.Parse(combinedText.Trim().Split(' ')[0], NumberStyles.Number, CultureInfo.InvariantCulture) >
                            50.0,
                    $"The combined figure {combinedText} is not above the group's free space.");

                // disk_b failed to measure, and Sonarr maps nothing to it: no combined figure.
                var diskB = Row(table, MultiVolumeScenario.DiskB);

                await Expect(diskB.GetByTestId("storage-movie"))
                    .ToContainTextAsync("The volume could not be measured, so its recommendations are withheld.");

                await Expect(diskB.GetByTestId("storage-tv").GetByTestId("storage-preview-unmapped"))
                    .ToBeVisibleAsync();

                await Expect(diskB.GetByTestId("storage-combined"))
                    .ToHaveTextAsync($"Not combined: {StorageOverviewText.OneLibraryMapped}");

                // Read only: the only button is Refresh.
                await Expect(page.GetByTestId("storage-page").GetByRole(AriaRole.Button))
                    .ToHaveTextAsync(["Refresh"]);

                await AssertNoPathsAsync(page);
            });

    private static ILocator Row(ILocator table, string title) =>
        table
            .Locator("tbody tr")
            .Filter(new()
            {
                HasText = title,
            })
            .First;

    /// <summary>The pages show volume labels only: no Radarr, Sonarr, or volume path, in text or attributes.</summary>
    private static async Task AssertNoPathsAsync(IPage page)
    {
        var html = await page.ContentAsync();

        Assert.DoesNotContain("/remote/", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/elsewhere/", html, StringComparison.Ordinal);
        Assert.DoesNotContain("cleanarr-e2e", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RankingPages_LinkToTheStoragePageInVolumeMode(Viewport viewport) =>
        RunAsync(viewport,
            AppRoutes.TvRanking,
            async session =>
            {
                var page = session.Page;
                var tvLink = page.GetByTestId("tv-storage-link");

                await Expect(tvLink)
                    .ToHaveAttributeAsync("href", AppRoutes.Storage);

                await session.GotoAsync(AppRoutes.Ranking);

                var movieLink = page.GetByTestId("ranking-storage-link");

                await Expect(movieLink)
                    .ToHaveAttributeAsync("href", AppRoutes.Storage);

                await movieLink.ClickAsync();

                await Expect(page.GetByTestId("storage-volumes"))
                    .ToBeVisibleAsync();
            });
}
