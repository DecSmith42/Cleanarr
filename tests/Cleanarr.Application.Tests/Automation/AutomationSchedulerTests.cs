using System.Collections.Concurrent;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static Cleanarr.Application.Tests.Automation.AutomationTestData;

namespace Cleanarr.Application.Tests.Automation;

/// <summary>Design 08 section 9: automation inside the ranking scheduler's lock, and the startup sweep.</summary>
public sealed class AutomationSchedulerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ScheduledCycle_RanksAndAutomatesEachLibraryInTurnInsideTheLock()
    {
        await using var harness = new SchedulerHarness();
        AutomationRunStatus? movieRunWhenTvRankingStarted = null;

        harness.TvRanking = _ =>
        {
            movieRunWhenTvRankingStarted = harness.Runs.Runs.Single(run => run.Library == AutomationLibrary.Movies).Status;

            return Task.CompletedTask;
        };

        using var scheduler = harness.CreateScheduler(runOnStartup: true);
        await scheduler.StartAsync(CancellationToken.None);
        await harness.WaitForRunsAsync(2);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.Equal(["sweep", "rank:Movies", "automate:Movies", "rank:Television", "automate:Television"],
            harness.Events.Take(5));

        Assert.Equal(AutomationRunStatus.Completed, movieRunWhenTvRankingStarted);

        Assert.All(harness.Runs.Runs,
            run =>
            {
                Assert.Equal(AutomationRunTrigger.Scheduled, run.Trigger);
                Assert.Equal(AutomationRunStatus.Completed, run.Status);
            });
    }

    [Fact]
    public async Task ScheduledAutomation_HoldsTheLockSoAManualRankingWaits()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Movies.Revalidator = Block(revalidating, release);

        using var scheduler = harness.CreateScheduler(runOnStartup: true);
        await scheduler.StartAsync(CancellationToken.None);
        await revalidating.Task.WaitAsync(Timeout);

        var manual = scheduler.TriggerManualRunAsync(RankingMediaKind.Television);
        await Task.Delay(100);
        Assert.False(manual.IsCompleted);
        Assert.DoesNotContain("rank:Television", harness.Events);

        release.SetResult();
        await manual.WaitAsync(Timeout);
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ScheduledRankingFailure_SkipsThatLibraryAutomationOnly()
    {
        await using var harness = new SchedulerHarness
        {
            MovieRanking = _ => throw new InvalidOperationException("Synthetic ranking failure."),
        };

        using var scheduler = harness.CreateScheduler(runOnStartup: true);
        await scheduler.StartAsync(CancellationToken.None);
        await harness.WaitForRunsAsync(1);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.Equal(["sweep", "rank:Movies", "rank:Television", "automate:Television"], harness.Events.Take(4));
        Assert.Equal(0, harness.Movies.PolicyReads);
        Assert.Equal(AutomationLibrary.Television, harness.Runs.SingleRun().Library);
    }

    [Fact]
    public async Task ScheduledAutomationFailure_DoesNotSuppressTvRanking()
    {
        await using var harness = new SchedulerHarness();
        harness.Movies.OnGetPolicy = () => throw new InvalidOperationException("Synthetic automation failure.");

        using var scheduler = harness.CreateScheduler(runOnStartup: true);
        await scheduler.StartAsync(CancellationToken.None);
        await harness.WaitForRunsAsync(1);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.Contains("rank:Television", harness.Events);
        Assert.Equal(AutomationLibrary.Television, harness.Runs.SingleRun().Library);
    }

    [Fact]
    public async Task ManualRanking_NeverRunsAutomation()
    {
        await using var harness = new SchedulerHarness();
        using var scheduler = harness.CreateScheduler();

        await scheduler.TriggerManualRunAsync(RankingMediaKind.Movies);
        await scheduler.TriggerManualRunAsync(RankingMediaKind.Television);

        Assert.Equal(0, harness.Movies.PolicyReads);
        Assert.Equal(0, harness.Television.PolicyReads);
        Assert.Empty(harness.Runs.Runs);
    }

    [Fact]
    public async Task ManualDryRun_RunsInsideTheLockSoAManualRankingWaits()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Movies.Revalidator = Block(revalidating, release);
        using var scheduler = harness.CreateScheduler();

        var dryRun = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await revalidating.Task.WaitAsync(Timeout);

        var manual = scheduler.TriggerManualRunAsync(RankingMediaKind.Movies);
        await Task.Delay(100);
        Assert.False(manual.IsCompleted);
        Assert.DoesNotContain("rank:Movies", harness.Events);

        release.SetResult();
        var outcome = await dryRun.WaitAsync(Timeout);
        await manual.WaitAsync(Timeout);

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
        Assert.Equal(AutomationRunTrigger.ManualDryRun, harness.Runs.SingleRun().Trigger);
    }

    [Fact]
    public async Task ScheduledTick_IsSkippedWhileADryRunHoldsTheLock()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Movies.Revalidator = Block(revalidating, release);

        // Only the startup tick: a skipped tick never runs, and a queued one would run after the release.
        using var scheduler = harness.CreateScheduler(runOnStartup: true);

        var dryRun = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await revalidating.Task.WaitAsync(Timeout);
        await scheduler.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow + Timeout;

        while (!harness.Logger.Entries.Any(entry => entry.Message.StartsWith("Skipping scheduled ranking run",
                   StringComparison.Ordinal)))
        {
            Assert.True(DateTime.UtcNow < deadline, "The scheduled tick was not skipped.");
            await Task.Delay(10);
        }

        release.SetResult();
        await dryRun.WaitAsync(Timeout);
        await Task.Delay(100);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.DoesNotContain(harness.Events, text => text.StartsWith("rank:", StringComparison.Ordinal));
        Assert.Equal(AutomationRunTrigger.ManualDryRun, harness.Runs.SingleRun().Trigger);
    }

    [Fact]
    public async Task ManualDryRunWithoutTheHostedService_SweepsOnceBeforeAnyRun()
    {
        await using var harness = new SchedulerHarness();

        var left = harness.Runs.Seed(new()
        {
            Id = Guid.NewGuid(),
            Library = AutomationLibrary.Movies,
            Mode = AutomationMode.DryRun,
            Trigger = AutomationRunTrigger.Scheduled,
            Status = AutomationRunStatus.Running,
            AutomationPolicyVersion = 1,
            MaxItemsPerRun = 1,
            StartedUtc = Now.AddDays(-2),
        });

        using var scheduler = harness.CreateScheduler();

        var first = await scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        var second = await scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Television);

        Assert.Equal(1, harness.Runs.MarkInterruptedCalls);
        Assert.Equal(["sweep", "automate:Movies", "automate:Television"], harness.Events);
        Assert.Equal(AutomationRunStatus.Interrupted, harness.Runs.Runs.Single(run => run.Id == left.Id).Status);
        Assert.Equal(AutomationRunStatus.Completed, harness.Runs.Runs.Single(run => run.Id == first.RunId).Status);
        Assert.Equal(AutomationRunStatus.Completed, harness.Runs.Runs.Single(run => run.Id == second.RunId).Status);
    }

    [Fact]
    public async Task HostedServiceAndManualDryRun_ShareOneSweep()
    {
        await using var harness = new SchedulerHarness();
        using var scheduler = harness.CreateScheduler(runOnStartup: true);

        await scheduler.StartAsync(CancellationToken.None);
        await harness.WaitForRunsAsync(2);
        harness.Clock.UtcNow = Now.AddMinutes(5);
        await scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.Equal(1, harness.Runs.MarkInterruptedCalls);
        Assert.Equal("sweep", harness.Events.First());
    }

    [Fact]
    public async Task ManualDryRun_WaitsForTheSweepToFinish()
    {
        await using var harness = new SchedulerHarness();
        var sweeping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Runs.OnMarkInterrupted = async () =>
        {
            sweeping.TrySetResult();
            await release.Task;
        };

        using var scheduler = harness.CreateScheduler();

        var dryRun = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await sweeping.Task.WaitAsync(Timeout);
        await Task.Delay(100);
        Assert.Equal(0, harness.Movies.PolicyReads);

        release.SetResult();
        Assert.Equal(AutomationRunStatus.Completed, (await dryRun.WaitAsync(Timeout)).Status);
    }

    [Fact]
    public async Task FailingSweep_IsLoggedAndDoesNotBlockRuns()
    {
        await using var harness = new SchedulerHarness();
        harness.Runs.MarkInterruptedFailure = new InvalidOperationException("Synthetic sweep failure.");
        using var scheduler = harness.CreateScheduler();

        var first = await scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        var second = await scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Television);

        Assert.Equal(AutomationRunStatus.Completed, first.Status);
        Assert.Equal(AutomationRunStatus.Completed, second.Status);
        Assert.Equal(1, harness.Runs.MarkInterruptedCalls);

        var error = Assert.Single(harness.Logger.Entries, entry => entry.Level == LogLevel.Error);
        Assert.Contains("sweep", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(InvalidOperationException), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Synthetic", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManualDryRunToken_OnlyBoundsTheWait()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Movies.Revalidator = Block(revalidating, release);
        using var scheduler = harness.CreateScheduler();
        using var page = new CancellationTokenSource();

        var dryRun = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies, page.Token);
        await revalidating.Task.WaitAsync(Timeout);
        await page.CancelAsync();
        release.SetResult();

        var outcome = await dryRun.WaitAsync(Timeout);

        Assert.Equal(AutomationRunStatus.Completed, outcome.Status);
        Assert.Equal(AutomationStopReason.TargetProjected, outcome.StopReason);
    }

    [Fact]
    public async Task ManualDryRunCancelledWhileWaitingForTheLock_NeverRuns()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Movies.Revalidator = Block(revalidating, release);
        using var scheduler = harness.CreateScheduler();
        using var page = new CancellationTokenSource();

        var running = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await revalidating.Task.WaitAsync(Timeout);

        var waiting = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Television, page.Token);
        await page.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Timeout));

        release.SetResult();
        await running.WaitAsync(Timeout);

        Assert.Equal(0, harness.Television.PolicyReads);
        Assert.Equal(AutomationLibrary.Movies, harness.Runs.SingleRun().Library);
    }

    [Fact]
    public async Task StoppingTheHost_StopsAManualDryRunWithHostStopping()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Movies.Revalidator = async (_, token) =>
        {
            revalidating.TrySetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
        };

        using var scheduler = harness.CreateScheduler();

        var dryRun = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await revalidating.Task.WaitAsync(Timeout);
        await scheduler.StopAsync(CancellationToken.None);

        var outcome = await dryRun.WaitAsync(Timeout);

        Assert.Equal(AutomationRunStatus.Stopped, outcome.Status);
        Assert.Equal(AutomationStopReason.HostStopping, outcome.StopReason);
    }

    [Fact]
    public async Task StoppingTheHost_WaitsForAManualDryRunToRecordItsResult()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Ignores the token, like a source read that is already past its last cancellation check.
        harness.Movies.Revalidator = Block(revalidating, release);
        using var scheduler = harness.CreateScheduler();

        var dryRun = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await revalidating.Task.WaitAsync(Timeout);

        var stopping = scheduler.StopAsync(CancellationToken.None);
        await Task.Delay(100);
        Assert.False(stopping.IsCompleted);

        release.SetResult();
        await stopping.WaitAsync(Timeout);

        // Stopping returned only after the run recorded its result. The caller's task completes on its own
        // continuation, which can still be queued at this point on a slow runner, so it is awaited, not inspected.
        Assert.NotEqual(AutomationRunStatus.Running, harness.Runs.SingleRun().Status);
        await dryRun.WaitAsync(Timeout);
    }

    [Fact]
    public async Task ManualDryRunQueuedWhenTheHostStops_NeverRuns()
    {
        await using var harness = new SchedulerHarness();
        var revalidating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Movies.Revalidator = Block(revalidating, release);
        using var scheduler = harness.CreateScheduler();

        var running = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Movies);
        await revalidating.Task.WaitAsync(Timeout);
        var queued = scheduler.TriggerAutomationDryRunAsync(AutomationLibrary.Television);

        var stopping = scheduler.StopAsync(CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(Timeout));

        release.SetResult();
        await stopping.WaitAsync(Timeout);
        await running.WaitAsync(Timeout);

        Assert.Equal(0, harness.Television.PolicyReads);
    }

    [Fact]
    public async Task DisposingTwice_DoesNotThrow()
    {
        await using var harness = new SchedulerHarness();
        var scheduler = harness.CreateScheduler();

        scheduler.Dispose();
        scheduler.Dispose();
    }

    private static Func<AutomationPreviewItem, CancellationToken, Task> Block(
        TaskCompletionSource started,
        TaskCompletionSource release) =>
        async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;
        };

    private sealed class SchedulerHarness : IAsyncDisposable
    {
        private readonly ServiceProvider _services;

        public SchedulerHarness()
        {
            // A clean, fresh completed ranking for manual dry-runs; scheduled cycles replace it with their own.
            Movies.UseRun(CleanRun());
            Television.UseRun(CleanRun());

            Movies.OnGetPolicy = () => Record("automate:Movies");
            Television.OnGetPolicy = () => Record("automate:Television");

            Runs.OnMarkInterrupted = () => Record("sweep");

            MovieRanking = _ => Task.CompletedTask;
            TvRanking = _ => Task.CompletedTask;

            _services = new ServiceCollection()
                .AddSingleton<IClock>(Clock)
                .AddScoped<IRankingWorkflow>(_ => new MovieWorkflow(async token =>
                {
                    await Record("rank:Movies");
                    await MovieRanking(token);
                    Movies.UseRun(CleanRun(Clock.UtcNow));
                }))
                .AddScoped<ITvRankingWorkflow>(_ => new TvWorkflow(async token =>
                {
                    await Record("rank:Television");
                    await TvRanking(token);
                    Television.UseRun(CleanRun(Clock.UtcNow));
                }))
                .AddSingleton<IAutomationLibrarySource>(Movies)
                .AddSingleton<IAutomationLibrarySource>(Television)
                .AddSingleton<IAutomationRunStore>(Runs)
                .AddSingleton<IAutomationControlStore>(new MemoryAutomationControlStore())
                .AddSingleton<IAutomationRunControl>(new AutomationRunControl())
                .AddSingleton<IDeletionAuditStore>(_audits)
                .AddSingleton<IDeletionReviewService>(new StoreDeletionReviewService(_audits, new LiveDeletionAttempts()))
                .AddSingleton<IAutomationMasterSwitch>(new FixedMasterSwitch(false))
                .AddSingleton<IAutomationExecutor>(new ThrowingExecutor(AutomationLibrary.Movies))
                .AddSingleton<IAutomationExecutor>(new ThrowingExecutor(AutomationLibrary.Television))
                .AddSingleton<IVolumeModeIndicator>(new FixedVolumeModeIndicator(false))
                .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
                .AddScoped<AutomationRunner>()
                .BuildServiceProvider();
        }

        private readonly MemoryDeletionAuditStore _audits = new();

        public ConcurrentQueue<string> Events { get; } = new();

        public MutableClock Clock { get; } = new(Now);

        public FakeAutomationSource Movies { get; } = new();

        public FakeAutomationSource Television { get; } = new(AutomationLibrary.Television);

        public MemoryAutomationRunStore Runs { get; } = new();

        public CapturingLogger<RankingScheduler> Logger { get; } = new();

        public Func<CancellationToken, Task> MovieRanking { get; set; }

        public Func<CancellationToken, Task> TvRanking { get; set; }

        public RankingScheduler CreateScheduler(bool runOnStartup = false, TimeSpan? interval = null) =>
            new(_services.GetRequiredService<IServiceScopeFactory>(),
                new()
                {
                    RunOnStartup = runOnStartup,
                    Interval = interval ?? TimeSpan.FromHours(1),
                },
                Logger,
                new RankingProgressTracker(),
                new FixedMasterSwitch(false),
                new TvRankingProgressTracker(),
                Clock);

        public async Task WaitForRunsAsync(int count)
        {
            var deadline = DateTime.UtcNow + Timeout;

            while (Runs.Runs.Count(run => run.Status != AutomationRunStatus.Running) < count)
            {
                Assert.True(DateTime.UtcNow < deadline, "The automation runs did not finish in time.");
                await Task.Delay(10);
            }
        }

        public ValueTask DisposeAsync() =>
            _services.DisposeAsync();

        /// <summary>
        ///     Records an event once per stretch: a run reads its policy again before each item, which is still the
        ///     same automation run.
        /// </summary>
        private Task Record(string text)
        {
            lock (Events)
                if (Events.LastOrDefault() != text)
                    Events.Enqueue(text);

            return Task.CompletedTask;
        }
    }

    private sealed class TvWorkflow(Func<CancellationToken, Task> handler) : ITvRankingWorkflow
    {
        public Task RunAsync(CancellationToken cancellationToken = default) =>
            handler(cancellationToken);
    }

    private sealed class MovieWorkflow(Func<CancellationToken, Task> handler) : IRankingWorkflow
    {
        public async Task<IReadOnlyList<RankingSnapshot>> RunAsync(CancellationToken cancellationToken = default)
        {
            await handler(cancellationToken);

            return [];
        }
    }
}

/// <summary>Captures formatted log lines for assertions.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries => [.. _entries];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull =>
        null;

    public bool IsEnabled(LogLevel logLevel) =>
        true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        _entries.Enqueue((logLevel, formatter(state, exception)));
}
