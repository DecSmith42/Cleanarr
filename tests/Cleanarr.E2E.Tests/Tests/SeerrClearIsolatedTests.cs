using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Radarr;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;
using Cleanarr.Sonarr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Design 09 section 12.5: clearing a deleted movie's or whole series' Seerr record. The settings switches and their
///     warnings, the extra sentence on the single and bulk confirmations, the "Seerr record" line on <c>/deletions</c>,
///     the <c>/status</c> permission line, and that a season deletion never clears. Each test starts its own freshly
///     seeded host.
/// </summary>
[Collection(Collections.Isolated)]
public sealed class SeerrClearIsolatedTests(IsolatedHostFixture fixture) : E2ETestBase
{
    /// <summary>Silent Foundry, the Populated scenario's only rankable movie, requested in Seerr 400 days ago.</summary>
    private const int SilentFoundryTmdbId = 100_002;

    private const string SilentFoundryDelete = "Delete Silent Foundry (2020) from Radarr and delete its files";

    /// <summary>Cobalt Observatory, whose one Seerr request is consistent; the only other requested series conflicts.</summary>
    private const int CobaltObservatorySonarrId = 100_001;

    /// <summary>Moss Archive, whose season 2 owns two files.</summary>
    private const int MossArchiveSonarrId = 100_002;

    private const string ClearSwitchLabel = "Clear the Seerr record after a confirmed deletion";

    /// <summary>
    ///     With Seerr unconfigured, the movie switch warns before anything is saved, saves as a new policy version, and
    ///     still warns after a reload.
    /// </summary>
    [Fact]
    public Task MovieClearSwitch_WithoutSeerr_WarnsAndSaves() =>
        RunIsolatedWithHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.RankingSettings,
            async (session, _) =>
            {
                var page = session.Page;
                var clear = page.GetByTestId("clear-seerr-record");
                var warning = page.GetByTestId("clear-seerr-record-warning");

                await Expect(clear)
                    .Not
                    .ToBeCheckedAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);

                await clear.CheckAsync();

                await Expect(warning)
                    .ToHaveTextAsync("Seerr is not configured, so nothing will be cleared.");

                var version = await ReadVersionAsync(page.GetByTestId("movie-policy-version"));

                await Ui
                    .Button(page, "Save policy")
                    .ClickAsync();

                await Expect(page.GetByTestId("movie-policy-version"))
                    .ToContainTextAsync($"Current version: v{version + 1}");

                await session.GotoAsync(AppRoutes.RankingSettings);

                await Expect(clear)
                    .ToBeCheckedAsync();

                await Expect(warning)
                    .ToHaveTextAsync("Seerr is not configured, so nothing will be cleared.");

                // Seerr is not configured, so /status shows no permission line even with the flag on.
                await session.GotoAsync(AppRoutes.Status);

