using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Cleanarr.Application.Requests;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.Radarr;
using Cleanarr.Seerr;
using Cleanarr.Seerr.Models;
using Cleanarr.Tautulli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Coverage for every interaction that changes persisted state: saving a new immutable scoring-policy
///     version, editing rule weights, and adding, editing, or deactivating protection rules, plus the
///     manual ranking run. Each test starts its own freshly seeded host with its own temporary database,
///     so these tests never observe each other's writes, need no reset step, and can run in any order.
/// </summary>
[Collection(Collections.Isolated)]
public sealed class IsolatedStateChangeTests(IsolatedHostFixture fixture) : E2ETestBase
{
    private const string PolicyVersionPattern = @"Current version: v(\d+)";

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SavePolicy_CreatesANewVersionAndReloadsThePersistedValues(Viewport viewport) =>
        RunIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;
                var originalVersion = await ReadPolicyVersionAsync(page);

                await Ui.FillFieldAsync(page.GetByLabel("Post-release grace period (days)"), "21");
                await Ui.FillFieldAsync(page.GetByLabel("Free-space buffer (GB)"), "250");
                await Ui.FillFieldAsync(page.GetByLabel("Request window (days)"), "45");

                await page
                    .GetByLabel("Protect movies on enabled Radarr import lists")
                    .UncheckAsync();

                var weight = page
                    .GetByTestId("scoring-rules-table")
                    .Locator("td[data-label=\"Weight\"] input")
                    .First;

                await Ui.FillFieldAsync(weight, "2.5");

                await Ui
                    .Button(page, "Save policy")
                    .ClickAsync();

                // Saving always creates a new immutable version so historic snapshots stay traceable.
                await Expect(PolicyVersionChip(page))
                    .ToContainTextAsync($"Current version: v{originalVersion + 1}");

                // Reload from persistence rather than trusting the in-memory edit model.
                await session.GotoAsync(AppRoutes.RankingSettings);

                await Expect(page.GetByLabel("Post-release grace period (days)"))
                    .ToHaveValueAsync("21");

                await Expect(page.GetByLabel("Free-space buffer (GB)"))
                    .ToHaveValueAsync("250");

                await Expect(page.GetByLabel("Request window (days)"))
                    .ToHaveValueAsync("45");

                await Expect(page.GetByLabel("Protect movies on enabled Radarr import lists"))
                    .Not
                    .ToBeCheckedAsync();

                await Expect(page
                        .GetByTestId("scoring-rules-table")
                        .Locator("td[data-label=\"Weight\"] input")
                        .First)
                    .ToHaveValueAsync("2.5");

                await Expect(PolicyVersionChip(page))
                    .ToContainTextAsync($"Current version: v{originalVersion + 1}");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SavePolicy_ClampsADurationBelowItsAllowedMinimum(Viewport viewport) =>
        RunIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;
                var lookback = page.GetByLabel("Watch lookback window (days)");

                await Ui.FillFieldAsync(lookback, "-5", committedValue: "1");

                // The watch lookback window must stay at least one day: a negative window would silently
                // make every title look unwatched.
                await Expect(lookback)
                    .ToHaveValueAsync("1");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task ProtectionRules_CanBeAddedEditedAndDeactivated(Viewport viewport) =>
        RunIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;
                var table = page.GetByTestId("protection-rules-table");

                await Expect(table)
                    .ToContainTextAsync("No active protection rules.");

                await Ui.FillFieldAsync(page.GetByLabel("External ID"), "424242");
                await Ui.FillFieldAsync(page.GetByLabel("Display label"), "Synthetic protected title");

                await Ui
                    .Button(page, "Add rule")
                    .ClickAsync();

                await Expect(table)
                    .ToContainTextAsync("Synthetic protected title");

                await Expect(Ui.CellsFor(table, "External ID"))
                    .ToHaveCountAsync(1);

