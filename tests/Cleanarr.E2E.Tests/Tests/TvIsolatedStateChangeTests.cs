using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Seerr;
using Cleanarr.Sonarr;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

[Collection(Collections.Isolated)]
public sealed class TvIsolatedStateChangeTests(IsolatedHostFixture fixture) : E2ETestBase
{
    /// <summary>Anchored, so "Episode plays cap" does not also match "Season episode plays cap".</summary>
    private static readonly Regex EpisodePlaysCap = new("^Episode plays cap");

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
                await Ui.FillFieldAsync(page.GetByLabel(EpisodePlaysCap), "88");
                await Ui.FillFieldAsync(page.GetByLabel("Request window (days)"), "45");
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

                await Expect(page.GetByLabel(EpisodePlaysCap))
                    .ToHaveValueAsync("88");

                await Expect(page.GetByLabel("Request window (days)"))
                    .ToHaveValueAsync("45");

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
                Assert.Equal(TimeSpan.FromDays(45), persistedTv.RecentlyRequestedGracePeriod);
                Assert.False(persistedTv.ProtectRecentlyRequestedSeries);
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
                Assert.Equal(9, tv.Snapshots.Count);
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

    /// <summary>
    ///     Design 03 section 6.7: turning the TV request rule on is a new TV policy version that withholds the preview
    ///     until the next run. That run flags both series a conflicting request names, lists them under the conflict
    ///     failure, and protects the series requested 20 days earlier with a dated finding and no requester.
    /// </summary>
    [Fact]
    public Task TvRequestRule_FlagsTheConflictSeriesAndProtectsTheRecentRequestAfterTheNextRun() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRankingSettings,
            async (session, _) =>
            {
                var page = session.Page;
                var policyVersion = await EnableTvRequestRuleAsync(page);

                await Expect(page.GetByTestId("tv-seerr-not-configured-warning"))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.TvRanking);

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToContainTextAsync("TV policy changed");

                await RunTvRankingFromThePageAsync(page, policyVersion);

                var conflict = await ExpandSeriesAsync(page, 100_002);

                await Expect(conflict)
                    .ToContainTextAsync("requests-identity-conflict: A Seerr request's TVDb and TMDb TV identities " +
                                        "point at different series.");

                var requested = await ExpandSeriesAsync(page, 100_001);

                await Expect(requested)
                    .ToContainTextAsync("recently-requested: Requested in Seerr on 2024-05-26; protected until " +
                                        "2024-08-24 (90-day request window).");

                // The finding never names the requester; only the display-only requests block does.
                await Expect(requested.GetByText(new Regex("^recently-requested:")))
                    .Not
                    .ToContainTextAsync("Synthetic Requester");

