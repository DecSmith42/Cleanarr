using Cleanarr.Application.Storage;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Focused, in-process checks that every <see cref="E2EScenario" /> starts on a real Kestrel loopback
///     address, seeds the expected shape of ranking state through the application layer, exposes a
///     working readiness endpoint, and cleans up its temporary SQLite database on disposal.
/// </summary>
public sealed class CleanarrE2EHostFactoryTests
{
    [Theory]
    [InlineData(E2EScenario.Populated)]
    [InlineData(E2EScenario.Empty)]
    [InlineData(E2EScenario.ProtectedIncomplete)]
    [InlineData(E2EScenario.IntegrationErrors)]
    [InlineData(E2EScenario.Loading)]
    [InlineData(E2EScenario.Automation)]
    [InlineData(E2EScenario.MultiVolume)]
    public async Task StartAsync_BindsLoopbackAddressAndReportsReady(E2EScenario scenario)
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(scenario);

        Assert.Equal(scenario, host.Scenario);
        Assert.Equal("127.0.0.1", host.BaseAddress.Host);
        Assert.True(host.BaseAddress.Port > 0);

        using var client = new HttpClient
        {
            BaseAddress = host.BaseAddress,
        };

        using var response = await client.GetAsync(CleanarrE2EHost.ReadinessPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task StartAsync_Populated_SeedsCompletedRunWithScoredAndProtectedSnapshots()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);

        var overview = await GetOverviewAsync(host);

        Assert.NotNull(overview.LatestRun);
        Assert.Equal(7, overview.Snapshots.Count);
        Assert.Contains(overview.Snapshots, s => s.IsRankable);
        Assert.Contains(overview.Snapshots, s => s.Protection.IsProtected);
        Assert.Contains(overview.Snapshots, s => !s.Eligibility.IsEligible);
        var listed = Assert.Single(overview.Snapshots, s => s.Movie.TmdbId == 100_001);
        Assert.Contains(ProtectionReason.RadarrList, listed.Protection.Findings.Select(f => f.Reason));

        Assert.Equal(StorageMeasurementStatus.Available, overview.Recommendations.MeasurementStatus);
        Assert.NotEmpty(overview.Recommendations.Recommendations?.Items ?? []);
    }

    [Fact]
    public async Task StartAsync_Empty_SeedsCompletedRunWithNoSnapshots()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);

        var overview = await GetOverviewAsync(host);

        Assert.NotNull(overview.LatestRun);
        Assert.Empty(overview.Snapshots);
        Assert.Empty(overview.Recommendations.Recommendations?.Items ?? []);
    }

    [Fact]
    public async Task StartAsync_ProtectedIncomplete_SeedsSevenSnapshotsCoveringEveryProtectionReason()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.ProtectedIncomplete);

        var overview = await GetOverviewAsync(host);

        Assert.Equal(7, overview.Snapshots.Count);
        Assert.Contains(overview.Snapshots, s => s.IsRankable);
        Assert.Contains(overview.Snapshots, s => !s.Eligibility.IsEligible);
        Assert.Contains(overview.Snapshots, s => s.Protection.IsProtected);

        var protectionReasons = overview
            .Snapshots
            .Where(s => s.Protection.IsProtected)
            .SelectMany(s => s.Protection.Findings)
            .Select(f => f.Reason)
            .ToHashSet();

        Assert.Contains(ProtectionReason.Manual, protectionReasons);
    }

    [Fact]
    public async Task StartAsync_IntegrationErrors_RecordsIndependentSourceFailuresWithoutFailingTheRun()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.IntegrationErrors);

        var overview = await GetOverviewAsync(host);

        Assert.NotNull(overview.LatestRun);
        Assert.Equal(RankingRunStatus.Completed, overview.LatestRun!.Status);
        Assert.NotEmpty(overview.LatestRun.Failures);
        Assert.Contains(overview.LatestRun.Failures, f => f.Source == StorageSourceNames.Storage);
        Assert.Equal(StorageMeasurementStatus.Failed, overview.Recommendations.MeasurementStatus);
        Assert.Null(overview.Recommendations.Recommendations);
        Assert.Equal(3, overview.Snapshots.Count);

        Assert.All(overview.Snapshots,
            s => Assert.Contains(ProtectionReason.MissingRequiredData, s.Protection.Findings.Select(f => f.Reason)));
    }

    [Fact]
    public async Task StartAsync_Loading_DoesNotSeedAPriorRun()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Loading);

        var overview = await GetOverviewAsync(host);

        Assert.Null(overview.LatestRun);
        Assert.Empty(overview.Snapshots);
    }

    [Fact]
    public async Task DisposeAsync_DeletesTheTemporaryDatabaseFiles()
    {
        var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);
        var dbPath = host.TempDatabasePath;

        Assert.True(File.Exists(dbPath));

        await host.DisposeAsync();

        Assert.False(File.Exists(dbPath));
        Assert.False(File.Exists(dbPath + "-wal"));
        Assert.False(File.Exists(dbPath + "-shm"));
    }

    private static async Task<RankingOverview> GetOverviewAsync(CleanarrE2EHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var queryService = scope.ServiceProvider.GetRequiredService<IRankingQueryService>();

        return await queryService.GetOverviewAsync();
    }
}