                await page
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Edit rule Synthetic protected title",
                            Exact = true,
                        })
                    .ClickAsync();

                var form = page.GetByTestId("protection-rule-form");

                await Expect(form)
                    .ToContainTextAsync("Edit rule");

                await Expect(page.GetByLabel("External ID"))
                    .ToHaveValueAsync("424242");

                await Ui.FillFieldAsync(page.GetByLabel("Display label"), "Synthetic protected title (renamed)");

                await Ui
                    .Button(page, "Update rule")
                    .ClickAsync();

                await Expect(table)
                    .ToContainTextAsync("Synthetic protected title (renamed)");

                await Expect(Ui.CellsFor(table, "External ID"))
                    .ToHaveCountAsync(1);

                await page
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Deactivate rule Synthetic protected title (renamed)",
                            Exact = true,
                        })
                    .ClickAsync();

                // Deactivating only removes the veto; it never deletes anything from Radarr or the library.
                await Expect(table)
                    .ToContainTextAsync("No active protection rules.");

                await Expect(Ui.CellsFor(table, "External ID"))
                    .ToHaveCountAsync(0);
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task ProtectionRules_RejectAnExternalIdThatIsNotAPositiveWholeNumber(Viewport viewport) =>
        RunIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;

                await Ui.FillFieldAsync(page.GetByLabel("External ID"), "not-a-number");
                await Ui.FillFieldAsync(page.GetByLabel("Display label"), "Invalid synthetic rule");

                await Ui
                    .Button(page, "Add rule")
                    .ClickAsync();

                var form = page.GetByTestId("protection-rule-form");

                await Expect(form)
                    .ToContainTextAsync("External ID must be a positive whole-number");

                var table = page.GetByTestId("protection-rules-table");

                await Expect(table)
                    .ToContainTextAsync("No active protection rules.");
            });

    [Fact]
    public Task Ranking_CanProtectMovieAndDirectorFromExpandedDetails() =>
        RunIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var details = await Ui.ExpandRankingRowAsync(page, 100_002);

                await details
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Protect movie",
                            Exact = true,
                        })
                    .ClickAsync();

                await details
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Protect director Director for Silent Foundry",
                            Exact = true,
                        })
                    .ClickAsync();

                await Ui.NavigateAsync(page, "Settings", AppRoutes.Settings, "Movie ranking settings");

                var protectionTable = page.GetByTestId("protection-rules-table");

                await Expect(protectionTable)
                    .ToContainTextAsync("Silent Foundry (2020)");

                await Expect(protectionTable)
                    .ToContainTextAsync("Director for Silent Foundry");

                await Expect(protectionTable)
                    .ToContainTextAsync("Director");
            });

    [Fact]
    public Task Ranking_ProtectingARecommendedMovie_RebuildsRecommendationsWithoutIt() =>
        RunIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;

                var recommended = Ui.CellsFor(page
                        .GetByTestId("ranking-snapshot-table")
                        .Locator("tr")
                        .Filter(new()
                        {
                            Has = Ui.RankingRowToggle(page, 100_002),
                        }),
                    "Recommended");

                await Expect(recommended)
                    .ToContainTextAsync("#1");

                var details = await Ui.ExpandRankingRowAsync(page, 100_002);

                await details
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Protect movie",
                            Exact = true,
                        })
                    .ClickAsync();

                await Expect(recommended)
                    .ToHaveTextAsync("No");

                await Expect(details
                        .GetByRole(AriaRole.Button,
                            new()
                            {
                                Name = "Movie protected",
                                Exact = true,
                            }))
                    .ToBeDisabledAsync();
            });

    [Fact]
    public Task Ranking_SavingANewPolicy_WithholdsRecommendationsUntilRankingRunsAgain() =>
        RunIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;
                var originalVersion = await ReadPolicyVersionAsync(page);

                await Ui
                    .Button(page, "Save policy")
                    .ClickAsync();

                await Expect(PolicyVersionChip(page))
                    .ToContainTextAsync($"Current version: v{originalVersion + 1}");

                await session.GotoAsync(AppRoutes.Ranking);

                await Expect(page.GetByTestId("ranking-recommendations-withheld"))
                    .ToContainTextAsync("The movie scoring policy changed after the latest ranking.");

                await Expect(Ui.Button(page, "Delete recommendations"))
                    .ToHaveCountAsync(0);
            });

    [Fact]
    public Task Ranking_DoubleClickingDelete_AsksOnceAndDeletesOnce() =>
        RunIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var confirmations = 0;

                page.Dialog += async (_, dialog) =>
                {
                    Interlocked.Increment(ref confirmations);
                    await dialog.AcceptAsync();
                };

                await page
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Delete Silent Foundry (2020) from Radarr and delete its files",
                            Exact = true,
                        })
                    .DblClickAsync();

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(table)
                    .Not
                    .ToContainTextAsync("Silent Foundry");

                await session.GotoAsync(AppRoutes.DeletionHistory);

                await Expect(Ui.CellsFor(page.GetByTestId("deletion-audit-table"), "Target"))
                    .ToHaveCountAsync(1);

                Assert.Equal(1, confirmations);
            });

    [Fact]
    public Task Ranking_CanExplicitlyDeleteMovieAndFilesFromRadarr() =>
        RunIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var confirmationSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                page.Dialog += async (_, dialog) =>
                {
                    Assert.Equal(DialogType.Confirm, dialog.Type);
                    Assert.Contains("removes the Radarr record and all media files", dialog.Message);
                    confirmationSeen.SetResult();
                    await dialog.AcceptAsync();
                };

                await page
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Delete Silent Foundry (2020) from Radarr and delete its files",
                            Exact = true,
                        })
                    .ClickAsync();

                await confirmationSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(6);

                await Expect(table)
                    .Not
                    .ToContainTextAsync("Silent Foundry");

                await AssertOnlyDeletionAuditedAsync(session, "Silent Foundry", "Single row");
            });

    /// <summary>
    ///     A deleted movie keeps its snapshot until the next ranking run. After a fresh page load, which has no
    ///     page-session exclusion, the preview still leaves it out (design 06 D17 applied to movies) and marks its row.
    ///     It was the only rankable movie, so nothing is selected and no bulk delete is offered.
    /// </summary>
    [Fact]
    public Task Ranking_AfterAReload_DoesNotRecommendADeletedMovieAgain() =>
        RunIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var deleteConfirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                page.Dialog += async (_, dialog) =>
                {
                    deleteConfirmed.TrySetResult();
                    await dialog.AcceptAsync();
                };

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(Row(table, "Silent Foundry"), "Recommended"))
                    .ToContainTextAsync("#1");

                await page
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Delete Silent Foundry (2020) from Radarr and delete its files",
                            Exact = true,
                        })
                    .ClickAsync();

                await deleteConfirmed.Task.WaitAsync(TimeSpan.FromSeconds(10));

                await Expect(table)
                    .Not
                    .ToContainTextAsync("Silent Foundry");

                await session.GotoAsync(AppRoutes.Ranking);

                var row = Row(table, "Silent Foundry");

                await Expect(row.GetByTestId("ranking-row-changed"))
                    .ToHaveTextAsync("Changed by a deletion since this ranking; not recommended again.");

                await Expect(Ui.CellsFor(row, "Recommended"))
                    .ToHaveTextAsync("No");

                await Expect(page.GetByTestId("movie-preview-excluded-changed"))
                    .ToContainTextAsync("1 movie changed by deletions since this ranking is excluded");

                await Expect(page.GetByText("0 selected candidate(s)"))
                    .ToBeVisibleAsync();

                await Expect(table.GetByTestId("ranking-row-rank"))
                    .ToHaveCountAsync(0);

                await Expect(Ui.Button(page, "Delete recommendations"))
                    .ToHaveCountAsync(0);

                await AssertOnlyDeletionAuditedAsync(session, "Silent Foundry", "Single row");
            });

    private static ILocator Row(ILocator table, string title) =>
        table
            .Locator("tbody tr")
            .Filter(new()
            {
                HasText = title,
            })
            .First;

    [Fact]
    public Task Ranking_CanDeleteRecommendationsThroughSelectedRank() =>
        RunIsolatedAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var confirmationSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                page.Dialog += async (_, dialog) =>
                {
                    Assert.Equal(DialogType.Confirm, dialog.Type);
                    Assert.Contains("ranks 1 through 1 (Silent Foundry (2020))", dialog.Message);
                    Assert.Contains("all media files", dialog.Message);
                    confirmationSeen.SetResult();
                    await dialog.AcceptAsync();
                };

                await Ui.FillFieldAsync(page.GetByLabel("Delete through rank"), "1");

                await Ui
                    .Button(page, "Delete recommendations")
                    .ClickAsync();

                await confirmationSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(6);

                await Expect(table)
                    .Not
                    .ToContainTextAsync("Silent Foundry");

                await AssertOnlyDeletionAuditedAsync(session, "Silent Foundry", "Bulk");
            });

    /// <summary>
    ///     Design 03 section 6.7: turning the request rule on is a new policy version, recommendations are withheld until
    ///     the next run, and that run protects the movie requested 10 days earlier, with a dated finding and no requester,
    ///     while the movie requested 400 days earlier stays rankable and recommended.
    /// </summary>
    [Fact]
    public Task RequestRule_WithholdsRecommendationsUntilTheNextRunThenProtectsTheRecentRequest() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.RankingSettings,
            async (session, host) =>
            {
                var page = session.Page;

                await Expect(page.GetByLabel("Request window (days)"))
                    .ToHaveValueAsync("90");

                var policyVersion = await EnableMovieRequestRuleAsync(page);

                // Seerr is configured on this host, so there is nothing to warn about.
                await Expect(page.GetByTestId("seerr-not-configured-warning"))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.RankingSettings);

                await Expect(page.GetByLabel("Protect movies requested in Seerr"))
                    .ToBeCheckedAsync();

                await session.GotoAsync(AppRoutes.Ranking);

                await Expect(page.GetByTestId("ranking-recommendations-withheld"))
                    .ToContainTextAsync("The movie scoring policy changed after the latest ranking.");

                await RunMovieRankingFromThePageAsync(page, host, policyVersion);

                await Expect(page.GetByTestId("ranking-recommendations-withheld"))
                    .ToHaveCountAsync(0);

                var requested = await Ui.ExpandRankingRowAsync(page, 100_001);

                await Expect(requested)
                    .ToContainTextAsync("RecentlyRequested: Requested in Seerr on 2024-06-05; protected until " +
                                        "2024-09-03 (90-day request window).");

                // The finding never names the requester; only the display-only requests block does.
                await Expect(requested.GetByText(new Regex("^RecentlyRequested:")))
                    .Not
                    .ToContainTextAsync("Synthetic Requester");

                await Expect(requested.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync(new Regex(@"^Last requested \S+ by Synthetic Requester A; 1 request\.$"));

                var table = page.GetByTestId("ranking-snapshot-table");

                var longAgo = table
                    .Locator("tr")
                    .Filter(new()
                    {
                        Has = Ui.RankingRowToggle(page, 100_002),
                    });

                await Expect(Ui.CellsFor(longAgo, "Status"))
                    .ToHaveTextAsync("Rankable");

                await Expect(Ui.CellsFor(longAgo, "Recommended"))
                    .ToContainTextAsync("#1");
            });

    /// <summary>
    ///     Requester names live only in the in-memory directory, which a restart empties. With the directory holding no
    ///     entry for the shown run, the details keep the persisted date and count and say when the requester returns.
    /// </summary>
    [Fact]
    public Task RequesterDirectory_WithoutTheShownRun_SaysRequesterReturnsAfterTheNextRun() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Ranking,
            async (session, host) =>
            {
                var page = session.Page;

                var before = await Ui.ExpandRankingRowAsync(page, 100_001);

                await Expect(before.GetByTestId("seerr-request-details"))
                    .ToContainTextAsync("by Synthetic Requester A");

                // The state a restart leaves: the directory no longer holds the run the page shows.
                host
                    .Services
                    .GetRequiredService<ISeerrRequesterDirectory>()
                    .Replace(SeerrRequestLibrary.Movies, Guid.NewGuid(), []);

                await session.GotoAsync(AppRoutes.Ranking);

                var after = await Ui.ExpandRankingRowAsync(page, 100_001);

                await Expect(after.GetByTestId("seerr-request-details"))
                    .ToHaveTextAsync(new Regex(
                        @"^Last requested \S+; 1 request\. Requester shown after the next ranking run\.$"));

                await Expect(after)
                    .Not
                    .ToContainTextAsync("Synthetic Requester");
            });

    /// <summary>
    ///     With the rule on and Seerr failing, the next run protects every candidate for missing data, and a confirmed
    ///     delete is refused and audited as refused.
    /// </summary>
    [Fact]
    public Task RequestRule_WithSeerrFailing_ProtectsEveryCandidateAndRefusesDeletion() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.RankingSettings,
            async (session, host) =>
            {
                var page = session.Page;

                Assert
                    .IsType<FakeSeerrClient>(host.Services.GetRequiredService<ISeerrClient>())
                    .SetHistoryException(new HttpRequestException("Synthetic E2E failure: Seerr is unreachable."));

                var policyVersion = await EnableMovieRequestRuleAsync(page);

                await session.GotoAsync(AppRoutes.Ranking);
                await RunMovieRankingFromThePageAsync(page, host, policyVersion);

                await Expect(page.GetByTestId("ranking-latest-run"))
                    .ToContainTextAsync("Seerr: Synthetic E2E failure: Seerr is unreachable.");

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(7);

                var statuses = await Ui.ReadCellTextsAsync(Ui.CellsFor(table, "Status"));
                Assert.All(statuses, status => Assert.Contains(status, new[] { "Protected", "Ineligible" }));

                var details = await Ui.ExpandRankingRowAsync(page, 100_002);

                await Expect(details)
                    .ToContainTextAsync("MissingRequiredData: Seerr request history is unavailable or incomplete");

                page.Dialog += async (_, dialog) => await dialog.AcceptAsync();

                await page
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Delete Silent Foundry (2020) from Radarr and delete its files",
                            Exact = true,
                        })
                    .ClickAsync();

                await Expect(page.GetByText("Unable to delete Silent Foundry (2020)"))
                    .ToBeVisibleAsync();

                await Expect(table)
                    .ToContainTextAsync("Silent Foundry");

                Assert.Empty(Assert
                    .IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>())
                    .DeletedMovieIds);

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
    public Task RequestRule_WithoutSeerr_WarnsThatEveryDeletionWillBeRefused(Viewport viewport) =>
        RunIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;
                var warning = page.GetByTestId("seerr-not-configured-warning");
                var rule = page.GetByLabel("Protect movies requested in Seerr");

                await Expect(rule)
                    .Not
                    .ToBeCheckedAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);

                // The warning follows the switch before anything is saved.
                await rule.CheckAsync();

                await Expect(warning)
                    .ToHaveTextAsync("Every deletion will be refused until Seerr is configured.");

                await rule.UncheckAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);
            });

    /// <summary>
    ///     Design 09 §10: the requester rule is in the rule list, off by default, beside a minimum request age of 30
    ///     days. With Seerr unconfigured, turning it on warns before anything is saved.
    /// </summary>
    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task RequesterRule_WithoutSeerr_WarnsThatEveryMovieWillHaveInsufficientData(Viewport viewport) =>
        RunIsolatedAsync(E2EScenario.Empty,
            viewport,
            AppRoutes.RankingSettings,
            async session =>
            {
                var page = session.Page;
                var warning = page.GetByTestId("requester-watch-seerr-warning");
                var rule = page.GetByLabel("Enable Requester has not watched");

                await Expect(page.GetByLabel("Minimum request age (days)"))
                    .ToHaveValueAsync("30");

                await Expect(rule)
                    .Not
                    .ToBeCheckedAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);

                await rule.CheckAsync();

                await Expect(warning)
                    .ToHaveTextAsync("Seerr is not configured, so every movie will have insufficient data while this " +
                                     "rule is on.");

                await rule.UncheckAsync();

                await Expect(warning)
                    .ToHaveCountAsync(0);
            });

    /// <summary>
    ///     Design 09 §5 and §10, with synthetic users only: Silent Foundry has a requester who never played it and one
    ///     whose request predates the lookback window, so the rule contributes half its weight with fixed texts that name
    ///     nobody. <c>/status</c> then reports that the key can read users' Plex accounts.
    /// </summary>
    [Fact]
    public Task RequesterRule_ScoresAnUnplayedRequest_WithAFixedExplanation() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.Status,
            async (session, host) =>
            {
                var page = session.Page;

                // The rule is off, so the Seerr card shows no permission line.
                await Expect(page.GetByTestId("service-status-seerr"))
                    .ToContainTextAsync("API key can view all requests");

                await Expect(page.GetByTestId("service-status-seerr-note"))
                    .ToHaveCountAsync(0);

                var seerr = Assert.IsType<FakeSeerrClient>(host.Services.GetRequiredService<ISeerrClient>());
                var tautulli = Assert.IsType<FakeTautulliClient>(host.Services.GetRequiredService<ITautulliClient>());

                // Requester B asked for Silent Foundry 60 days ago; the email-shaped requester's request is 400 days old.
                seerr.AddRequest(new(90_001,
                    SeerrMediaKind.Movie,
                    100_002,
                    null,
                    SeerrRequestState.Approved,
                    false,
                    false,
                    host.Services.GetRequiredService<Cleanarr.Domain.Time.IClock>().UtcNow.AddDays(-60),
                    7_002,
                    "Synthetic Requester B"));

                seerr.SetUsers([
                    new(7_002, SeerrUserKind.Plex, 990_002),
                    new(7_003, SeerrUserKind.Plex, 990_003),
                ]);

                tautulli.Users = [new(990_002, true), new(990_003, true)];

                await session.GotoAsync(AppRoutes.RankingSettings);
                var originalVersion = await ReadPolicyVersionAsync(page);

                await page
                    .GetByLabel("Enable Requester has not watched")
                    .CheckAsync();

                await Ui
                    .Button(page, "Save policy")
                    .ClickAsync();

                await Expect(PolicyVersionChip(page))
                    .ToContainTextAsync($"Current version: v{originalVersion + 1}");

                await Expect(page.GetByTestId("requester-watch-seerr-warning"))
                    .ToHaveCountAsync(0);

                await session.GotoAsync(AppRoutes.Status);

                await Expect(page.GetByTestId("service-status-seerr-note"))
                    .ToHaveTextAsync("Can read users' Plex accounts: yes");

                await session.GotoAsync(AppRoutes.Ranking);
                await RunMovieRankingFromThePageAsync(page, host, originalVersion + 1);

                var details = await Ui.ExpandRankingRowAsync(page, 100_002);

                var row = details
                    .Locator("tr")
                    .Filter(new()
                    {
                        HasText = "Requester has not watched",
                    });

                await Expect(row)
                    .ToContainTextAsync("0.50");

                await Expect(row)
                    .ToContainTextAsync(RequesterWatchExplanation);

                await Expect(details)
                    .Not
                    .ToContainTextAsync("990002");

                await Expect(row)
                    .Not
                    .ToContainTextAsync("Synthetic Requester");
            });

    /// <summary>
    ///     Design 09 §6.3: a Seerr key that cannot read users' Plex accounts is a <c>SeerrUsers</c> failure with fixed
    ///     text, and the warning lists exactly the requested movies, whose requester summaries it left unavailable.
    /// </summary>
    [Fact]
    public Task RequesterRule_SeerrUserListFailure_ListsTheRequestedMovies() =>
        RunIsolatedWithHostAsync(E2EScenario.Populated,
            Viewport.Desktop,
            AppRoutes.RankingSettings,
            async (session, host) =>
            {
                var page = session.Page;
                var seerr = Assert.IsType<FakeSeerrClient>(host.Services.GetRequiredService<ISeerrClient>());
                var tautulli = Assert.IsType<FakeTautulliClient>(host.Services.GetRequiredService<ITautulliClient>());

                seerr.SetUsersException(new InvalidDataException(SeerrMessages.CannotReadUserPlexAccounts));
                tautulli.Users = [new(990_002, true)];

                var originalVersion = await ReadPolicyVersionAsync(page);

                await page
                    .GetByLabel("Enable Requester has not watched")
                    .CheckAsync();

                await Ui
                    .Button(page, "Save policy")
                    .ClickAsync();

                await Expect(PolicyVersionChip(page))
                    .ToContainTextAsync($"Current version: v{originalVersion + 1}");

                await session.GotoAsync(AppRoutes.Ranking);
                await RunMovieRankingFromThePageAsync(page, host, originalVersion + 1);

                var warning = page
                    .GetByTestId("ranking-run-warning")
                    .Filter(new()
                    {
                        HasText = "SeerrUsers: Seerr API key cannot read users' Plex accounts; it needs the Admin or " +
                                  "Manage Users permission.",
                    });

                await Expect(warning)
                    .ToHaveCountAsync(1);

                await warning
                    .GetByText("SeerrUsers:")
                    .ClickAsync();

                // The Populated scenario requests Harbor Signal and Silent Foundry, and nothing else: exactly those two
                // movies are listed, in label order.
                await Expect(warning.Locator(".mud-expand-panel-content .mud-typography-body2"))
                    .ToHaveTextAsync(["Harbor Signal (2021)", "Silent Foundry (2020)"]);
            });

    private const string RequesterWatchExplanation =
        "Some requesters have not played this in the lookback window. A request predates the lookback window, so is " +
        "treated as having watched for scoring.";

    /// <summary>
    ///     Drives a real ranking run end to end. Desktop only: the run is viewport-independent and takes
    ///     roughly a minute against the intentionally slow scenario clients, so running it twice would only
    ///     add wall-clock time.
    /// </summary>
    [Theory]
    [InlineData(Viewport.Desktop)]
    public Task ManualRun_ReportsProgressAndPersistsTheCompletedRun(Viewport viewport) =>
        RunIsolatedAsync(E2EScenario.Loading,
            viewport,
            AppRoutes.Ranking,
            async session =>
            {
                var page = session.Page;
                var latestRun = page.GetByTestId("ranking-latest-run");

                await Expect(latestRun)
                    .ToContainTextAsync("No ranking run has completed yet.");

                var runButton = Ui.Button(page, "Run ranking now");

                await Expect(runButton)
                    .ToBeEnabledAsync();

                await runButton.ClickAsync();

                // The scenario's integration clients are deliberately slow, so the in-progress state is
                // observable without any sleep in the test.
                await Expect(runButton)
                    .ToBeDisabledAsync();

                await Expect(Ui.ProgressIndicator(page)
                        .First)
                    .ToBeVisibleAsync();

                await page.ReloadAsync();

                await Expect(page.GetByTestId("ranking-progress"))
                    .ToContainTextAsync("Phase");

                await Expect(runButton)
                    .ToBeEnabledAsync(new()
                    {
                        Timeout = 300_000,
                    });

                await Expect(latestRun)
                    .ToContainTextAsync("Completed");

                await Expect(latestRun)
                    .ToContainTextAsync("Policy version");

                var table = page.GetByTestId("ranking-snapshot-table");

                await Expect(Ui.CellsFor(table, "Movie"))
                    .ToHaveCountAsync(3);
            });

    private static ILocator PolicyVersionChip(IPage page) =>
        page.GetByTestId("movie-policy-version");

    private static async Task<int> ReadPolicyVersionAsync(IPage page)
    {
        var chip = PolicyVersionChip(page);

        await Expect(chip)
            .ToBeVisibleAsync();

        var text = await chip.InnerTextAsync();
        var match = Regex.Match(text, PolicyVersionPattern);

        if (!match.Success)
            throw new InvalidOperationException($"Could not read the current policy version from '{text}'.");

        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>Opens the deletion history, which must hold one deleted entry for the confirmed action.</summary>
    private static async Task AssertOnlyDeletionAuditedAsync(PageSession session, string title, string action)
    {
        await session.GotoAsync(AppRoutes.DeletionHistory);

        var table = session.Page.GetByTestId("deletion-audit-table");

        await Expect(Ui.CellsFor(table, "Media"))
            .ToHaveCountAsync(1);

        await Expect(Ui.CellsFor(table, "Media"))
            .ToContainTextAsync(title);

        await Expect(Ui.CellsFor(table, "Action"))
            .ToContainTextAsync(action);

        await Expect(Ui.CellsFor(table, "Ranking"))
            .ToContainTextAsync("Score");

        await Expect(Ui.CellsFor(table, "Outcome"))
            .ToContainTextAsync("Deleted");
    }

    /// <summary>
    ///     Clicks "Run ranking now" and waits for the completed run. Movie runs are ordered by start time alone, so the
    ///     host clock moves past the seeded run's frozen instant first; otherwise the two runs tie.
    /// </summary>
    private static async Task RunMovieRankingFromThePageAsync(IPage page, CleanarrE2EHost host, int policyVersion)
    {
        Assert
            .IsType<ScenarioClock>(host.Services.GetRequiredService<Cleanarr.Domain.Time.IClock>())
            .Advance(TimeSpan.FromMinutes(1));

        var latestRun = page.GetByTestId("ranking-latest-run");
        var runButton = Ui.Button(page, "Run ranking now");

        await Expect(runButton)
            .ToBeEnabledAsync();

        await runButton.ClickAsync();

        // The seeded run used the previous policy version, so this text appears only for the new run.
        await Expect(latestRun)
            .ToContainTextAsync($"v{policyVersion}");

        await Expect(runButton)
            .ToBeEnabledAsync();

        await Expect(latestRun)
            .ToContainTextAsync("Completed");
    }

    /// <summary>Turns the movie request rule on from the settings page and returns the new policy version.</summary>
    private static async Task<int> EnableMovieRequestRuleAsync(IPage page)
    {
        var originalVersion = await ReadPolicyVersionAsync(page);
        var rule = page.GetByLabel("Protect movies requested in Seerr");

        await Expect(rule)
            .Not
            .ToBeCheckedAsync();

        await rule.CheckAsync();

        await Ui
            .Button(page, "Save policy")
            .ClickAsync();

        await Expect(PolicyVersionChip(page))
            .ToContainTextAsync($"Current version: v{originalVersion + 1}");

        return originalVersion + 1;
    }

    private async Task RunIsolatedAsync(
        E2EScenario scenario,
        Viewport viewport,
        string route,
        Func<PageSession, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(scenario);
        await RunAsync(fixture.Browser, host.Host, viewport, route, body, testName);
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
}
