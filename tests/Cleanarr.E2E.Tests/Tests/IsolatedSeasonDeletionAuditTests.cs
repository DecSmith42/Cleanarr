using System.Runtime.CompilerServices;
using Cleanarr.Application.Deletion;
using Cleanarr.E2E.Tests.Infrastructure;
using Cleanarr.E2EHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Cleanarr.E2E.Tests.Tests;

/// <summary>
///     Season attempts on <c>/deletions</c> (design 06 PR 4). Each test seeds its entries into its own host's store
///     through the same one-way transitions the auditor uses, so it can show states the page flow cannot reach on
///     demand. <see cref="TvIsolatedStateChangeTests" /> covers attempts started from the TV ranking page.
/// </summary>
[Collection(Collections.Isolated)]
public sealed class IsolatedSeasonDeletionAuditTests(IsolatedHostFixture fixture) : E2ETestBase
{
    private const string SeriesTitle = "Synthetic Season Series";

    // Sonarr #990002 exists in no scenario.
    private const int SeriesId = 990_002;

    [Theory]
    [InlineData(Viewport.Desktop)]
    [InlineData(Viewport.Mobile)]
    public Task SeasonEntries_ShowTheirTargetStepsAndPostCheckAndNeedReviewOnlyWhenAFileMayHaveChanged(
        Viewport viewport) =>
        RunWithHostAsync(viewport,
            async host =>
            {
                await SeedRefusedAsync(host);
                await SeedPendingAsync(host);
                await SeedIncompleteAsync(host);
            },
            async (session, _) =>
            {
                var page = session.Page;
                var section = page.GetByTestId("needs-review");
                var entries = section.GetByTestId("needs-review-entry");

                // The refused attempt sent its unmonitor step but no file DELETE, so it needs no review.
                await Expect(entries)
                    .ToHaveCountAsync(2);

                var pending = entries.Nth(0);
                var incomplete = entries.Nth(1);

                await Expect(pending)
                    .ToContainTextAsync($"Sonarr #{SeriesId}, season 1 · TVDb {SeriesId} · Single row");

                await Expect(pending)
                    .ToContainTextAsync(
                        "The attempt stopped before its outcome was recorded. The steps show which requests were sent.");

                await Expect(pending.GetByTestId("needs-review-steps"))
                    .ToHaveTextAsync("Deleted 0 of 2 files; 1 outcome unknown; 1 not attempted.");

                await Expect(incomplete)
                    .ToContainTextAsync($"Sonarr #{SeriesId}, season 2");

                await Expect(incomplete)
                    .ToContainTextAsync("Incomplete");

                await Expect(incomplete)
                    .ToContainTextAsync(
                        "Some of the season's files were deleted and some were not, or an outcome is unknown.");

                await Expect(incomplete.GetByTestId("needs-review-steps"))
                    .ToHaveTextAsync("Unmonitored 12 episodes; deleted 1 of 3 files; 1 failed; 1 not attempted.");

                await Expect(incomplete.GetByTestId("needs-review-hint"))
                    .ToHaveTextAsync("Hint: Sonarr no longer has this record.");

                var table = page.GetByTestId("deletion-audit-table");
                var rows = table.Locator("tbody tr").Filter(new()
                {
                    Has = page.GetByTestId("season-attempt"),
                });

                await Expect(rows)
                    .ToHaveCountAsync(3);

                // Newest first: incomplete, pending, refused.
                var incompleteRow = rows.Nth(0);
                var pendingRow = rows.Nth(1);
                var refusedRow = rows.Nth(2);

                await Expect(incompleteRow)
                    .ToContainTextAsync("Some files were deleted and some were not, or an outcome is unknown. It " +
                                        "stopped: A service was unavailable.");

                await Expect(incompleteRow)
                    .ToContainTextAsync("Monitoring: unmonitor every episode of the season");

                await Expect(incompleteRow.GetByTestId("season-post-check"))
                    .ToHaveTextAsync("Sonarr still reports 1 of the 3 targeted files. 1 new file arrived in the " +
                                     "season during the attempt and was not touched.");

                await Expect(pendingRow)
                    .ToContainTextAsync("The attempt stopped before its outcome was recorded. The steps below show " +
                                        "which requests were sent. Check Sonarr.");

                await Expect(pendingRow.GetByTestId("season-post-check"))
                    .ToHaveCountAsync(0);

                await Expect(refusedRow)
                    .ToContainTextAsync(DeletionStepRefusals.ChangedDuringAttempt);

                await Expect(refusedRow)
                    .ToContainTextAsync("Refused");

                await Expect(refusedRow.GetByTestId("season-step-summary"))
                    .ToHaveTextAsync("Unmonitored 12 episodes; deleted 0 of 2 files; 2 not attempted.");

                // The step list opens on demand and shows file IDs and sizes only.
                var steps = incompleteRow.GetByTestId("season-step");

                await incompleteRow
                    .GetByText("Steps (4)")
                    .ClickAsync();

                await Expect(steps)
                    .ToHaveCountAsync(4);

                await Expect(steps.Nth(0))
                    .ToContainTextAsync("Unmonitor 12 episodes: Succeeded · ");

                await Expect(steps.Nth(1))
                    .ToContainTextAsync("Delete file 7001 (512.0 MB): Succeeded · ");

                await Expect(steps.Nth(2))
                    .ToContainTextAsync("Delete file 7002 (1.0 GB): Failed, a service was unavailable · ");

                await Expect(steps.Nth(3))
                    .ToContainTextAsync("Delete file 7003 (1.5 GB): Not attempted, a service was unavailable · ");
            });

