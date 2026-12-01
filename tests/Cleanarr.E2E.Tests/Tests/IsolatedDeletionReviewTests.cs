using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Cleanarr.Application.Deletion;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     The Needs review section on <c>/deletions</c> and the layout banner that points to it. Each test seeds its
///     unresolved audit entries straight into its own host's store, so no other test ever sees the banner.
/// </summary>
[Collection(Collections.Isolated)]
public sealed class IsolatedDeletionReviewTests(IsolatedHostFixture fixture) : E2ETestBase
{
    private const string MovieTitle = "Silent Foundry";
    private const string SeriesTitle = "Synthetic Vanished Series";

    // Radarr #100002 is Silent Foundry in the Populated scenario; Sonarr #990001 exists in no scenario.
    private const int MovieId = 100_002;
    private const int MissingSeriesId = 990_001;

    [Fact]
    public Task NeedsReview_RefreshButtonAlsoRefreshesTheBanner() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.DeletionHistory,
            _ => Task.CompletedTask,
            async (session, host) =>
            {
                var page = session.Page;

                await Expect(page.GetByTestId("deletion-audit-table"))
                    .ToBeVisibleAsync();

                await Expect(Banner(page))
                    .ToHaveCountAsync(0);

                // Another tab, or an attempt elsewhere, leaves an unresolved entry while this page is open.
                await SeedPendingMovieAsync(host);

                await page
                    .GetByRole(AriaRole.Button,
                        new()
                        {
                            Name = "Refresh",
                        })
                    .ClickAsync();

                await Expect(page.GetByTestId("needs-review-entry"))
                    .ToHaveCountAsync(1);

                await Expect(Banner(page))
                    .ToContainTextAsync("1 deletion attempt needs review.");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task NeedsReview_ListsUnresolvedAttemptsAndRaisesTheBanner(Viewport viewport) =>
        RunWithHostAsync(viewport,
            AppRoutes.Home,
            async host =>
            {
                await SeedPendingMovieAsync(host);
                await SeedFailedSeriesAsync(host);
            },
            async (session, _) =>
            {
                var page = session.Page;
                var banner = Banner(page);

                await Expect(banner)
                    .ToContainTextAsync("2 deletion attempts need review.");

                await banner
                    .GetByRole(AriaRole.Link,
                        new()
                        {
                            Name = "Review them",
                        })
                    .ClickAsync();

                await Expect(page)
                    .ToHaveURLAsync(new Regex("/deletions#needs-review$"));

                var section = page.GetByTestId("needs-review");
                var entries = section.GetByTestId("needs-review-entry");

                await Expect(entries)
                    .ToHaveCountAsync(2);

                // Oldest first: the failed series attempt was two days ago, the pending movie three hours ago.
                var series = entries.Nth(0);
                var movie = entries.Nth(1);

                await Expect(series)
                    .ToContainTextAsync(SeriesTitle);

                await Expect(series)
                    .ToContainTextAsync($"Sonarr #{MissingSeriesId} · TVDb {MissingSeriesId} · Bulk");

                await Expect(series)
                    .ToContainTextAsync("(2 days ago)");

                await Expect(series)
                    .ToContainTextAsync(
                        "A request timed out after the deletion was sent, so it may have been applied.");

                await Expect(series.GetByTestId("needs-review-hint"))
                    .ToHaveTextAsync("Hint: Sonarr no longer has this record.");

                await Expect(movie)
                    .ToContainTextAsync(MovieTitle);

                await Expect(movie)
                    .ToContainTextAsync($"Radarr #{MovieId} · TMDb {MovieId} · Single row");

                await Expect(movie)
                    .ToContainTextAsync("Outcome unknown");

                await Expect(movie)
                    .ToContainTextAsync("(3 hours ago)");

                await Expect(movie)
                    .ToContainTextAsync(
                        "The deletion was sent or about to be sent, and its outcome was never recorded.");

                await Expect(movie.GetByTestId("needs-review-hint"))
                    .ToHaveTextAsync("Hint: Radarr still has this movie.");

                foreach (var action in new[] { "Confirm deleted", "Confirm partly deleted", "Confirm not deleted" })
                    await Expect(movie.GetByRole(AriaRole.Button,
                            new()
                            {
                                Name = action,
                                Exact = true,
                            }))
                        .ToBeEnabledAsync();

                // The banner shows on the deletion history page too, until every attempt is reviewed.
                await Expect(banner)
                    .ToContainTextAsync("2 deletion attempts need review.");
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task NeedsReview_ReviewDialogSaysNothingIsRetried(Viewport viewport) =>
        RunWithHostAsync(viewport,
            AppRoutes.DeletionHistory,
            SeedPendingMovieAsync,
            async (session, _) =>
            {
                var page = session.Page;
                var entry = page.GetByTestId("needs-review-entry");

                await Expect(entry)
                    .ToHaveCountAsync(1);

                await ReviewButton(entry, "Confirm partly deleted")
                    .ClickAsync();

                var dialog = page.GetByRole(AriaRole.Dialog);

                await Expect(dialog)
                    .ToContainTextAsync("Confirm partly deleted?");

                await Expect(dialog)
                    .ToContainTextAsync($"{MovieTitle} (Radarr #{MovieId} · TMDb {MovieId}) was partly deleted");

                await Expect(dialog)
                    .ToContainTextAsync("Check Radarr first.");

                await Expect(dialog)
                    .ToContainTextAsync("This review does not retry or undo anything");

                await Expect(dialog)
                    .ToContainTextAsync("it does not change the recorded outcome (Outcome unknown)");

                await Expect(DialogButton(dialog, "Cancel"))
                    .ToBeVisibleAsync();

                // The session ends with the dialog open, so its screenshot shows the dialog.
                await Expect(DialogButton(dialog, "Confirm partly deleted"))
                    .ToBeVisibleAsync();
            });

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task NeedsReview_CancelledDialogRecordsNothing(Viewport viewport) =>
        RunWithHostAsync(viewport,
            AppRoutes.DeletionHistory,
            SeedPendingMovieAsync,
            async (session, host) =>
            {
                var page = session.Page;
                var entry = page.GetByTestId("needs-review-entry");

                await ReviewButton(entry, "Confirm deleted")
                    .ClickAsync();

                var dialog = page.GetByRole(AriaRole.Dialog);

                await DialogButton(dialog, "Cancel")
                    .ClickAsync();

                await Expect(dialog)
                    .ToHaveCountAsync(0);

                await Expect(entry)
                    .ToHaveCountAsync(1);

                await Expect(Banner(page))
                    .ToContainTextAsync("1 deletion attempt needs review.");

                var audit = Assert.Single(await ReadAuditTrailAsync(host));
                Assert.Null(audit.Review);
            });

    /// <summary>
    ///     The whole flow through in-app navigation only, so the banner's refresh on navigation and after a review are
    ///     what the assertions see; a full page load would hide a broken refresh.
    /// </summary>
    [Fact]
    public Task NeedsReview_RecordedReviewClearsTheSectionAndTheBanner() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.Home,
            _ => Task.CompletedTask,
            async (session, host) =>
            {
                var page = session.Page;
                var banner = Banner(page);

                await Expect(Ui.Heading(page, AppRoutes.GetExpectedHeading(AppRoutes.Home)))
                    .ToBeVisibleAsync();

                await Expect(banner)
                    .ToHaveCountAsync(0);

                // An attempt that becomes unresolved while the circuit is open shows on the next navigation.
                await SeedPendingMovieAsync(host);

                await Ui.NavigateAsync(page,
                    "Service status",
                    AppRoutes.Status,
                    AppRoutes.GetExpectedHeading(AppRoutes.Status));

                await Expect(banner)
                    .ToContainTextAsync("1 deletion attempt needs review.");

                await Ui.NavigateAsync(page,
                    "Deletion history",
                    AppRoutes.DeletionHistory,
                    AppRoutes.GetExpectedHeading(AppRoutes.DeletionHistory));

                var entry = page.GetByTestId("needs-review-entry");

                await Expect(entry.GetByTestId("needs-review-hint"))
                    .ToHaveTextAsync("Hint: Radarr still has this movie.");

                await ReviewButton(entry, "Confirm not deleted")
                    .ClickAsync();

                var dialog = page.GetByRole(AriaRole.Dialog);

                await DialogButton(dialog, "Confirm not deleted")
                    .ClickAsync();

                await Expect(page.GetByTestId("needs-review"))
                    .ToHaveCountAsync(0);

                await Expect(banner)
                    .ToHaveCountAsync(0);

                var table = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(table, "Media"))
                    .ToHaveTextAsync(MovieTitle);

                await Expect(Ui.CellsFor(table, "Action"))
                    .ToHaveTextAsync("Single row");

                // The review is recorded beside the entry; the outcome Cleanarr recorded does not change.
                await Expect(Ui.CellsFor(table, "Outcome"))
                    .ToContainTextAsync("Outcome unknown");

                await Expect(Ui.CellsFor(table, "Details"))
                    .ToContainTextAsync("Reviewed: confirmed not deleted");

                await Ui.NavigateAsync(page,
                    "Overview",
                    AppRoutes.Home,
                    AppRoutes.GetExpectedHeading(AppRoutes.Home));

                await Expect(banner)
                    .ToHaveCountAsync(0);

                var audit = Assert.Single(await ReadAuditTrailAsync(host));
                Assert.Equal(DeletionAuditOutcome.Pending, audit.Outcome);
                Assert.Equal(DeletionAuditResolution.ConfirmedNotDeleted, audit.Review?.Resolution);

                await using var scope = host.Services.CreateAsyncScope();

                Assert.Empty(await scope
                    .ServiceProvider
                    .GetRequiredService<IDeletionReviewService>()
                    .GetUnresolvedAsync());
            });

    /// <summary>A completed automated attempt names its run and automation policy version and needs no review.</summary>
    [Fact]
    public Task DeletionHistory_LabelsAnAutomatedAttemptWithItsRunAndPolicyVersion() =>
        RunWithHostAsync(Viewport.Desktop,
            AppRoutes.DeletionHistory,
            host => AddAuditEntryAsync(host,
                now => new()
                {
                    Id = Guid.NewGuid(),
                    MediaKind = DeletionMediaKind.Movie,
                    ManagerId = MovieId,
                    TmdbId = MovieId,
                    Title = MovieTitle,
                    Trigger = DeletionTrigger.Automated,
                    AttemptedUtc = now - TimeSpan.FromHours(1),
                    CompletedUtc = now - TimeSpan.FromHours(1),
                    AutomationRunId = Guid.Parse("1a2b3c4d-0000-4000-8000-000000000001"),
                    AutomationPolicyVersion = 3,
                    Outcome = DeletionAuditOutcome.Deleted,
                    DeleteRequestSent = true,
                }),
            async (session, _) =>
            {
                var page = session.Page;
                var table = page.GetByTestId("deletion-audit-table");

                await Expect(Ui.CellsFor(table, "Action"))
                    .ToHaveTextAsync("Automated · run 1a2b3c4d · automation policy v3");

                await Expect(Ui.CellsFor(table, "Outcome"))
                    .ToContainTextAsync("Deleted");

                await Expect(page.GetByTestId("needs-review"))
                    .ToHaveCountAsync(0);

                await Expect(Banner(page))
                    .ToHaveCountAsync(0);
            });

    private static ILocator Banner(IPage page) =>
        page.GetByTestId("needs-review-banner");

    private static ILocator ReviewButton(ILocator entry, string name) =>
        entry.GetByRole(AriaRole.Button,
            new()
            {
                Name = name,
                Exact = true,
            });

    private static ILocator DialogButton(ILocator dialog, string name) =>
        dialog.GetByRole(AriaRole.Button,
            new()
            {
                Name = name,
                Exact = true,
            });

    private static Task SeedPendingMovieAsync(CleanarrE2EHost host) =>
        AddAuditEntryAsync(host,
            now => new()
            {
                Id = Guid.NewGuid(),
                MediaKind = DeletionMediaKind.Movie,
                ManagerId = MovieId,
                TmdbId = MovieId,
                Title = MovieTitle,
                Trigger = DeletionTrigger.SingleRow,
                AttemptedUtc = now - TimeSpan.FromHours(3),
                Outcome = DeletionAuditOutcome.Pending,
                DeleteRequestSent = true,
            });

    private static Task SeedFailedSeriesAsync(CleanarrE2EHost host) =>
        AddAuditEntryAsync(host,
            now => new()
            {
                Id = Guid.NewGuid(),
                MediaKind = DeletionMediaKind.Series,
                ManagerId = MissingSeriesId,
                TvdbId = MissingSeriesId,
                Title = SeriesTitle,
                Trigger = DeletionTrigger.Bulk,
                AttemptedUtc = now - TimeSpan.FromDays(2),
                CompletedUtc = now - TimeSpan.FromDays(2),
                Outcome = DeletionAuditOutcome.Failed,
                DeleteRequestSent = true,
                FailureCategory = DeletionFailureCategory.Timeout,
            });

    private static async Task AddAuditEntryAsync(CleanarrE2EHost host, Func<DateTimeOffset, DeletionAuditEntry> create)
    {
        var now = host
            .Services
            .GetRequiredService<Cleanarr.Domain.Time.IClock>()
            .UtcNow;

        await using var scope = host.Services.CreateAsyncScope();

        await scope
            .ServiceProvider
            .GetRequiredService<IDeletionAuditStore>()
            .AddAsync(create(now));
    }

    private static async Task<IReadOnlyList<DeletionAuditEntry>> ReadAuditTrailAsync(CleanarrE2EHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        return await scope
            .ServiceProvider
            .GetRequiredService<IDeletionAuditHistory>()
            .GetRecentAsync(50);
    }

    /// <summary>Starts a Populated host, seeds it before the first navigation, and runs one browser session.</summary>
    private async Task RunWithHostAsync(
        Viewport viewport,
        string route,
        Func<CleanarrE2EHost, Task> seed,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(E2EScenario.Populated);
        await seed(host.Host);
        await RunAsync(fixture.Browser, host.Host, viewport, route, session => body(session, host.Host), testName);
    }
}
