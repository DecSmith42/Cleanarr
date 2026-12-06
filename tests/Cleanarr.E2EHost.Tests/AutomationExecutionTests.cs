using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Time;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Radarr;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Design 08 PR 4 end to end: an Execute policy, saved after an acknowledged dry-run with the same limits, deletes
///     through the production composition in a scheduled cycle with the master switch on. The Automation scenario's fake
///     storage reports the deleted movies' sizes as freed at once, so no settle delay is waited.
/// </summary>
public sealed class AutomationExecutionTests
{
    private const long Gibibyte = 1024L * 1024 * 1024;

    public static TheoryData<int, long, AutomationStopReason> Limits =>
        new()
        {
            // Three movies are rankable in the cycle (the changed one is now inside its added grace period), so two
            // items reach the item limit first.
            { 2, 100 * Gibibyte, AutomationStopReason.MaxItemsReached },

            // Any two of the 9, 7 and 6 GB movies fit in 17 GB and all three do not, so the byte limit cuts the plan.
            { 5, 17_000_000_000, AutomationStopReason.MaxBytesReached },
        };

    [Theory]
    [MemberData(nameof(Limits))]
    public async Task ScheduledExecuteRun_DeletesAPrefixOfItsPlanAndStopsAtTheLimit(
        int maxItems,
        long maxBytes,
        AutomationStopReason expectedStop)
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Automation,
            new E2EHostOptions
            {
                AllowAutomationExecution = true,
            });

        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        var input = Policy(AutomationMode.DryRun, maxItems, maxBytes);

        await PrepareExecuteAsync(host, input);

        Assert.Empty(radarr.DeletedMovieIds);

        await RunScheduledCycleAsync(host);

        await using var scope = host.Services.CreateAsyncScope();
        var query = scope.ServiceProvider.GetRequiredService<IAutomationQueryService>();

        var overview = await query.GetOverviewAsync();
        var record = Assert.Single(overview.RecentRuns, candidate => candidate.Mode == AutomationMode.Execute);
        var detail = await query.GetRunAsync(record.Id);
        Assert.NotNull(detail);
        var run = detail.Run;

        Assert.Equal(AutomationLibrary.Movies, run.Library);
        Assert.Equal(AutomationRunTrigger.Scheduled, run.Trigger);
        Assert.Equal(AutomationRunStatus.Stopped, run.Status);
        Assert.Equal(expectedStop, run.StopReason);
        Assert.Equal(2, run.ItemsPlanned);
        Assert.InRange(run.ItemsPlanned, 1, maxItems);
        Assert.Equal(run.ItemsPlanned, run.ItemsDeleted);

        // Every planned item, in plan order, was deleted: a prefix of the plan, never skipping ahead.
        var planned = detail
            .Items
            .Where(item => item.Position < run.ItemsPlanned)
            .OrderBy(item => item.Position)
            .ToList();

        Assert.Equal(Enumerable.Range(0, run.ItemsPlanned), planned.Select(item => item.Position));
        Assert.All(planned, item => Assert.Equal(AutomationItemOutcome.Deleted, item.Outcome));
        Assert.DoesNotContain(planned, item => item.TmdbId == ScenarioCatalog.AutomationRefusedTmdbId);
        Assert.True(planned[^1].CumulativeExpectedBytes <= maxBytes);

        // The fake Radarr received DELETEs for exactly those items, in order, and nothing else.
        Assert.Equal(planned.Select(item => item.ManagerId), radarr.DeletedMovieIds);

        // Free space was measured after each deletion, and the fake reflects each deletion at once.
        var startFree = run.StartFreeBytes!.Value;

        Assert.All(planned,
            item => Assert.Equal(startFree + item.CumulativeExpectedBytes, item.FreeBytesAfter));

        Assert.All(planned, item => Assert.Null(item.ProjectedFreeBytesAfter));
        Assert.Equal(startFree + planned[^1].CumulativeExpectedBytes, run.EndFreeBytes);

        // Each deletion has an Automated audit entry linked both ways and pinned to the run's versions.
        var audits = await scope
            .ServiceProvider
            .GetRequiredService<IDeletionAuditHistory>()
            .GetRecentAsync(50);

        Assert.Equal(planned.Count, audits.Count);

        foreach (var item in planned)
        {
            var audit = Assert.Single(audits, entry => entry.Id == item.DeletionAuditId);

            Assert.Equal(DeletionTrigger.Automated, audit.Trigger);
            Assert.Equal(DeletionAuditOutcome.Deleted, audit.Outcome);
            Assert.True(audit.DeleteRequestSent);
            Assert.Equal(run.Id, audit.AutomationRunId);
            Assert.Equal(run.AutomationPolicyVersion, audit.AutomationPolicyVersion);
            Assert.Equal(item.ManagerId, audit.ManagerId);
            Assert.Equal(item.TmdbId, audit.TmdbId);
            Assert.NotNull(audit.Ranking);
            Assert.Equal(run.RankingRunId, audit.Ranking.RunId);
            Assert.Equal(run.RankingPolicyVersion, audit.Ranking.PolicyVersion);
        }

        // Nothing is left for review, and the run latches nothing.
        var library = Assert.Single(overview.Libraries, status => status.Library == AutomationLibrary.Movies);
        Assert.Equal(0, library.UnresolvedAttempts);
        Assert.NotNull(library.LatchedRuns);
        Assert.Empty(library.LatchedRuns);
    }

    [Fact]
    public async Task FailedDelete_StopsTheRunAndLatchesTheLibraryUntilAcknowledged()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Automation,
            new E2EHostOptions
            {
                AllowAutomationExecution = true,
            });

        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());

        await PrepareExecuteAsync(host, Policy(AutomationMode.DryRun, 2, 100 * Gibibyte));

        radarr.DeleteFault = new HttpRequestException("Synthetic failure.", null, HttpStatusCode.InternalServerError);

        await RunScheduledCycleAsync(host);

        Assert.Empty(radarr.DeletedMovieIds);

        await using var scope = host.Services.CreateAsyncScope();
        var query = scope.ServiceProvider.GetRequiredService<IAutomationQueryService>();

        var record = Assert.Single((await query.GetOverviewAsync()).RecentRuns,
            candidate => candidate.Mode == AutomationMode.Execute);

        Assert.Equal(AutomationRunStatus.Stopped, record.Status);
        Assert.Equal(AutomationStopReason.DeleteFailed, record.StopReason);

        var detail = await query.GetRunAsync(record.Id);
        Assert.NotNull(detail);
        var failed = Assert.Single(detail.Items, item => item.Outcome == AutomationItemOutcome.Failed);
        Assert.Equal(0, failed.Position);
        Assert.All(detail.Items.Where(item => item.Position > 0),
            item => Assert.Equal(AutomationItemOutcome.NotAttempted, item.Outcome));

        var library = Assert.Single((await query.GetOverviewAsync()).Libraries,
            status => status.Library == AutomationLibrary.Movies);

        Assert.NotNull(library.LatchedRuns);
        Assert.Equal(record.Id, Assert.Single(library.LatchedRuns).Id);

        // The DELETE was sent, so its outcome is unknown and the attempt needs review as well.
        Assert.Equal(1, library.UnresolvedAttempts);

        await scope
            .ServiceProvider
            .GetRequiredService<IAutomationSettingsService>()
            .AcknowledgeRunAsync(record.Id);

        library = Assert.Single((await query.GetOverviewAsync()).Libraries,
            status => status.Library == AutomationLibrary.Movies);

        Assert.NotNull(library.LatchedRuns);
        Assert.Empty(library.LatchedRuns);
        Assert.Equal(1, library.UnresolvedAttempts);
    }

    [Fact]
    public async Task ExecuteSave_IsRefusedWithoutAnAcknowledgedDryRunOfTheSameLimits()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Automation,
            new E2EHostOptions
            {
                AllowAutomationExecution = true,
            });

        await using var scope = host.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAutomationSettingsService>();

        var view = await settings.GetAsync(AutomationLibrary.Movies);
        Assert.True(view.AllowExecution);
        Assert.Contains(AutomationMode.Execute, view.AvailableModes);
        Assert.Null(view.AcknowledgedDryRun);
        Assert.Equal(AutomationText.ExecuteNeedsAcknowledgedDryRunReason, view.ExecuteBlockedReason);

        var refused = await Assert.ThrowsAsync<AutomationSettingsException>(() =>
            settings.SaveAsync(AutomationLibrary.Movies, Policy(AutomationMode.Execute, 2, 100 * Gibibyte)));

        Assert.Equal(AutomationText.ExecuteNeedsAcknowledgedDryRunReason, refused.Message);
    }

    [Fact]
    public async Task ExecuteSave_IsRefusedWhileTheMasterSwitchIsOff()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Automation);
        await using var scope = host.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAutomationSettingsService>();

        var view = await settings.GetAsync(AutomationLibrary.Movies);
        Assert.False(view.AllowExecution);
        Assert.Equal(AutomationText.MasterSwitchOffReason, view.ExecuteBlockedReason);

        var refused = await Assert.ThrowsAsync<AutomationSettingsException>(() =>
            settings.SaveAsync(AutomationLibrary.Movies, Policy(AutomationMode.Execute, 5, 100 * Gibibyte)));

        Assert.Equal(AutomationText.MasterSwitchOffReason, refused.Message);
    }

    /// <summary>
    ///     Saves <paramref name="dryRun" />, runs a manual dry-run under it, acknowledges that run, and saves the same limits
    ///     in Execute, as design 08 O3 requires.
    /// </summary>
    internal static async Task PrepareExecuteAsync(CleanarrE2EHost host, AutomationPolicyInput dryRun)
    {
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider
                .GetRequiredService<IAutomationSettingsService>()
                .SaveAsync(AutomationLibrary.Movies, dryRun);
        }

        var outcome = await host
            .Services
            .GetRequiredService<IAutomationScheduler>()
            .TriggerAutomationDryRunAsync(AutomationLibrary.Movies);

        Assert.NotNull(outcome.RunId);
        Assert.True(outcome.Status is AutomationRunStatus.Completed or AutomationRunStatus.Stopped,
            $"The dry-run ended {outcome.Status}.");

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<IAutomationSettingsService>();

            await settings.AcknowledgeRunAsync(outcome.RunId.Value);

            var view = await settings.GetAsync(AutomationLibrary.Movies);
            Assert.Equal(outcome.RunId, view.AcknowledgedDryRun?.Id);
            Assert.Null(view.ExecuteBlockedReason);

            var saved = await settings.SaveAsync(AutomationLibrary.Movies,
                dryRun with
                {
                    Mode = AutomationMode.Execute,
                });

            Assert.Equal(AutomationMode.Execute, saved.Mode);
        }
    }

    /// <summary>
    ///     Advances the scenario clock, so the cycle's movie ranking does not tie with the seeded one, and runs one
    ///     scheduled cycle.
    /// </summary>
    internal static async Task RunScheduledCycleAsync(CleanarrE2EHost host)
    {
        Assert
            .IsType<ScenarioClock>(host.Services.GetRequiredService<IClock>())
            .Advance(TimeSpan.FromMinutes(1));

        await host
            .Services
            .GetRequiredService<RankingScheduler>()
            .RunScheduledCycleForTestsAsync(CancellationToken.None);
    }

    internal static AutomationPolicyInput Policy(AutomationMode mode, int maxItems, long maxBytes) =>
        new()
        {
            Mode = mode,
            Limits = new()
            {
                MaxItemsPerRun = maxItems,
                MaxBytesPerRun = maxBytes,
                MinimumGapBetweenRuns = TimeSpan.FromHours(24),
            },
            TargetFreeBytes = ScenarioCatalog.AutomationTargetBytes,
        };
}