                await Expect(requested.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync(new Regex(@"^Last requested \S+ by Synthetic Requester B; 1 request\.$"));

                var warning = page
                    .GetByTestId("tv-ranking-latest-run")
                    .GetByTestId("ranking-run-warning")
                    .Filter(new()
                    {
                        HasText = "Seerr: Some Seerr TV requests conflict",
                    });

                await warning
                    .GetByText("Seerr: Some Seerr TV requests conflict")
                    .ClickAsync();

                await Expect(warning)
                    .ToContainTextAsync("Moss Archive (2018)");

                await Expect(warning)
                    .ToContainTextAsync("Velvet Signal (2018)");

                await Expect(warning)
                    .Not
                    .ToContainTextAsync("Cobalt Observatory");
            });

    /// <summary>
    ///     With the TV rule on and Seerr failing, the next run leaves every series unverifiable for requests, and a
    ///     confirmed delete is refused and audited as refused.
    /// </summary>
    [Fact]
    public Task TvRequestRule_WithSeerrFailing_BlocksEverySeriesAndRefusesDeletion() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRankingSettings,
            async (session, host) =>
            {
                var page = session.Page;

                Assert
                    .IsType<FakeSeerrClient>(host.Services.GetRequiredService<ISeerrClient>())
                    .SetHistoryException(new HttpRequestException("Synthetic E2E failure: Seerr is unreachable."));

                var policyVersion = await EnableTvRequestRuleAsync(page);

                await session.GotoAsync(AppRoutes.TvRanking);
                await RunTvRankingFromThePageAsync(page, policyVersion);

                await Expect(page.GetByTestId("tv-ranking-latest-run"))
                    .ToContainTextAsync("Seerr: Synthetic E2E failure: Seerr is unreachable.");

                await using (var scope = host.Services.CreateAsyncScope())
                {
                    var overview = await scope
                        .ServiceProvider
                        .GetRequiredService<ITvRankingQueryService>()
                        .GetOverviewAsync();

                    Assert.Equal(9, overview.Snapshots.Count);

                    Assert.All(overview.Snapshots,
                        series =>
                        {
                            Assert.False(series.CanRecommend);
                            Assert.Contains(series.EligibilityFindings, finding => finding.Code == "requests-unavailable");
                        });
                }

                await Expect(await ExpandSeriesAsync(page, 100_002))
                    .ToContainTextAsync("requests-unavailable: Seerr request history is unavailable");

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

                await Expect(page.GetByText("Unable to delete Moss Archive (2018)"))
                    .ToBeVisibleAsync();

                await Expect(row)
                    .ToHaveCountAsync(1);

                Assert.Empty(Assert
                    .IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>())
                    .DeletedSeriesIds);

                await session.GotoAsync(AppRoutes.DeletionHistory);
                var history = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToHaveCountAsync(1);

                await Expect(Ui.CellsFor(history, "Outcome"))
                    .ToContainTextAsync("Refused");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task TvRequestRule_WithoutSeerr_WarnsThatEveryDeletionWillBeRefused(Viewport viewport) =>
        RunTvIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.TvRankingSettings,
            async (session, _) =>
            {
                var page = session.Page;
                var warning = page.GetByTestId("tv-seerr-not-configured-warning");
                var rule = page.GetByTestId("protect-recently-requested-series");

                await Expect(rule)
                    .Not
                    .ToBeCheckedAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);

                await rule.CheckAsync();

                await Expect(warning)
                    .ToHaveTextAsync("Every deletion will be refused until Seerr is configured.");

                await rule.UncheckAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);
            });

    /// <summary>Turns the TV request rule on from the settings page and returns the new TV policy version.</summary>
    private static async Task<int> EnableTvRequestRuleAsync(IPage page)
    {
        var chip = page.GetByTestId("tv-policy-version");

        await Expect(chip)
            .ToBeVisibleAsync();

        var text = await chip.InnerTextAsync();
        var version = int.Parse(Regex.Match(text, @"v(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);

        await Expect(page.GetByLabel("Request window (days)"))
            .ToHaveValueAsync("90");

        await page
            .GetByTestId("protect-recently-requested-series")
            .CheckAsync();

        await Ui
            .Button(page, "Save TV policy")
            .ClickAsync();

        await Expect(chip)
            .ToContainTextAsync($"v{version + 1}");

        return version + 1;
    }

    /// <summary>Clicks "Run ranking now" on the TV page and waits for the completed run under the given policy.</summary>
    private static async Task RunTvRankingFromThePageAsync(IPage page, int policyVersion)
    {
        var latestRun = page.GetByTestId("tv-ranking-latest-run");
        var run = Ui.Button(page, "Run ranking now");

        await Expect(run)
            .ToBeEnabledAsync();

        await run.ClickAsync();

        await Expect(latestRun)
            .ToContainTextAsync($"v{policyVersion}");

        await Expect(run)
            .ToBeEnabledAsync();

        await Expect(latestRun)
            .ToContainTextAsync("Completed");
    }

    /// <summary>
    ///     Design 06 D17: a deletion attempt with no recorded outcome excludes its series from both previews, which say
    ///     how many were excluded, and the series row says why. Nothing is withheld and no request reaches Sonarr.
    /// </summary>
    [Fact]
    public Task TvPreviews_ExcludeASeriesWhoseDeletionAttemptHasNoOutcome() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var first = (await GetRecommendationsAsync(host))[0];

                await using (var scope = host.Services.CreateAsyncScope())
                {
                    var clock = scope.ServiceProvider.GetRequiredService<Cleanarr.Domain.Time.IClock>();

                    await scope
                        .ServiceProvider
                        .GetRequiredService<IDeletionAuditStore>()
                        .AddAsync(new()
                        {
                            Id = Guid.NewGuid(),
                            MediaKind = DeletionMediaKind.Series,
                            ManagerId = first.SonarrId,
                            TvdbId = first.TvdbId,
                            Trigger = DeletionTrigger.SingleRow,
                            AttemptedUtc = clock.UtcNow.AddDays(-30),
                            Outcome = DeletionAuditOutcome.Pending,
                            DeleteRequestSent = true,
                        });
                }

                Assert.DoesNotContain(await GetRecommendationsAsync(host), item => item.SonarrId == first.SonarrId);

                await session.GotoAsync(AppRoutes.TvRanking);

                await Expect(page
                        .GetByTestId("tv-ranking-recommendation")
                        .GetByTestId("tv-preview-excluded-pending"))
                    .ToContainTextAsync("1 series has a deletion attempt with no recorded outcome; check them on /deletions.");

                var row = page
                    .GetByTestId("tv-ranking-snapshot-table")
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = page.Locator($"[aria-controls=\"tv-series-details-{first.SonarrId}\"]"),
                    });

                await Expect(row.GetByTestId("tv-series-changed"))
                    .ToHaveTextAsync("A deletion attempt has no recorded outcome; check /deletions.");

                await Expect(Ui.CellsFor(row, "Recommended"))
                    .ToHaveTextAsync("No");

                await page
                    .GetByTestId("tv-preview-toggle-seasons")
                    .ClickAsync();

                await Expect(page
                        .GetByTestId("tv-season-recommendation")
                        .GetByTestId("tv-preview-excluded-pending"))
                    .ToBeVisibleAsync();

                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                Assert.Empty(sonarr.DeletedSeriesIds);
            });

    /// <summary>
    ///     After a whole-series deletion the page reloads, so the season preview no longer counts the deleted series'
    ///     seasons and matches what the service now recommends.
    /// </summary>
    [Fact]
    public Task TvSeriesDeletion_RecalculatesTheSeasonPreviewWithoutTheDeletedSeries() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                page.Dialog += async (_, dialog) => await dialog.AcceptAsync();

                int target;

                await using (var scope = host.Services.CreateAsyncScope())
                {
                    var before = await scope
                        .ServiceProvider
                        .GetRequiredService<ITvRankingQueryService>()
                        .GetOverviewAsync();

                    Assert.True(before.SeasonRecommendations.IsAvailable, before.SeasonRecommendations.UnavailableReason);
                    target = before.SeasonRecommendations.Items[0].SonarrId;
                }

                var row = page
                    .GetByTestId("tv-ranking-snapshot-table")
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = page.Locator($"[aria-controls=\"tv-series-details-{target}\"]"),
                    });

                await row
                    .GetByTestId("delete-ranking-series")
                    .ClickAsync();

                await Expect(row)
                    .ToHaveCountAsync(0);

                TvSeasonStorageRecommendation after;

                await using (var scope = host.Services.CreateAsyncScope())
                {
                    after = (await scope
                            .ServiceProvider
                            .GetRequiredService<ITvRankingQueryService>()
                            .GetOverviewAsync(new HashSet<int> { target }))
                        .SeasonRecommendations;
                }

                Assert.DoesNotContain(after.Items, season => season.SonarrId == target);

                await page
                    .GetByTestId("tv-preview-toggle-seasons")
                    .ClickAsync();

                await Expect(page.GetByTestId("tv-season-recommendation-count"))
                    .ToContainTextAsync($"{after.Items.Count} selected season(s).");
            });

    /// <summary>
    ///     A DELETE that fails after it was sent may still have reached Sonarr, so the page reloads after it too, and both
    ///     previews then exclude the series (design 06 D17) and its row says why.
    /// </summary>
    [Fact]
    public Task TvSeriesDeletion_AFailedSentDeleteStillRefreshesThePreviews() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                page.Dialog += async (_, dialog) => await dialog.AcceptAsync();

                var first = (await GetRecommendationsAsync(host))[0];
                var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
                sonarr.DeleteException = new TimeoutException("Synthetic timeout after the request was sent.");

                var row = page
                    .GetByTestId("tv-ranking-snapshot-table")
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = page.Locator($"[aria-controls=\"tv-series-details-{first.SonarrId}\"]"),
                    });

                await Expect(Ui.CellsFor(row, "Recommended"))
                    .ToHaveTextAsync("#1");

                await row
                    .GetByTestId("delete-ranking-series")
                    .ClickAsync();

                await Expect(row.GetByTestId("tv-series-changed"))
                    .ToHaveTextAsync("Changed by a deletion since this ranking; sizes are out of date.");

                await Expect(Ui.CellsFor(row, "Recommended"))
                    .ToHaveTextAsync("No");

                await Expect(page
                        .GetByTestId("tv-ranking-recommendation")
                        .GetByTestId("tv-preview-excluded-changed"))
                    .ToBeVisibleAsync();

                Assert.Empty(sonarr.DeletedSeriesIds);
            });

    /// <summary>
    ///     Design 06 section 6.3: "Protect season" saves a Season rule for that season only, and a rule saved after the
    ///     ranking withholds both previews until TV ranking runs again.
    /// </summary>
    [Fact]
    public Task TvSeasonProtection_SavesASeasonRuleAndWithholdsBothPreviews() =>
        RunTvIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.TvRanking,
            async (session, host) =>
            {
                var page = session.Page;
                var details = await ExpandSeriesAsync(page, 100_001);
                var season = details.Locator("[data-testid=\"tv-season-row\"][data-season=\"1\"]");

                await season
                    .GetByTestId("tv-season-row-toggle")
                    .ClickAsync();

                var protect = details.GetByTestId("protect-ranking-season");

                await Expect(protect)
                    .ToHaveTextAsync("Protect season");

                // The host clock is frozen at the ranking's instant, and a rule saved at that instant does not postdate it.
                Assert
                    .IsType<ScenarioClock>(host.Services.GetRequiredService<Cleanarr.Domain.Time.IClock>())
                    .Advance(TimeSpan.FromMinutes(1));

                await protect.ClickAsync();

                await Expect(protect)
                    .ToHaveTextAsync("Season protected");

                await Expect(protect)
                    .ToBeDisabledAsync();

                await Expect(page.GetByTestId("tv-ranking-recommendation"))
                    .ToContainTextAsync("TV protections changed");

                await page
                    .GetByTestId("tv-preview-toggle-seasons")
                    .ClickAsync();

                await Expect(page.GetByTestId("tv-season-recommendation-unavailable"))
                    .ToContainTextAsync("TV protections changed");

                await using var scope = host.Services.CreateAsyncScope();

                var rule = Assert.Single(await scope
                        .ServiceProvider
                        .GetRequiredService<ITvRankingSettingsService>()
                        .GetActiveProtectionRulesAsync(),
                    r => r.Kind == TvProtectionKind.Season);

                Assert.Equal(1, rule.SeasonNumber);
                Assert.Contains("season 1", rule.DisplayLabel, StringComparison.Ordinal);

                await session.GotoAsync(AppRoutes.TvRankingSettings);

                await Expect(page.GetByTestId("tv-protection-rules-table"))
                    .ToContainTextAsync("season 1");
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