                await Expect(page.GetByTestId("service-status-seerr-clear-note"))
                    .ToHaveCountAsync(0);
            });

    /// <summary>The TV switch, likewise: it warns without Seerr, saves as a new TV policy version, and reloads.</summary>
    [Fact]
    public Task TvClearSwitch_WithoutSeerr_WarnsAndSaves() =>
        RunIsolatedWithHostAsync(E2EScenario.Empty,
            Viewport.Desktop,
            AppRoutes.TvRankingSettings,
            async (session, _) =>
            {
                var page = session.Page;
                var clear = page.GetByTestId("tv-clear-seerr-record");
                var warning = page.GetByTestId("tv-clear-seerr-record-warning");

                await Expect(clear)
                    .Not
                    .ToBeCheckedAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);

                await clear.CheckAsync();

                await Expect(warning)
                    .ToHaveTextAsync("Seerr is not configured, so nothing will be cleared.");

                await clear.UncheckAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);

                await clear.CheckAsync();
                await SaveTvPolicyAsync(page);

                await session.GotoAsync(AppRoutes.TvRankingSettings);

                await Expect(clear)
                    .ToBeCheckedAsync();

                await Expect(warning)
                    .ToHaveTextAsync("Seerr is not configured, so nothing will be cleared.");
            });

    /// <summary>
    ///     With both flags off, <c>/status</c> has no clear line and the delete confirmation says nothing about Seerr.
    ///     Once the movie flag is on, <c>/status</c> says the key can manage requests, the confirmation adds its sentence,
    ///     and the confirmed deletion clears Silent Foundry's Seerr record with exactly one DELETE, shown as Cleared.
    /// </summary>
    [Fact]
    public Task MovieDeletion_WithClearingOn_ConfirmsTheClearAndShowsCleared() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Status,
            async (session, host) =>
            {
                var page = session.Page;
                var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
                var seerr = Seerr(host);
                var mediaId = MediaIdOf(seerr, SeerrMediaKind.Movie, SilentFoundryTmdbId);
                var dialogs = new ConfirmDialogs(page);

                await Expect(page.GetByTestId("service-status-seerr"))
                    .ToContainTextAsync("API key can view all requests");

                await Expect(page.GetByTestId("service-status-seerr-clear-note"))
                    .ToHaveCountAsync(0);

                // Flag off: the confirmation has no Seerr sentence. Dismissing it sends nothing.
                await session.GotoAsync(AppRoutes.Ranking);

                var withoutClear = await dialogs.NextAsync(accept: false,
                    () => DeleteButton(page, SilentFoundryDelete)
                        .ClickAsync());

                Assert.Equal(DialogType.Confirm, withoutClear.Type);
                Assert.Contains("removes the Radarr record and all media files", withoutClear.Message);
                Assert.DoesNotContain("Seerr", withoutClear.Message);
                Assert.Empty(radarr.DeletedMovieIds);

                await session.GotoAsync(AppRoutes.RankingSettings);
                await EnableMovieClearAsync(page);

                await session.GotoAsync(AppRoutes.Status);

                await Expect(page.GetByTestId("service-status-seerr-clear-note"))
                    .ToHaveTextAsync("Can manage requests: yes");

                await session.GotoAsync(AppRoutes.Ranking);

                var withClear = await dialogs.NextAsync(accept: true,
                    () => DeleteButton(page, SilentFoundryDelete)
                        .ClickAsync());

                Assert.EndsWith(" The movie's Seerr record will also be cleared.", withClear.Message);

                await Expect(page.GetByTestId("ranking-snapshot-table"))
                    .Not
                    .ToContainTextAsync("Silent Foundry");

                await session.GotoAsync(AppRoutes.DeletionHistory);
                var history = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToHaveTextAsync(["Deleted"]);

                await Expect(history.GetByTestId("seerr-clear"))
                    .ToHaveTextAsync("Seerr record: Cleared");

                await Expect(page.GetByTestId("needs-review-entry"))
                    .ToHaveCountAsync(0);

                Assert.Equal([SilentFoundryTmdbId], radarr.DeletedMovieIds);
                Assert.Equal([mediaId], seerr.MediaDeletes);
            });

    /// <summary>
    ///     A clear whose DELETE times out may have removed the record: it shows as Unknown, while the deletion stays
    ///     Deleted and leaves nothing to review.
    /// </summary>
    [Fact]
    public Task MovieDeletion_WhenTheClearTimesOut_ShowsUnknownAndNeedsNoReview() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.RankingSettings,
            async (session, host) =>
            {
                var page = session.Page;
                var seerr = Seerr(host);
                var mediaId = MediaIdOf(seerr, SeerrMediaKind.Movie, SilentFoundryTmdbId);
                var dialogs = new ConfirmDialogs(page);

                seerr.SetMediaDeleteFault(FakeSeerrMediaDeleteFault.TimeOut);

                await EnableMovieClearAsync(page);
                await session.GotoAsync(AppRoutes.Ranking);

                await dialogs.NextAsync(accept: true,
                    () => DeleteButton(page, SilentFoundryDelete)
                        .ClickAsync());

                await Expect(page.GetByTestId("ranking-snapshot-table"))
                    .Not
                    .ToContainTextAsync("Silent Foundry");

                await session.GotoAsync(AppRoutes.DeletionHistory);
                var history = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToHaveTextAsync(["Deleted"]);

                await Expect(history.GetByTestId("seerr-clear"))
                    .ToHaveTextAsync("Seerr record: Unknown: check Seerr");

                await Expect(page.GetByTestId("needs-review-entry"))
                    .ToHaveCountAsync(0);

                // Sent once and never retried; the timed-out record keeps its request.
                Assert.Equal([mediaId], seerr.MediaDeletes);
                Assert.Contains(seerr.Requests, request => request.MediaId == mediaId);
            });

    /// <summary>
    ///     With the TV flag off the series confirmation says nothing about Seerr. Once it is on, a season deletion sends
    ///     no Seerr DELETE and its audit row has no Seerr line, while a whole-series deletion confirms with the extra
    ///     sentence and clears Cobalt Observatory's Seerr record with exactly one DELETE, shown as Cleared.
    /// </summary>
    [Fact]
    public Task TvDeletions_WithClearingOn_ClearOnlyAfterAWholeSeriesDeletion() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                var seerr = Seerr(host);
                var mediaId = MediaIdOf(seerr, SeerrMediaKind.Tv, CobaltObservatorySonarrId);
                var dialogs = new ConfirmDialogs(page);

                var withoutClear = await dialogs.NextAsync(accept: false,
                    () => SeriesRow(page, CobaltObservatorySonarrId)
                        .GetByTestId("delete-ranking-series")
                        .ClickAsync());

                Assert.Contains("removes the Sonarr record and all episode files", withoutClear.Message);
                Assert.DoesNotContain("Seerr", withoutClear.Message);
                Assert.Empty(sonarr.DeletedSeriesIds);

                await session.GotoAsync(AppRoutes.TvRankingSettings);

                await page
                    .GetByTestId("tv-clear-seerr-record")
                    .CheckAsync();

                await SaveTvPolicyAsync(page);

                // The step recheck stops on a policy saved at or after the attempt began, and the clock is frozen.
                Assert
                    .IsType<ScenarioClock>(host.Services.GetRequiredService<Cleanarr.Domain.Time.IClock>())
                    .Advance(TimeSpan.FromMinutes(1));

                // A season deletion never clears: the record covers the whole series.
                await session.GotoAsync(AppRoutes.TvRanking);
                var moss = await ExpandSeriesAsync(page, MossArchiveSonarrId);

                await moss
                    .Locator("[data-testid=\"tv-season-row\"][data-season=\"2\"]")
                    .GetByTestId("tv-season-row-toggle")
                    .ClickAsync();

                await moss
                    .GetByTestId("delete-ranking-season")
                    .ClickAsync();

                var seasonDialog = page.GetByRole(AriaRole.Dialog);

                await Expect(seasonDialog)
                    .ToContainTextAsync("Delete season 2 files?");

                await Expect(seasonDialog)
                    .Not
                    .ToContainTextAsync("Seerr");

                await seasonDialog
                    .GetByText("Leave monitoring unchanged. Sonarr may download these episodes again.")
                    .ClickAsync();

                await page
                    .GetByTestId("season-delete-confirm")
                    .ClickAsync();

                await Expect(page.GetByText("Season 2 of Moss Archive (2018): 2 files deleted."))
                    .ToBeVisibleAsync();

                Assert.Equal(2, sonarr.EpisodeFileDeleteRequests);
                Assert.Empty(seerr.MediaDeletes);

                // A whole-series deletion clears.
                var withClear = await dialogs.NextAsync(accept: true,
                    () => SeriesRow(page, CobaltObservatorySonarrId)
                        .GetByTestId("delete-ranking-series")
                        .ClickAsync());

                Assert.EndsWith(" The series' Seerr record will also be cleared.", withClear.Message);

                await Expect(SeriesRow(page, CobaltObservatorySonarrId))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.DeletionHistory);
                var history = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToHaveTextAsync(["Deleted", "Deleted"]);

                var seasonRow = history
                    .Locator("tbody tr")
                    .Filter(new()
                    {
                        Has = page.GetByTestId("season-attempt"),
                    });

                var seriesRow = history
                    .Locator("tbody tr")
                    .Filter(new()
                    {
                        HasNot = page.GetByTestId("season-attempt"),
                    });

                await Expect(Ui.CellsFor(seasonRow, "Target"))
                    .ToContainTextAsync($"Sonarr #{MossArchiveSonarrId}, season 2");

                await Expect(seasonRow.GetByTestId("seerr-clear"))
                    .ToHaveCountAsync(0);

                await Expect(Ui.CellsFor(seriesRow, "Target"))
                    .ToContainTextAsync($"Sonarr #{CobaltObservatorySonarrId}");

                await Expect(seriesRow.GetByTestId("seerr-clear"))
                    .ToHaveTextAsync("Seerr record: Cleared");

                await Expect(page.GetByTestId("needs-review-entry"))
                    .ToHaveCountAsync(0);

                Assert.Equal([CobaltObservatorySonarrId], sonarr.DeletedSeriesIds);
                Assert.Equal([mediaId], seerr.MediaDeletes);
            });

    /// <summary>
    ///     The bulk movie confirmation: with the movie flag off it says nothing about Seerr, and dismissing it sends
    ///     nothing. Once the flag is on it ends with the plural sentence, and the confirmed bulk deletion clears Silent
    ///     Foundry's Seerr record with exactly one DELETE, shown as Cleared on its Bulk audit row.
    /// </summary>
    [Fact]
    public Task MovieBulkDeletion_ConfirmationAnnouncesTheClearOnlyWhenClearingIsOn() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;
                var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
                var seerr = Seerr(host);
                var mediaId = MediaIdOf(seerr, SeerrMediaKind.Movie, SilentFoundryTmdbId);
                var dialogs = new ConfirmDialogs(page);

                var withoutClear = await dialogs.NextAsync(accept: false, () => DeleteMovieRecommendationsAsync(page));

                Assert.Equal(DialogType.Confirm, withoutClear.Type);
                Assert.Contains("ranks 1 through 1 (Silent Foundry (2020))", withoutClear.Message);
                Assert.EndsWith("The movies will not be added to Radarr's import exclusion list.", withoutClear.Message);
                Assert.DoesNotContain("Seerr", withoutClear.Message);
                Assert.Empty(radarr.DeletedMovieIds);
                Assert.Empty(seerr.MediaDeletes);

                await session.GotoAsync(AppRoutes.RankingSettings);
                var policyVersion = await EnableMovieClearAsync(page);

                // A new policy version withholds recommendations, and so the bulk delete, until the next run.
                await session.GotoAsync(AppRoutes.Ranking);
                await RunRankingFromThePageAsync(page, host, "ranking-latest-run", policyVersion);

                var withClear = await dialogs.NextAsync(accept: true, () => DeleteMovieRecommendationsAsync(page));

                Assert.Contains("ranks 1 through 1 (Silent Foundry (2020))", withClear.Message);
                Assert.EndsWith(
                    "The movies will not be added to Radarr's import exclusion list. " +
                    "Each movie's Seerr record will also be cleared.",
                    withClear.Message);

                await Expect(page.GetByTestId("ranking-snapshot-table"))
                    .Not
                    .ToContainTextAsync("Silent Foundry");

                await session.GotoAsync(AppRoutes.DeletionHistory);
                var history = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(history, "Action"))
                    .ToHaveTextAsync(["Bulk"]);

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToHaveTextAsync(["Deleted"]);

                await Expect(history.GetByTestId("seerr-clear"))
                    .ToHaveTextAsync("Seerr record: Cleared");

                Assert.Equal([SilentFoundryTmdbId], radarr.DeletedMovieIds);
                Assert.Equal([mediaId], seerr.MediaDeletes);
            });

    /// <summary>
    ///     The bulk series confirmation, likewise: no Seerr sentence with the TV flag off and nothing sent on dismissal;
    ///     with the flag on it ends with the plural sentence. Rank 1 is Moss Archive, which the scenario's conflicting
    ///     Seerr request names by TMDb ID, so the confirmed bulk deletion runs the clear step and records it on its Bulk
    ///     audit row as skipped, sending no Seerr DELETE.
    /// </summary>
    [Fact]
    public Task TvBulkDeletion_ConfirmationAnnouncesTheClearOnlyWhenClearingIsOn() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                var seerr = Seerr(host);
                var dialogs = new ConfirmDialogs(page);

                var withoutClear = await dialogs.NextAsync(accept: false, () => DeleteTvRecommendationsAsync(page));

                Assert.Equal(DialogType.Confirm, withoutClear.Type);
                Assert.Contains("ranks 1 through 1 (Moss Archive (2018))", withoutClear.Message);
                Assert.EndsWith("The series will not be added to Sonarr's import-list exclusion list.",
                    withoutClear.Message);
                Assert.DoesNotContain("Seerr", withoutClear.Message);
                Assert.Empty(sonarr.DeletedSeriesIds);
                Assert.Empty(seerr.MediaDeletes);

                await session.GotoAsync(AppRoutes.TvRankingSettings);

                await page
                    .GetByTestId("tv-clear-seerr-record")
                    .CheckAsync();

                var policyVersion = await SaveTvPolicyAsync(page);

                // A new policy version withholds recommendations, and so the bulk delete, until the next run.
                await session.GotoAsync(AppRoutes.TvRanking);
                await RunRankingFromThePageAsync(page, host, "tv-ranking-latest-run", policyVersion);

                var withClear = await dialogs.NextAsync(accept: true, () => DeleteTvRecommendationsAsync(page));

                Assert.Contains("ranks 1 through 1 (Moss Archive (2018))", withClear.Message);
                Assert.EndsWith(
                    "The series will not be added to Sonarr's import-list exclusion list. " +
                    "Each series' Seerr record will also be cleared.",
                    withClear.Message);

                await Expect(SeriesRow(page, MossArchiveSonarrId))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.DeletionHistory);
                var history = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(history, "Action"))
                    .ToHaveTextAsync(["Bulk"]);

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToHaveTextAsync(["Deleted"]);

                await Expect(history.GetByTestId("seerr-clear"))
                    .ToHaveTextAsync("Seerr record: Skipped: the item's requests are on more than one record, or a " +
                                     "request could belong to another series");

                Assert.Equal([MossArchiveSonarrId], sonarr.DeletedSeriesIds);
                Assert.Empty(seerr.MediaDeletes);
            });

    /// <summary>Opens the bulk movie confirmation for rank 1, the Populated scenario's only recommendation.</summary>
    private static async Task DeleteMovieRecommendationsAsync(IPage page)
    {
        await Ui.FillFieldAsync(page.GetByLabel("Delete through rank"), "1");

        await Ui
            .Button(page, "Delete recommendations")
            .ClickAsync();
    }

    /// <summary>
    ///     Opens the bulk series confirmation at its default rank, 1. The season preview has a field with the same
    ///     "Delete through rank" label, so the default is used rather than filling an ambiguous field.
    /// </summary>
    private static Task DeleteTvRecommendationsAsync(IPage page) =>
        Ui
            .Button(page, "Delete recommendations")
            .ClickAsync();

    private static FakeSeerrClient Seerr(CleanarrE2EHost host) =>
        Assert.IsType<FakeSeerrClient>(host.Services.GetRequiredService<ISeerrClient>());

    /// <summary>
    ///     The media record of the item's one Seerr request, read before the deletion, because a successful clear removes
    ///     the record's requests from the fake.
    /// </summary>
    private static int MediaIdOf(FakeSeerrClient seerr, SeerrMediaKind kind, int tmdbId)
    {
        var request = Assert.Single(seerr.Requests, request => request.Kind == kind && request.TmdbId == tmdbId);

        return Assert.IsType<int>(request.MediaId);
    }

    private static ILocator DeleteButton(IPage page, string name) =>
        page.GetByRole(AriaRole.Button,
            new()
            {
                Name = name,
                Exact = true,
            });

    private static ILocator SeriesRow(IPage page, int sonarrId) =>
        page
            .GetByTestId("tv-ranking-snapshot-table")
            .Locator("tr")
            .Filter(new()
            {
                Has = page.Locator($"[aria-controls=\"tv-series-details-{sonarrId}\"]"),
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

    /// <summary>Turns the movie clear switch on from the open settings tab and returns the new policy version.</summary>
    private static async Task<int> EnableMovieClearAsync(IPage page)
    {
        var chip = page.GetByTestId("movie-policy-version");
        var version = await ReadVersionAsync(chip);
        var clear = page.GetByTestId("clear-seerr-record");

        await Expect(page.GetByText(ClearSwitchLabel))
            .ToBeVisibleAsync();

        await clear.CheckAsync();

        // Seerr is configured on this host, so there is nothing to warn about.
        await Expect(page.GetByTestId("clear-seerr-record-warning"))
            .ToHaveCountAsync(0);

        await Ui
            .Button(page, "Save policy")
            .ClickAsync();

        await Expect(chip)
            .ToContainTextAsync($"Current version: v{version + 1}");

        return version + 1;
    }

    /// <summary>Saves the open TV settings tab and returns the new TV policy version.</summary>
    private static async Task<int> SaveTvPolicyAsync(IPage page)
    {
        var chip = page.GetByTestId("tv-policy-version");
        var version = await ReadVersionAsync(chip);

        await Ui
            .Button(page, "Save TV policy")
            .ClickAsync();

        await Expect(chip)
            .ToContainTextAsync($"v{version + 1}");

        return version + 1;
    }

    /// <summary>
    ///     Advances the frozen clock past the policy save, so the run and the deletion's policy recheck both start after
    ///     it, then clicks "Run ranking now" and waits for the completed run under <paramref name="policyVersion" />.
    /// </summary>
    private static async Task RunRankingFromThePageAsync(
        IPage page,
        CleanarrE2EHost host,
        string latestRunTestId,
        int policyVersion)
    {
        Assert
            .IsType<ScenarioClock>(host.Services.GetRequiredService<Cleanarr.Domain.Time.IClock>())
            .Advance(TimeSpan.FromMinutes(1));

        var latestRun = page.GetByTestId(latestRunTestId);
        var run = Ui.Button(page, "Run ranking now");

        await Expect(run)
            .ToBeEnabledAsync();

        await run.ClickAsync();

        // The seeded run used the previous policy version, so this version appears only for the new run.
        await Expect(latestRun)
            .ToContainTextAsync(new Regex($@"\bv{policyVersion}\b"));

        await Expect(run)
            .ToBeEnabledAsync();

        await Expect(latestRun)
            .ToContainTextAsync("Completed");
    }

    private static async Task<int> ReadVersionAsync(ILocator chip)
    {
        await Expect(chip)
            .ToBeVisibleAsync();

        var text = await chip.InnerTextAsync();
        var match = Regex.Match(text, @"v(\d+)");

        if (!match.Success)
            throw new InvalidOperationException($"Could not read the policy version from '{text}'.");

        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private async Task RunIsolatedWithHostAsync(
        E2EScenario scenario,
        Viewport viewport,
        string route,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(scenario);
        await RunAsync(fixture.Browser, host.Host, viewport, route, session => body(session, host.Host), testName);
    }

    /// <summary>
    ///     Answers each browser confirmation as the next call says and returns what it showed. Assertions stay outside the
    ///     handler, because a throw inside a Playwright event handler aborts the test run.
    /// </summary>
    private sealed class ConfirmDialogs
    {
        private readonly Lock _gate = new();
        private bool _accept;
        private TaskCompletionSource<(string Type, string Message)>? _next;

        public ConfirmDialogs(IPage page)
        {
            page.Dialog += async (_, dialog) =>
            {
                bool accept;
                TaskCompletionSource<(string Type, string Message)>? next;

                lock (_gate)
                {
                    accept = _accept;
                    next = _next;
                    _next = null;
                }

                if (accept)
                    await dialog.AcceptAsync();
                else
                    await dialog.DismissAsync();

                next?.TrySetResult((dialog.Type, dialog.Message));
            };
        }

        /// <summary>Runs <paramref name="trigger" />, answers the one confirmation it opens, and returns it.</summary>
        public async Task<(string Type, string Message)> NextAsync(bool accept, Func<Task> trigger)
        {
            var next = new TaskCompletionSource<(string Type, string Message)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_gate)
            {
                _accept = accept;
                _next = next;
            }

            await trigger();

            return await next.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
