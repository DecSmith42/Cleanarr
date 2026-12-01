namespace Cleanarr.Persistence.Tests;

public sealed class RankingRunRepositoryTests : IDisposable
{
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    private RankingRunRepository CreateRepository() =>
        new(_fixture.CreateContext());

    [Fact]
    public async Task GetLatestAsync_WhenNoRunsExist_ReturnsNull()
    {
        var repository = CreateRepository();

        var result = await repository.GetLatestAsync();

        Assert.Null(result);
    }

    [Fact]
    public async Task StartRunAsync_ThenCompleteRunAsync_ReflectsCompletedStatusAndTotals()
    {
        var repository = CreateRepository();
        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var completed = started.AddMinutes(5);

        var runId = await repository.StartRunAsync(3, started);
        await repository.CompleteRunAsync(runId, completed, 500, 1000, completed, 4, 999);

        var latest = await repository.GetLatestAsync();

        Assert.NotNull(latest);
        Assert.Equal(runId, latest.RunId);
        Assert.Equal(RankingRunStatus.Completed, latest.Status);
        Assert.Equal(3, latest.PolicyVersion);
        Assert.Equal(completed, latest.CompletedUtc);
        Assert.Equal(500, latest.StorageFreeBytes);
        Assert.Equal(4, latest.RecommendationItemCount);
        Assert.Empty(latest.Failures);
    }

    [Fact]
    public async Task FailRunAsync_RecordsStatusAndSourceFailures()
    {
        var repository = CreateRepository();
        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var failedAt = started.AddMinutes(1);

        var runId = await repository.StartRunAsync(1, started);

        await repository.FailRunAsync(runId,
            failedAt,
            [
                new()
                {
                    Source = "Tautulli",
                    ErrorMessage = "Unreachable",
                    OccurredUtc = failedAt,
                },
            ]);

        var latest = await repository.GetLatestAsync();

        Assert.NotNull(latest);
        Assert.Equal(RankingRunStatus.Failed, latest.Status);
        var failure = Assert.Single(latest.Failures);
        Assert.Equal("Tautulli", failure.Source);
        Assert.Equal("Unreachable", failure.ErrorMessage);
    }

    [Fact]
    public async Task GetLatestAsync_ReturnsRunWithMostRecentStartedUtc()
    {
        var repository = CreateRepository();
        await repository.StartRunAsync(1, new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var newerRunId = await repository.StartRunAsync(2, new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var latest = await repository.GetLatestAsync();

        Assert.NotNull(latest);
        Assert.Equal(newerRunId, latest.RunId);
    }

    [Fact]
    public async Task GetLatestCompletedAsync_SkipsNewerRunningAndFailedRunsAndKeepsFailureSeverities()
    {
        var repository = CreateRepository();
        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var olderCompleted = await repository.StartRunAsync(1, started);
        await repository.CompleteRunAsync(olderCompleted, started.AddMinutes(1), 1, 2, started, 0, 0);

        var completed = await repository.StartRunAsync(2, started.AddHours(1));

        await repository.CompleteRunAsync(completed,
            started.AddHours(1).AddMinutes(5),
            500,
            1_000,
            started.AddHours(1),
            1,
            100,
            [
                new()
                {
                    Source = "Seerr",
                    ErrorMessage = "Unreachable",
                    OccurredUtc = started.AddHours(1),
                    Severity = SourceFailureSeverity.Informational,
                },
                new()
                {
                    Source = "Tmdb",
                    ErrorMessage = "Unreachable",
                    OccurredUtc = started.AddHours(1),
                    Severity = SourceFailureSeverity.Blocking,
                },
            ]);

        var failed = await repository.StartRunAsync(3, started.AddHours(2));
        await repository.FailRunAsync(failed, started.AddHours(2).AddMinutes(1), []);
        await repository.StartRunAsync(4, started.AddHours(3));

        var latest = await repository.GetLatestCompletedAsync();

        Assert.NotNull(latest);
        Assert.Equal(completed, latest.RunId);
        Assert.Equal(RankingRunStatus.Completed, latest.Status);
        Assert.Equal(2, latest.PolicyVersion);

        Assert.Equal([("Seerr", SourceFailureSeverity.Informational), ("Tmdb", SourceFailureSeverity.Blocking)],
            latest
                .Failures
                .OrderBy(f => f.Source, StringComparer.Ordinal)
                .Select(f => (f.Source, f.Severity)));

        // The latest of any status is still the running one.
        Assert.Equal(RankingRunStatus.Running, (await repository.GetLatestAsync())!.Status);
    }

    [Fact]
    public async Task GetLatestCompletedAsync_WhenNoRunCompleted_ReturnsNull()
    {
        var repository = CreateRepository();
        var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Null(await repository.GetLatestCompletedAsync());

        var failed = await repository.StartRunAsync(1, started);
        await repository.FailRunAsync(failed, started.AddMinutes(1), []);
        await repository.StartRunAsync(2, started.AddHours(1));

        Assert.Null(await repository.GetLatestCompletedAsync());
    }

    [Fact]
    public async Task CompleteRunAsync_WhenRunDoesNotExist_Throws()
    {
        var repository = CreateRepository();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.CompleteRunAsync(Guid.NewGuid(), DateTimeOffset.UtcNow, null, null, null, null, null));
    }
}
