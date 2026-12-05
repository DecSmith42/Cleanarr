using Cleanarr.Application.Television;

namespace Cleanarr.Application.Ranking;

/// <summary>
///     Runs ranking on a fixed schedule as a hosted <see cref="BackgroundService" /> and also serves manual
///     UI-triggered runs through <see cref="IRankingScheduler" />. Both paths are serialized through one
///     lock so a scheduled run and a manual run (or two manual runs) can never overlap. A scheduled tick
///     that arrives while a run is already in progress is skipped rather than queued, so runs cannot pile
///     up; a manual trigger waits for any in-progress run to finish and then runs. Each run executes in its
///     own dependency-injection scope, since the workflow and its stores are scoped. Cancellation stops the
///     loop promptly.
///     <para>
///         Automation (design 08, dry-run only) runs inside the same lock: a scheduled cycle ranks movies, then
///         runs movie automation, then ranks TV, then runs TV automation, each in its own scope and its own try. A
///         library whose ranking threw gets no automation that cycle. A manual ranking never runs automation; a manual
///         dry-run waits for the lock like a manual ranking. Before any automation run of this process, the startup
///         sweep marks every Running automation row Interrupted, exactly once.
///     </para>
/// </summary>
public sealed class RankingScheduler(
    IServiceScopeFactory scopeFactory,
    RankingSchedulerOptions options,
    ILogger<RankingScheduler> logger,
    IRankingProgressReporter progress,
    IAutomationMasterSwitch masterSwitch,
    ITvRankingProgressReporter? tvProgress = null,
    IClock? clock = null
) : BackgroundService, IRankingScheduler, IAutomationScheduler
{
    private readonly IClock _clock = clock ?? new SystemClock();

    /// <summary>
    ///     The host's pinned master switch. Taken here, by a singleton resolved at host start, so a host that registers
    ///     none fails at startup rather than at its first automation run (design 08 section 7.2).
    /// </summary>
    internal bool AllowExecution { get; } = (masterSwitch ?? throw new ArgumentNullException(nameof(masterSwitch))).AllowExecution;
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly Lock _sweepGate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _sweep;
    private int _manualDryRuns;
    private TaskCompletionSource _manualDryRunsIdle = CompletedSource();

    public async Task<AutomationRunOutcome> TriggerAutomationDryRunAsync(
        AutomationLibrary library,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(library))
            throw new ArgumentOutOfRangeException(nameof(library));

        // Counted from before the wait, so shutdown waits for a run that is queued or running to record its result.
        BeginManualDryRun();

        try
        {
            // Shutdown also ends the wait, so no caller takes the lock after the host has begun to stop.
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);

            // No run of this process may start before the sweep, or the sweep could mark it Interrupted.
            await EnsureInterruptedSweepAsync()
                .WaitAsync(wait.Token)
                .ConfigureAwait(false);

            await _runLock
                .WaitAsync(wait.Token)
                .ConfigureAwait(false);

            try
            {
                // The page's token only bounds the wait: the run stops on a pause, a policy save or shutdown.
                return await RunAutomationAsync(library,
                        AutomationRunTrigger.ManualDryRun,
                        _clock.UtcNow,
                        _shutdown.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LogError("Manual {Library} automation dry-run failed with {ExceptionType}.",
                    library,
                    exception.GetType()
                        .Name);

                throw;
            }
            finally
            {
                _runLock.Release();
            }
        }
        finally
        {
            EndManualDryRun();
        }
    }

    /// <summary>
    ///     Stops the scheduled loop and any manual dry-run, then waits, within the host's shutdown budget, for manual
    ///     dry-runs to record their results. A run's final writes use no cancellation token, so it records a stopped
    ///     run rather than being cut off by disposal.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await _shutdown
            .CancelAsync()
            .ConfigureAwait(false);

        await base
            .StopAsync(cancellationToken)
            .ConfigureAwait(false);

        Task idle;

        lock (_sweepGate)
            idle = _manualDryRunsIdle.Task;

        try
        {
            await idle
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("A manual automation dry-run was still recording its result when shutdown ended.");
        }
    }

    private void BeginManualDryRun()
    {
        lock (_sweepGate)
            if (_manualDryRuns++ == 0)
                _manualDryRunsIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void EndManualDryRun()
    {
        lock (_sweepGate)
            if (--_manualDryRuns == 0)
                _manualDryRunsIdle.TrySetResult();
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource();
        source.SetResult();

        return source;
    }

    public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
        TriggerManualRunAsync(RankingMediaKind.Movies, cancellationToken);

    public async Task TriggerManualRunAsync(RankingMediaKind mediaKind, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(mediaKind))
            throw new ArgumentOutOfRangeException(nameof(mediaKind));

        await _runLock
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            await ExecuteRunAsync(cancellationToken, "manual", mediaKind)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("Manual {MediaKind} ranking run failed with {ExceptionType}.",
                mediaKind,
                exception.GetType()
                    .Name);

            throw;
        }
        finally
        {
            _runLock.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Automated cleanup execution is {State} by Automation:AllowExecution.",
            AllowExecution
                ? "allowed"
                : "disabled");

        await EnsureInterruptedSweepAsync()
            .ConfigureAwait(false);

        if (options.RunOnStartup)
            await TryScheduledRunAsync(stoppingToken)
                .ConfigureAwait(false);

        using var timer = new PeriodicTimer(options.Interval);

        try
        {
            while (await timer
                       .WaitForNextTickAsync(stoppingToken)
                       .ConfigureAwait(false))
            {
                await TryScheduledRunAsync(stoppingToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on host shutdown.
        }
    }

    private async Task TryScheduledRunAsync(CancellationToken cancellationToken)
    {
        // Skip this tick if a run is already in progress: no-overlap, and no pile-up of queued runs.
        if (!await _runLock
                .WaitAsync(0, cancellationToken)
                .ConfigureAwait(false))
        {
            logger.LogInformation("Skipping scheduled ranking run because a run is already in progress.");
            CleanarrTelemetry.RankingRunsSkipped.Add(1);

            return;
        }

        await RunCycleLockedAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Runs one scheduled cycle now, waiting for the lock rather than skipping. Only tests call it: the browser tests'
    ///     host has no scheduled ticks, and an execute run starts only from a scheduled cycle. No page can reach it.
    /// </summary>
    internal async Task RunScheduledCycleForTestsAsync(CancellationToken cancellationToken)
    {
        await _runLock
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        await RunCycleLockedAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>One scheduled cycle, entered holding the lock, which it releases.</summary>
    private async Task RunCycleLockedAsync(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureInterruptedSweepAsync()
                .ConfigureAwait(false);

            // A scheduled automation run needs a clean ranking that started in this cycle.
            var cycleStartUtc = _clock.UtcNow;

            foreach (var mediaKind in Enum.GetValues<RankingMediaKind>())
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    await ExecuteRunAsync(cancellationToken, "scheduled", mediaKind)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // A failure in one library must not suppress the other; transport exception text can contain secrets.
                    logger.LogError("Scheduled {MediaKind} ranking run failed with {ExceptionType}.",
                        mediaKind,
                        exception.GetType()
                            .Name);

                    // This library's automation is skipped for the cycle.
                    continue;
                }

                var library = mediaKind == RankingMediaKind.Movies
                    ? AutomationLibrary.Movies
                    : AutomationLibrary.Television;

                try
                {
                    await RunAutomationAsync(library, AutomationRunTrigger.Scheduled, cycleStartUtc, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // Automation never suppresses the next library's ranking.
                    logger.LogError("Scheduled {Library} automation run failed with {ExceptionType}.",
                        library,
                        exception.GetType()
                            .Name);
                }
            }
        }
        finally
        {
            _runLock.Release();
        }
    }

    private async Task ExecuteRunAsync(CancellationToken cancellationToken, string trigger, RankingMediaKind mediaKind)
    {
        using var activity = CleanarrTelemetry.ActivitySource.StartActivity("cleanarr.ranking.run");
        activity?.SetTag("cleanarr.ranking.trigger", trigger);
        activity?.SetTag("cleanarr.ranking.media", mediaKind.ToString());

        var mediaLabel = mediaKind == RankingMediaKind.Movies
            ? "movies"
            : "television";

        CleanarrTelemetry.RankingRunsStarted.Add(1, [new("trigger", trigger), new("media", mediaLabel)]);
        CleanarrTelemetry.ActiveRankingRuns.Add(1);
        var startedAt = Stopwatch.GetTimestamp();

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();

            if (mediaKind == RankingMediaKind.Movies)
                await scope
                    .ServiceProvider
                    .GetRequiredService<IRankingWorkflow>()
                    .RunAsync(cancellationToken)
                    .ConfigureAwait(false);
            else
                await scope
                    .ServiceProvider
                    .GetRequiredService<ITvRankingWorkflow>()
                    .RunAsync(cancellationToken)
                    .ConfigureAwait(false);

            CleanarrTelemetry.RankingRunsCompleted.Add(1, [new("trigger", trigger), new("media", mediaLabel)]);
            activity?.SetStatus(ActivityStatusCode.Ok);
        }
        catch (OperationCanceledException)
        {
            CleanarrTelemetry.RankingRunsCancelled.Add(1, [new("trigger", trigger), new("media", mediaLabel)]);
            activity?.SetStatus(ActivityStatusCode.Error, "cancelled");

            throw;
        }
        catch
        {
            CleanarrTelemetry.RankingRunsFailed.Add(1, [new("trigger", trigger), new("media", mediaLabel)]);
            activity?.SetStatus(ActivityStatusCode.Error, "failed");

            throw;
        }
        finally
        {
            CleanarrTelemetry.ActiveRankingRuns.Add(-1);

            CleanarrTelemetry.RankingRunDuration.Record(Stopwatch.GetElapsedTime(startedAt)
                    .TotalSeconds,
                [new("trigger", trigger), new("media", mediaLabel)]);

            if (mediaKind == RankingMediaKind.Movies)
                progress.Complete();
            else
                tvProgress?.Complete();
        }
    }

    private async Task<AutomationRunOutcome> RunAutomationAsync(
        AutomationLibrary library,
        AutomationRunTrigger trigger,
        DateTimeOffset cycleStartUtc,
        CancellationToken stopping)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        return await scope
            .ServiceProvider
            .GetRequiredService<AutomationRunner>()
            .RunAsync(library, trigger, cycleStartUtc, stopping)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Starts the startup sweep the first time it is asked for and returns the same task every time after, so it runs
    ///     once, before any automation run of this process. It never throws: a failed sweep leaves rows Running, which
    ///     still count toward the cool-down, so it fails closed.
    /// </summary>
    private Task EnsureInterruptedSweepAsync()
    {
        lock (_sweepGate)
            return _sweep ??= SweepInterruptedRunsAsync();
    }

    private async Task SweepInterruptedRunsAsync()
    {
        await Task.Yield();

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();

            var count = await scope
                .ServiceProvider
                .GetRequiredService<IAutomationRunStore>()
                .MarkInterruptedAsync(_clock.UtcNow, CancellationToken.None)
                .ConfigureAwait(false);

            if (count > 0)
                logger.LogWarning("Marked {Count} automation runs left running by an earlier process as interrupted.",
                    count);
        }
        catch (Exception exception)
        {
            logger.LogError("The automation startup sweep failed with {ExceptionType}.",
                exception.GetType()
                    .Name);
        }
    }

    /// <summary>
    ///     Cancels any remaining work. The lock and the shutdown source are deliberately not disposed: a manual dry-run
    ///     still finishing after a shutdown budget ran out releases the lock and reads the token afterwards, and neither
    ///     holds an unmanaged handle (the lock's wait handle is never requested). Repeated calls are harmless.
    /// </summary>
    public override void Dispose()
    {
        _shutdown.Cancel();
        base.Dispose();
    }
}