    private static Task SeedRefusedAsync(CleanarrE2EHost host) =>
        SeedAsync(host,
            3,
            TimeSpan.FromDays(3),
            DeletionMonitoringChoice.UnmonitorSeasonEpisodes,
            [7101, 7102],
            async (store, id, now) =>
            {
                await SendAsync(store, id, 0, DeletionStepState.Succeeded, now);
                await store.MarkStepsNotAttemptedAsync(id, 1, DeletionFailureCategory.ConditionsChanged, now);

                await store.CompleteRefusedAsync(id,
                    DeletionFailureCategory.ConditionsChanged,
                    DeletionStepRefusals.ChangedDuringAttempt,
                    now);
            });

    private static Task SeedPendingAsync(CleanarrE2EHost host) =>
        SeedAsync(host,
            1,
            TimeSpan.FromDays(2),
            DeletionMonitoringChoice.LeaveUnchanged,
            [7201, 7202],
            async (store, id, now) =>
            {
                // The first file was sent and the process stopped before its result.
                await store.MarkStepSentAsync(id, 0, now);
                await store.MarkStepsNotAttemptedAsync(id, 1, DeletionFailureCategory.Unexpected, now);
            });

    private static Task SeedIncompleteAsync(CleanarrE2EHost host) =>
        SeedAsync(host,
            2,
            TimeSpan.FromHours(5),
            DeletionMonitoringChoice.UnmonitorSeasonEpisodes,
            [7001, 7002, 7003],
            async (store, id, now) =>
            {
                await SendAsync(store, id, 0, DeletionStepState.Succeeded, now);
                await SendAsync(store, id, 1, DeletionStepState.Succeeded, now);
                await SendAsync(store, id, 2, DeletionStepState.Failed, now);
                await store.MarkStepsNotAttemptedAsync(id, 3, DeletionFailureCategory.ServiceUnavailable, now);

                await store.CompleteStepsAsync(id,
                    DeletionAuditOutcome.Incomplete,
                    DeletionFailureCategory.ServiceUnavailable,
                    new(1, 1),
                    now);
            });

    private static async Task SendAsync(
        IDeletionAuditStore store,
        Guid id,
        int position,
        DeletionStepState result,
        DateTimeOffset now)
    {
        await store.MarkStepSentAsync(id, position, now);

        await store.RecordStepResultAsync(id,
            position,
            result,
            result == DeletionStepState.Failed
                ? DeletionFailureCategory.ServiceUnavailable
                : null,
            now);
    }

    private static async Task SeedAsync(
        CleanarrE2EHost host,
        int seasonNumber,
        TimeSpan age,
        DeletionMonitoringChoice monitoring,
        int[] fileIds,
        Func<IDeletionAuditStore, Guid, DateTimeOffset, Task> transitions)
    {
        var now = host
            .Services
            .GetRequiredService<Cleanarr.Domain.Time.IClock>()
            .UtcNow;

        var attempted = now - age;
        var steps = new List<DeletionAuditStep>();

        if (monitoring == DeletionMonitoringChoice.UnmonitorSeasonEpisodes)
            steps.Add(new()
            {
                Position = 0,
                Kind = DeletionStepKind.UnmonitorEpisodes,
                EpisodeCount = 12,
                State = DeletionStepState.Planned,
                UpdatedUtc = attempted,
            });

        var offset = steps.Count;

        steps.AddRange(fileIds.Select((fileId, index) => new DeletionAuditStep
        {
            Position = offset + index,
            Kind = DeletionStepKind.DeleteEpisodeFile,
            EpisodeFileId = fileId,
            SizeBytes = (index + 1) * 1024L * 1024 * 512,
            State = DeletionStepState.Planned,
            UpdatedUtc = attempted,
        }));

        var entry = new DeletionAuditEntry
        {
            Id = Guid.NewGuid(),
            MediaKind = DeletionMediaKind.Season,
            ManagerId = SeriesId,
            TvdbId = SeriesId,
            Title = SeriesTitle,
            Trigger = DeletionTrigger.SingleRow,
            AttemptedUtc = attempted,
            Outcome = DeletionAuditOutcome.Pending,
            SeasonNumber = seasonNumber,
            MonitoringChoice = monitoring,
            SonarrAutoUnmonitor = false,
            RecycleBinConfigured = true,
            Steps = steps,
        };

        await using var scope = host.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IDeletionAuditStore>();

        await store.AddWithStepsAsync(entry);
        await transitions(store, entry.Id, attempted);
    }

    /// <summary>Starts a Populated host, seeds it before the first navigation, and runs one browser session.</summary>
    private async Task RunWithHostAsync(
        Viewport viewport,
        Func<CleanarrE2EHost, Task> seed,
        Func<PageSession, CleanarrE2EHost, Task> body,
        [CallerMemberName] string testName = "")
    {
        await using var host = await fixture.StartHostAsync(E2EScenario.Populated);
        await seed(host.Host);

        await RunAsync(fixture.Browser,
            host.Host,
            viewport,
            AppRoutes.DeletionHistory,
            session => body(session, host.Host),
            testName);
    }
}
