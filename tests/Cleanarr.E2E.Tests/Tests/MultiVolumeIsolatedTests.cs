using System.Runtime.CompilerServices;
using Cleanarr.Application.Storage;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Per-volume bulk deletion in volume mode (design 07 PR 5), each on its own host. A bulk delete reloads the
///     overview first and affects only the selected volume group. It refuses, with no confirmation and no request sent,
///     when the reloaded ranking no longer matches the storage layout, when the group is withheld, or when its member
///     volumes changed.
/// </summary>
[Collection(Collections.Isolated)]
public sealed class MultiVolumeIsolatedTests(IsolatedHostFixture fixture) : E2ETestBase
{
    [Fact]
    public Task MovieBulkDelete_DeletesOnlyTheSelectedGroupsMoviesThroughTheRank() =>
        RunMultiVolumeAsync(AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmation = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

                page.Dialog += async (_, dialog) =>
                {
                    confirmation.TrySetResult(dialog.Message);
                    await dialog.AcceptAsync();
                };

                var diskA = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskA}");
                await Ui.FillFieldAsync(diskA.GetByLabel("Delete through rank"), "2");

                await DeleteButton(diskA)
                    .ClickAsync();

                var message = await confirmation.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Contains("on volume disk_a, ranks 1 through 2 (Sample Film A1", message);
                Assert.Contains("Sample Film A2", message);
                Assert.DoesNotContain("Sample Film A3", message);
                Assert.Contains("on that volume", message);

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(table)
                    .Not
                    .ToContainTextAsync("Sample Film A2");

