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
/// </summary>
public sealed class RankingScheduler(
    IServiceScopeFactory scopeFactory,
    RankingSchedulerOptions options,
    ILogger<RankingScheduler> logger,
    IRankingProgressReporter progress,
    ITvRankingProgressReporter? tvProgress = null
) : BackgroundService, IRankingScheduler
{
    private readonly SemaphoreSlim _runLock = new(1, 1);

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

        try
        {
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

    public override void Dispose()
    {
        _runLock.Dispose();
        base.Dispose();
    }
}
