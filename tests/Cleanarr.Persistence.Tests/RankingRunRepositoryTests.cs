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
    public async Task CompleteRunAsync_WhenRunDoesNotExist_Throws()
    {
        var repository = CreateRepository();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.CompleteRunAsync(Guid.NewGuid(), DateTimeOffset.UtcNow, null, null, null, null, null));
    }
}