                var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());

                Assert.Equal([MultiVolumeScenario.MovieA1TmdbId, MultiVolumeScenario.MovieA2TmdbId],
                    radarr.DeletedMovieIds.Order());

                // The other group's movies are still listed and ranked.
                await Expect(table)
                    .ToContainTextAsync("Sample Film C1");

                // The page recalculates the previews without the deleted movies.
                await Expect(diskA)
                    .ToContainTextAsync("1 selected candidate(s) on this volume group.");

                await Expect(table
                        .Locator("tbody tr")
                        .Filter(new()
                        {
                            HasText = "Sample Film A3",
                        })
                        .GetByTestId("ranking-row-rank"))
                    .ToHaveTextAsync("disk_a #1");
            });

    /// <summary>
    ///     After a fresh page load, which has no page-session exclusion, the deleted movies keep their snapshots until the
    ///     next run but their group leaves them out (design 06 D17 applied to movies), and the next bulk delete names only
    ///     the movies that are left.
    /// </summary>
    [Fact]
    public Task MovieBulkDelete_AfterAReload_DoesNotSelectTheDeletedMoviesAgain() =>
        RunMultiVolumeAsync(AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                var second = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

                page.Dialog += async (_, dialog) =>
                {
                    // Accept the first bulk delete only; the second is read and dismissed.
                    if (first.TrySetResult(dialog.Message))
                    {
                        await dialog.AcceptAsync();

                        return;
                    }

                    second.TrySetResult(dialog.Message);
                    await dialog.DismissAsync();
                };

                var diskA = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskA}");
                await Ui.FillFieldAsync(diskA.GetByLabel("Delete through rank"), "2");

                await DeleteButton(diskA)
                    .ClickAsync();

                await first.Task.WaitAsync(TimeSpan.FromSeconds(10));

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(table)
                    .Not
                    .ToContainTextAsync("Sample Film A2");

                await session.GotoAsync(AppRoutes.Ranking);

                await Expect(diskA.GetByTestId("movie-preview-excluded-changed"))
                    .ToContainTextAsync("2 movies changed by deletions since this ranking are excluded");

                await Expect(diskA)
                    .ToContainTextAsync("1 selected candidate(s) on this volume group.");

                var a1 = table
                    .Locator("tbody tr")
                    .Filter(new()
                    {
                        HasText = "Sample Film A1",
                    });

                await Expect(a1.GetByTestId("ranking-row-changed"))
                    .ToHaveTextAsync("Changed by a deletion since this ranking; not recommended again.");

                await Expect(a1.GetByTestId("ranking-row-rank"))
                    .ToHaveCountAsync(0);

                await Ui.FillFieldAsync(diskA.GetByLabel("Delete through rank"), "1");

                await DeleteButton(diskA)
                    .ClickAsync();

                var message = await second.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Contains("ranks 1 through 1 (Sample Film A3", message);
                Assert.DoesNotContain("Sample Film A1", message);
                Assert.DoesNotContain("Sample Film A2", message);

                var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());

                Assert.Equal([MultiVolumeScenario.MovieA1TmdbId, MultiVolumeScenario.MovieA2TmdbId],
                    radarr.DeletedMovieIds.Order());
            });

    [Fact]
    public Task MovieBulkDelete_RefusesWithNoRequestWhenTheLayoutChangedAfterTheRanking() =>
        RunMultiVolumeAsync(AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmations = CountDialogs(page);
                var diskA = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskA}");

                await Expect(DeleteButton(diskA))
                    .ToBeEnabledAsync();

                await MultiVolumeScenario.SeedLayoutChangedMovieRunAsync(host.Services);

                await DeleteButton(diskA)
                    .ClickAsync();

                await Expect(page.GetByText("Per-volume recommendations are no longer available, so nothing was deleted."))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("ranking-recommendations-withheld"))
                    .ToContainTextAsync(StorageVolumeMode.LayoutChangedReason);

                await Expect(page.GetByTestId("ranking-layout-changed"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Delete recommendations",
                        }))
                    .ToHaveCountAsync(0);

                AssertNoMovieDeleted(host, confirmations);
            });

    [Fact]
    public Task MovieBulkDelete_RefusesWithNoRequestWhenTheGroupIsWithheld() =>
        RunMultiVolumeAsync(AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmations = CountDialogs(page);
                var diskA = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskA}");

                await Expect(DeleteButton(diskA))
                    .ToBeEnabledAsync();

                Measurements(host).FailVolume(MultiVolumeScenario.DiskA);

                await DeleteButton(diskA)
                    .ClickAsync();

                await Expect(page.GetByText("Recommendations for volume disk_a are no longer available, so nothing was deleted."))
                    .ToBeVisibleAsync();

                await Expect(diskA.GetByTestId("ranking-volume-withheld"))
                    .ToBeVisibleAsync();

                AssertNoMovieDeleted(host, confirmations);
            });

    [Fact]
    public Task MovieBulkDelete_RefusesWithNoRequestWhenTheGroupsVolumesChanged() =>
        RunMultiVolumeAsync(AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmations = CountDialogs(page);
                var group = page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskCAndDGroup}");

                await Expect(DeleteButton(group))
                    .ToBeEnabledAsync();

                // disk_d is now another filesystem, so the group splits into disk_c and disk_d.
                Measurements(host).SetIdentity(MultiVolumeScenario.DiskD, "synthetic-volume-d");

                await DeleteButton(group)
                    .ClickAsync();

                await Expect(page.GetByText(
                        $"Recommendations for volume {MultiVolumeScenario.DiskCAndDGroup} are no longer available, so nothing was deleted."))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId($"ranking-volume-{MultiVolumeScenario.DiskC}"))
                    .ToBeVisibleAsync();

                AssertNoMovieDeleted(host, confirmations);
            });

    [Fact]
    public Task TvBulkDelete_ReloadsFirstAndDeletesOnlyTheSelectedGroupsSeries() =>
        RunMultiVolumeAsync(AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmation = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

                page.Dialog += async (_, dialog) =>
                {
                    confirmation.TrySetResult(dialog.Message);
                    await dialog.AcceptAsync();
                };

                var group = page.GetByTestId($"tv-volume-{MultiVolumeScenario.DiskCAndDGroup}");

                await Expect(DeleteButton(group))
                    .ToBeEnabledAsync();

                // Withholding another group while the page is open changes nothing for this one after the reload.
                Measurements(host).FailVolume(MultiVolumeScenario.DiskA);

                await DeleteButton(group)
                    .ClickAsync();

                var message = await confirmation.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Contains($"on volume {MultiVolumeScenario.DiskCAndDGroup}, ranks 1 through 1 (Sample Series D1", message);
                Assert.DoesNotContain("Sample Series A", message);

                await Expect(page.GetByTestId("tv-ranking-snapshot-table"))
                    .Not
                    .ToContainTextAsync("Sample Series D1");

                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                Assert.Equal(MultiVolumeScenario.SeriesD1SonarrId, Assert.Single(sonarr.DeletedSeriesIds));

                // The reload after the delete shows disk_a as withheld, which proves the page reloaded.
                await Expect(page
                        .GetByTestId($"tv-volume-{MultiVolumeScenario.DiskA}")
                        .GetByTestId("tv-volume-withheld"))
                    .ToBeVisibleAsync();
            });

    [Fact]
    public Task TvBulkDelete_RefusesWithNoRequestWhenTheGroupIsWithheld() =>
        RunMultiVolumeAsync(AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmations = CountDialogs(page);
                var diskA = page.GetByTestId($"tv-volume-{MultiVolumeScenario.DiskA}");

                await Expect(DeleteButton(diskA))
                    .ToBeEnabledAsync();

                Measurements(host).FailVolume(MultiVolumeScenario.DiskA);

                await DeleteButton(diskA)
                    .ClickAsync();

                await Expect(page.GetByText("Recommendations for volume disk_a are no longer available, so nothing was deleted."))
                    .ToBeVisibleAsync();

                AssertNoSeriesDeleted(host, confirmations);
            });

    [Fact]
    public Task TvBulkDelete_RefusesWithNoRequestWhenTheLayoutChangedAfterTheRanking() =>
        RunMultiVolumeAsync(AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmations = CountDialogs(page);
                var diskA = page.GetByTestId($"tv-volume-{MultiVolumeScenario.DiskA}");

                await Expect(DeleteButton(diskA))
                    .ToBeEnabledAsync();

                await MultiVolumeScenario.SeedLayoutChangedTvRunAsync(host.Services);

                await DeleteButton(diskA)
                    .ClickAsync();

                await Expect(page.GetByText("Per-volume recommendations are no longer available, so nothing was deleted."))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-ranking-recommendations-withheld"))
                    .ToContainTextAsync(StorageVolumeMode.LayoutChangedReason);

                await Expect(page.GetByTestId("tv-layout-changed"))
                    .ToBeVisibleAsync();

                AssertNoSeriesDeleted(host, confirmations);
            });

    private static ILocator DeleteButton(ILocator card) =>
        card.GetByRole(AriaRole.Button,
            new()
            {
                Name = "Delete recommendations",
            });

    private static FakeStorageVolumeMeasurementService Measurements(CleanarrE2EHost host) =>
        Assert.IsType<FakeStorageVolumeMeasurementService>(
            host.Services.GetRequiredService<IStorageVolumeMeasurementService>());

    /// <summary>Counts confirmation dialogs and dismisses each, so a refusal test can assert none was shown.</summary>
    private static StrongBox<int> CountDialogs(IPage page)
    {
        var count = new StrongBox<int>(0);

        page.Dialog += async (_, dialog) =>
        {
            Interlocked.Increment(ref count.Value);
            await dialog.DismissAsync();
        };

        return count;
    }

    private static void AssertNoMovieDeleted(CleanarrE2EHost host, StrongBox<int> confirmations)
    {
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        Assert.Empty(radarr.DeletedMovieIds);
        Assert.Equal(0, confirmations.Value);
    }

    private static void AssertNoSeriesDeleted(CleanarrE2EHost host, StrongBox<int> confirmations)
    {
        var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
        Assert.Empty(sonarr.DeletedSeriesIds);
        Assert.Equal(0, confirmations.Value);
    }

    private async Task RunMultiVolumeAsync(
        string route,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(E2EScenario.MultiVolume);
        await RunAsync(fixture.Browser, host.Host, Viewport.Desktop, route, session => body(session, host.Host), testName);
    }
}
