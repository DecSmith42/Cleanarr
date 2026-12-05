using Cleanarr.Application.Ranking;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Ranking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Television;

public sealed class TvSchedulerTests
{
    [Fact]
    public async Task ManualMovieAndTvRunsShareOneLockAndDoNotClearOtherProgress()
    {
        var movieStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var movieRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tvStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tvProgress = new TvRankingProgressTracker();
        tvProgress.Report(TvRankingProgressPhase.LoadingPolicy, "TV marker");

        var movie = new MovieWorkflow(async token =>
        {
            movieStarted.SetResult();
            await movieRelease.Task.WaitAsync(token);
        });

        var tv = new TvWorkflow(_ =>
        {
            tvStarted.SetResult();

            return Task.CompletedTask;
        });

        await using var services = Services(movie, tv);
        using var scheduler = Scheduler(services, tvProgress: tvProgress);
        var movieTask = scheduler.TriggerManualRunAsync();
        await movieStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var tvTask = scheduler.TriggerManualRunAsync(RankingMediaKind.Television);
        Assert.False(tvStarted.Task.IsCompleted);
        Assert.NotNull(tvProgress.Current);
        movieRelease.SetResult();

        await Task
            .WhenAll(movieTask, tvTask)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(tvStarted.Task.IsCompleted);
        Assert.Null(tvProgress.Current);
    }

    [Fact]
    public async Task WaitingManualTvCancellationDoesNotStartOrClearMovieProgress()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tvCalls = 0;

        await using var services = Services(new(async _ =>
            {
                started.SetResult();
                await release.Task;
            }),
            new(_ =>
            {
                tvCalls++;

                return Task.CompletedTask;
            }));

        var movieProgress = new RankingProgressTracker();
        movieProgress.Start();
        using var scheduler = Scheduler(services, movieProgress: movieProgress);
        var running = scheduler.TriggerManualRunAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var waiting = scheduler.TriggerManualRunAsync(RankingMediaKind.Television, cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.NotNull(movieProgress.Current);
        Assert.Equal(0, tvCalls);
        release.SetResult();
        await running;
    }

    [Fact]
    public async Task ScheduledMovieFailureStillRunsTvInSeparateScope()
    {
        var tvRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var services = Services(new(_ => throw new InvalidOperationException()),
            new(_ =>
            {
                tvRan.TrySetResult();

                return Task.CompletedTask;
            }));

        using var scheduler = Scheduler(services, true);
        await scheduler.StartAsync(CancellationToken.None);
        await tvRan.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ScheduledTvFailureDoesNotStopSubsequentMovieCycles()
    {
        var nextMovie = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var movieCalls = 0;

        await using var services = Services(new(_ =>
            {
                if (Interlocked.Increment(ref movieCalls) == 2)
                    nextMovie.TrySetResult();

                return Task.CompletedTask;
            }),
            new(_ => throw new InvalidOperationException()));

        using var scheduler = Scheduler(services, true, TimeSpan.FromMilliseconds(20));
        await scheduler.StartAsync(CancellationToken.None);
        await nextMovie.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ShutdownCancellationStopsCycleBeforeTv()
    {
        var movieStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tvCalls = 0;

        await using var services = Services(new(async token =>
            {
                movieStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }),
            new(_ =>
            {
                tvCalls++;

                return Task.CompletedTask;
            }));

        using var scheduler = Scheduler(services, true);
        await scheduler.StartAsync(CancellationToken.None);
        await movieStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await scheduler.StopAsync(CancellationToken.None);
        Assert.Equal(0, tvCalls);
    }

    private static ServiceProvider Services(MovieWorkflow movie, TvWorkflow tv) =>
        new ServiceCollection()
            .AddScoped<IRankingWorkflow>(_ => movie)
            .AddScoped<ITvRankingWorkflow>(_ => tv)
            .BuildServiceProvider();

    private static RankingScheduler Scheduler(
        ServiceProvider services,
        bool startup = false,
        TimeSpan? interval = null,
        IRankingProgressReporter? movieProgress = null,
        ITvRankingProgressReporter? tvProgress = null) =>
        new(services.GetRequiredService<IServiceScopeFactory>(),
            new()
            {
                RunOnStartup = startup,
                Interval = interval ?? TimeSpan.FromHours(1),
            },
            NullLogger<RankingScheduler>.Instance,
            movieProgress ?? new RankingProgressTracker(),
            new Automation.FixedMasterSwitch(false),
            tvProgress ?? new TvRankingProgressTracker());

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
