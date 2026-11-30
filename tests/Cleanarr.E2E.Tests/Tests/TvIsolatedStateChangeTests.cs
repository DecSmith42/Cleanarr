using System.Runtime.CompilerServices;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Sonarr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

[Collection(Collections.Isolated)]
public sealed class TvIsolatedStateChangeTests(IsolatedHostFixture fixture) : E2ETestBase
{
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task TvSettings_SaveReloadAndDoNotChangeMovies(Viewport viewport) =>
        RunTvIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.TvRankingSettings,
            async (session, host) =>
            {
                await using var scope = host.Services.CreateAsyncScope();
                var tvSettings = scope.ServiceProvider.GetRequiredService<ITvRankingSettingsService>();
                var movieSettings = scope.ServiceProvider.GetRequiredService<IRankingSettingsService>();
                var originalMovie = await movieSettings.GetScoringPolicyAsync();
                var originalTv = await tvSettings.GetPolicyAsync();
                var page = session.Page;
                await Ui.FillFieldAsync(page.GetByLabel("Latest-airing grace period (days)"), "21");
                await Ui.FillFieldAsync(page.GetByLabel("Free-space buffer (GiB)"), "250");
                await Ui.FillFieldAsync(page.GetByLabel("Episode plays cap"), "88");
                await Ui.FillFieldAsync(page.GetByLabel("Whole-series storage cap (GiB)"), "90");

                await page
                    .GetByTestId("protect-continuing-series")
                    .UncheckAsync();

                await Ui.FillFieldAsync(page
                        .GetByTestId("tv-scoring-rules-table")
                        .Locator("td[data-label=\"Weight\"] input")
                        .First,
                    "2.5");

                await Ui
                    .Button(page, "Save TV policy")
                    .ClickAsync();

                await Expect(page.GetByTestId("tv-policy-version"))
                    .ToContainTextAsync($"v{originalTv.PolicyVersion + 1}");

                await session.GotoAsync(AppRoutes.TvRankingSettings);

                await Expect(page.GetByLabel("Latest-airing grace period (days)"))
                    .ToHaveValueAsync("21");

                await Expect(page.GetByLabel("Free-space buffer (GiB)"))
                    .ToHaveValueAsync("250");

                await Expect(page.GetByLabel("Episode plays cap"))
                    .ToHaveValueAsync("88");

                await Expect(page.GetByLabel("Whole-series storage cap (GiB)"))
                    .ToHaveValueAsync("90");

                await Expect(page.GetByTestId("protect-continuing-series"))
                    .Not
                    .ToBeCheckedAsync();

                await Expect(page
                        .GetByTestId("tv-scoring-rules-table")
                        .Locator("td[data-label=\"Weight\"] input")
                        .First)
                    .ToHaveValueAsync("2.5");

                await using var reload = host.Services.CreateAsyncScope();

                var persistedMovie = await reload
                    .ServiceProvider
                    .GetRequiredService<IRankingSettingsService>()
                    .GetScoringPolicyAsync();

                Assert.Equal(originalMovie.Policy.PolicyVersion, persistedMovie.Policy.PolicyVersion);
                Assert.Equal(originalMovie.Policy.FreeSpaceBufferBytes, persistedMovie.Policy.FreeSpaceBufferBytes);

                var persistedTv = await reload
                    .ServiceProvider
                    .GetRequiredService<ITvRankingSettingsService>()
                    .GetPolicyAsync();

                Assert.Equal(TimeSpan.FromDays(21), persistedTv.LatestAiringGracePeriod);
                Assert.False(persistedTv.ProtectContinuingSeries);
                Assert.Equal(88, persistedTv.EpisodePlaysNormalizationCap);
                Assert.Equal(90L * 1024 * 1024 * 1024, persistedTv.StorageImpactNormalizationCapBytes);
            });

    [Fact]
    public Task TvManualRun_UpdatesOnlyTvAndNeverIssuesDestructiveRequests() =>
        RunTvIsolatedAsync(E2EScenario.Loading,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                await using var scope = host.Services.CreateAsyncScope();

                var originalMovie = await scope
                    .ServiceProvider
                    .GetRequiredService<IRankingQueryService>()
                    .GetOverviewAsync();

                var originalTv = await scope
                    .ServiceProvider
                    .GetRequiredService<ITvRankingQueryService>()
                    .GetOverviewAsync();

                var destructiveRequests = new List<string>();

                session.Page.Request += (_, request) =>
                {
                    if (request.Method == "DELETE" ||
                        request.Url.Contains("/api/v3/", StringComparison.OrdinalIgnoreCase))
                        destructiveRequests.Add(request.Method);
                };

                var run = Ui.Button(session.Page, "Run ranking now");
                await run.ClickAsync();

                await Expect(run)
                    .ToBeDisabledAsync();

                await Expect(session.Page.GetByTestId("tv-ranking-progress"))
                    .ToBeVisibleAsync();

                await Expect(run)
                    .ToBeEnabledAsync();

                await Expect(session.Page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("Completed");

                await using var reload = host.Services.CreateAsyncScope();

                var tv = await reload
                    .ServiceProvider
                    .GetRequiredService<ITvRankingQueryService>()
                    .GetOverviewAsync();

                var movie = await reload
                    .ServiceProvider
                    .GetRequiredService<IRankingQueryService>()
                    .GetOverviewAsync();

                Assert.NotEqual(originalTv.LatestRun?.RunId, tv.LatestRun?.RunId);
                Assert.Equal(originalMovie.LatestRun?.RunId, movie.LatestRun?.RunId);
                Assert.Equal(7, tv.Snapshots.Count);
                Assert.Empty(destructiveRequests);
            });

    [Fact]
    public Task TvManualRun_RemainsVisibleAfterReload() =>
        RunTvIsolatedAsync(E2EScenario.Loading,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, _) =>
            {
                var page = session.Page;

                await Ui
                    .Button(page, "Run ranking now")
                    .ClickAsync();

                await Expect(page.GetByTestId("tv-ranking-progress"))
                    .ToBeVisibleAsync();

                var secondPage = await page.Context.NewPageAsync();
                await secondPage.GotoAsync(new Uri(session.BaseAddress, AppRoutes.TvRanking).ToString());

                await Expect(secondPage.GetByTestId("tv-ranking-progress"))
                    .ToBeVisibleAsync();

                await secondPage.CloseAsync();

                await page.ReloadAsync();

                await Expect(page.GetByTestId("tv-ranking-progress"))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-ranking-progress"))
                    .ToContainTextAsync("Phase");

                await Expect(page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("Completed");
            });

    [Fact]
    public Task TvSeriesDeletion_DoubleClickAsksOnceAndDeletesOnce() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, _) =>
            {
                var page = session.Page;
                var confirmations = 0;

                page.Dialog += async (_, dialog) =>
                {
                    Interlocked.Increment(ref confirmations);
                    await dialog.AcceptAsync();
                };

                var row = page
                    .GetByTestId("tv-ranking-snapshot-table")
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = page.Locator("[aria-controls=\"tv-series-details-100002\"]"),
                    });

                await row
                    .GetByTestId("delete-ranking-series")
                    .DblClickAsync();

                await Expect(row)
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.DeletionHistory);

                await Expect(Ui.CellsFor(page.GetByTestId("deletion-audit-table"), "Target"))
                    .ToHaveCountAsync(1);

                Assert.Equal(1, confirmations);
            });

    [Fact]
    public Task TvSeriesDeletion_RevalidatesAndDeletesThroughSonarr() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                page.Dialog += async (_, dialog) => await dialog.AcceptAsync();

                var row = page
                    .GetByTestId("tv-ranking-snapshot-table")
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = page.Locator("[aria-controls=\"tv-series-details-100002\"]"),
                    });

                await row
                    .GetByTestId("delete-ranking-series")
                    .ClickAsync();

                await Expect(row)
                    .ToHaveCountAsync(0);

                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                Assert.Contains(100_002, sonarr.DeletedSeriesIds);

                await session.GotoAsync(AppRoutes.DeletionHistory);
                var history = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(history, "Target"))
                    .ToHaveCountAsync(1);

                await Expect(Ui.CellsFor(history, "Target"))
                    .ToContainTextAsync("Sonarr #100002");

                await Expect(Ui.CellsFor(history, "Action"))
                    .ToContainTextAsync("Single row");

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToContainTextAsync("Deleted");
            });

    [Fact]
    public Task TvBulkDeletion_DeletesThroughSelectedRankThroughSonarr() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var first = (await GetRecommendationsAsync(host))[0];
                var confirmationSeen = new TaskCompletionSource<(string Type, string Message)>(
                    TaskCreationOptions.RunContinuationsAsynchronously);

                // Assert outside the handler: a throw inside a Playwright event handler aborts the test run.
                page.Dialog += async (_, dialog) =>
                {
                    confirmationSeen.TrySetResult((dialog.Type, dialog.Message));
                    await dialog.AcceptAsync();
                };

                await Ui
                    .Button(page, "Delete recommendations")
                    .ClickAsync();

                var (type, message) = await confirmationSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(DialogType.Confirm, type);
                Assert.Contains($"ranks 1 through 1 ({first.Title}", message);
                Assert.Contains("all episode files", message);

                await Expect(page.GetByTestId("tv-ranking-snapshot-table"))
                    .Not
                    .ToContainTextAsync(first.Title);

                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                Assert.Equal(first.SonarrId, Assert.Single(sonarr.DeletedSeriesIds));

                await AssertOnlyDeletionAuditedAsync(session, first.SonarrId, "Bulk");
            });

    /// <summary>
    ///     The legacy-mode check that design 08 PR 4 depends on: an open page whose preview has since become unavailable
    ///     reloads the overview first and refuses, so no confirmation is shown and no request reaches Sonarr.
    /// </summary>
    [Fact]
    public Task TvBulkDeletion_RefusesWithNoRequestWhenReloadedPreviewIsUnavailable() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var confirmations = 0;

                page.Dialog += async (_, dialog) =>
                {
                    Interlocked.Increment(ref confirmations);
                    await dialog.DismissAsync();
                };

                var delete = Ui.Button(page, "Delete recommendations");

                await Expect(delete)
                    .ToBeEnabledAsync();

                // A new policy version withholds the preview until TV ranking runs again.
                await using (var scope = host.Services.CreateAsyncScope())
                {
                    var settings = scope.ServiceProvider.GetRequiredService<ITvRankingSettingsService>();
                    await settings.SavePolicyAsync(await settings.GetPolicyAsync());
                }

                await delete.ClickAsync();

                await Expect(page.GetByText("Recommendations are no longer available, so nothing was deleted."))
                    .ToBeVisibleAsync();

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToContainTextAsync("TV policy changed");

                await Expect(delete)
                    .ToHaveCountAsync(0);

                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                Assert.Empty(sonarr.DeletedSeriesIds);
                Assert.Equal(0, confirmations);

                await session.GotoAsync(AppRoutes.DeletionHistory);

                await Expect(page.GetByTestId("deletion-audit-table"))
                    .ToContainTextAsync("No deletion attempts have been recorded.");
            });

    /// <summary>
    ///     A newer completed run changes the ranks while the page is open. The bulk delete reloads first, so it confirms
    ///     and deletes the reloaded rank 1, not the series the page showed at rank 1.
    /// </summary>
    [Fact]
    public Task TvBulkDeletion_ConfirmsAgainstReloadedRanks() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var shown = await GetRecommendationsAsync(host);
                Assert.True(shown.Count >= 2, "The Populated scenario must recommend at least two series.");
                var (stale, next) = (shown[0], shown[1]);
                string? confirmation = null;

                page.Dialog += async (_, dialog) =>
                {
                    confirmation = dialog.Message;
                    await dialog.AcceptAsync();
                };

                var delete = Ui.Button(page, "Delete recommendations");

                await Expect(delete)
                    .ToBeEnabledAsync();

                // The shown rank 1 leaves Sonarr outside this page, and a new run no longer ranks it.
                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                await sonarr.DeleteSeriesAsync(stale.SonarrId);

                await using (var scope = host.Services.CreateAsyncScope())
                    await scope
                        .ServiceProvider
                        .GetRequiredService<ITvRankingWorkflow>()
                        .RunAsync();

                Assert.Equal(next.SonarrId, (await GetRecommendationsAsync(host))[0].SonarrId);

                await delete.ClickAsync();

                await Expect(page.GetByTestId("tv-ranking-snapshot-table"))
                    .Not
                    .ToContainTextAsync(next.Title);

                Assert.NotNull(confirmation);
                Assert.Contains($"ranks 1 through 1 ({next.Title}", confirmation);
                Assert.DoesNotContain(stale.Title, confirmation);
                Assert.Equal(new[] { stale.SonarrId, next.SonarrId }.Order(), sonarr.DeletedSeriesIds.Order());

                await AssertOnlyDeletionAuditedAsync(session, next.SonarrId, "Bulk");
            });

    [Fact]
    public Task TvQuickProtection_IsPersistedOnlyInTvSettings() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;

                await page
                    .Locator("[aria-controls=\"tv-series-details-100002\"]")
                    .ClickAsync();

                var details = page.Locator("#tv-series-details-100002");

                await Expect(details)
                    .ToBeVisibleAsync();

                await details
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Protect series",
                            Exact = true,
                        })
                    .ClickAsync();

                await details
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Protect Creator Creator for Moss Archive",
                            Exact = true,
                        })
                    .ClickAsync();

                await session.GotoAsync(AppRoutes.TvRankingSettings);

                await Expect(page.GetByTestId("tv-protection-rules-table"))
                    .ToContainTextAsync("Moss Archive");

                await Expect(page.GetByTestId("tv-protection-rules-table"))
                    .ToContainTextAsync("Creator for Moss Archive");

                await using var scope = host.Services.CreateAsyncScope();

                var movieRules = await scope
                    .ServiceProvider
                    .GetRequiredService<IRankingSettingsService>()
                    .GetActiveProtectionRulesAsync();

                Assert.DoesNotContain(movieRules,
                    rule => rule.DisplayLabel.Contains("Moss Archive", StringComparison.Ordinal));

                var tvRules = await scope
                    .ServiceProvider
                    .GetRequiredService<ITvRankingSettingsService>()
                    .GetActiveProtectionRulesAsync();

                Assert.Contains(tvRules,
                    rule => rule.Kind == TvProtectionKind.Series &&
                            rule.DisplayLabel.Contains("Moss Archive", StringComparison.Ordinal));

                Assert.Contains(tvRules,
                    rule => rule.Kind == TvProtectionKind.Person && rule.Role == TvCreditRole.Creator);
            });

    private static async Task<IReadOnlyList<TvRankingItem>> GetRecommendationsAsync(CleanarrE2EHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        Assert.True(overview.Recommendations.IsAvailable);
        Assert.NotEmpty(overview.Recommendations.Items);

        return overview.Recommendations.Items;
    }

    /// <summary>Opens the deletion history, which must hold one deleted entry for the confirmed action.</summary>
    private static async Task AssertOnlyDeletionAuditedAsync(PageSession session, int sonarrId, string action)
    {
        await session.GotoAsync(AppRoutes.DeletionHistory);
        var history = session.Page.GetByTestId("deletion-audit-table");

        await Expect(Ui.CellsFor(history, "Target"))
            .ToHaveCountAsync(1);

        await Expect(Ui.CellsFor(history, "Target"))
            .ToContainTextAsync($"Sonarr #{sonarrId}");

        await Expect(Ui.CellsFor(history, "Action"))
            .ToContainTextAsync(action);

        await Expect(Ui.CellsFor(history, "Outcome"))
            .ToContainTextAsync("Deleted");
    }

    private async Task RunTvIsolatedAsync(
        E2EScenario scenario,
        Viewport viewport,
        string route,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(scenario);
        await RunAsync(fixture.Browser, host.Host, viewport, route, session => body(session, host.Host), testName);
    }
}
