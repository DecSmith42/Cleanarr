using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Storage;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     The <see cref="E2EScenario.MultiVolume" /> scenario seeds both libraries in volume mode through the real
///     workflows, and every other scenario stays in legacy mode. Asserted through application services, not the browser.
/// </summary>
public sealed class MultiVolumeScenarioTests
{
    [Fact]
    public async Task MultiVolume_RegistersVolumeModeAndNoSinglePathProvider()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.MultiVolume);

        var layout = host.Services.GetRequiredService<StorageLayout>();
        Assert.False(layout.IsLegacy);
        Assert.NotNull(layout.Fingerprint);

        Assert.Equal([MultiVolumeScenario.DiskA, MultiVolumeScenario.DiskB, MultiVolumeScenario.DiskC, MultiVolumeScenario.DiskD],
            layout.Volumes.Select(volume => volume.Name.Value));

        Assert.IsType<FakeStorageVolumeMeasurementService>(
            host.Services.GetRequiredService<IStorageVolumeMeasurementService>());

        Assert.IsType<NullStorageMeasurementProvider>(host.Services.GetRequiredService<IStorageMeasurementProvider>());
        Assert.IsType<NullTvStorageMeasurementProvider>(host.Services.GetRequiredService<ITvStorageMeasurementProvider>());
    }

    [Fact]
    public async Task MultiVolume_MovieOverviewIsPerVolumeWithUnallocatedMovies()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.MultiVolume);
        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        var recommendations = overview.Recommendations;
        Assert.Equal(StorageMeasurementStatus.PerVolume, recommendations.MeasurementStatus);

        Assert.Equal([MultiVolumeScenario.DiskA, MultiVolumeScenario.DiskB, MultiVolumeScenario.DiskCAndDGroup],
            recommendations.Volumes.Select(group => group.GroupName));

        var diskA = recommendations.Volumes[0];
        Assert.Equal(StorageVolumeStatus.Available, diskA.Status);
        Assert.Equal(MultiVolumeScenario.DiskAFreeBytes, diskA.FreeBytes);
        Assert.False(diskA.IdenticalFiguresWarning);

        // The deficit exceeds every rankable movie on disk_a, so all three are recommended in score order, and nothing
        // else is: delete through rank 2 on disk_a deletes exactly A1 and A2.
        Assert.Equal(
            [MultiVolumeScenario.MovieA1TmdbId, MultiVolumeScenario.MovieA2TmdbId, MultiVolumeScenario.MovieA3TmdbId],
            diskA
                .Set!
                .Items
                .Select(item => item.Movie.TmdbId));

        var diskB = recommendations.Volumes[1];
        Assert.Equal(StorageVolumeStatus.Failed, diskB.Status);
        Assert.Equal(StorageVolumeFailureCategory.MeasurementFailed, diskB.FailureCategory);
        Assert.Null(diskB.Set);

        var diskCAndD = recommendations.Volumes[2];
        Assert.Equal(StorageVolumeStatus.Available, diskCAndD.Status);
        Assert.Equal([MultiVolumeScenario.DiskC, MultiVolumeScenario.DiskD], diskCAndD.Members.Select(m => m.Value));
        Assert.Equal(MultiVolumeScenario.DiskCAndDFreeBytes, diskCAndD.FreeBytes);

        Assert.Equal(
            [MultiVolumeScenario.MovieC1TmdbId, MultiVolumeScenario.MovieD1TmdbId, MultiVolumeScenario.MovieC2TmdbId],
            diskCAndD
                .Set!
                .Items
                .Select(item => item.Movie.TmdbId));

        Assert.Equal(
            [
                new UnallocatedItem(MultiVolumeScenario.MovieB1TmdbId, StorageAllocationCode.Allocated),
                new UnallocatedItem(MultiVolumeScenario.MovieUnmappedTmdbId, StorageAllocationCode.Unmapped),
            ],
            recommendations.Unallocated.OrderBy(item => item.TmdbId));

        // The protected movie on disk_a is ranked but not rankable, so it is in no set and not listed as unallocated.
        var protectedMovie = Assert.Single(overview.Snapshots,
            snapshot => snapshot.Movie.TmdbId == MultiVolumeScenario.MovieAProtectedTmdbId);

        Assert.False(protectedMovie.IsRankable);
    }

    [Fact]
    public async Task MultiVolume_MovieRunCompletesInVolumeModeWithStorageFailures()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.MultiVolume);
        await using var scope = host.Services.CreateAsyncScope();
        var layout = host.Services.GetRequiredService<StorageLayout>();

        var run = await scope
            .ServiceProvider
            .GetRequiredService<IRankingRunStore>()
            .GetLatestAsync();

        Assert.NotNull(run);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.Equal(layout.Fingerprint, run.StorageLayoutFingerprint);
        Assert.Null(run.StorageFreeBytes);

        Assert.Equal([MultiVolumeScenario.DiskA, MultiVolumeScenario.DiskB, MultiVolumeScenario.DiskC, MultiVolumeScenario.DiskD],
            run.VolumeMeasurements.Select(volume => volume.VolumeName.Value));

        Assert.Equal([MultiVolumeScenario.DiskA, null, MultiVolumeScenario.DiskCAndDGroup, MultiVolumeScenario.DiskCAndDGroup],
            run.VolumeMeasurements.Select(volume => volume.GroupName));

        // Radarr maps to disk_b, so its failure blocks; the unmapped movie gives one informational allocation failure.
        var storage = Assert.Single(run.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal(SourceFailureSeverity.Blocking, storage.Severity);
        Assert.Contains(MultiVolumeScenario.DiskB, storage.ErrorMessage, StringComparison.Ordinal);

        var allocation = Assert.Single(run.Failures, failure => failure.Source == StorageSourceNames.StorageAllocation);
        Assert.Equal(SourceFailureSeverity.Informational, allocation.Severity);
        Assert.StartsWith("1 ", allocation.ErrorMessage, StringComparison.Ordinal);

        var allocations = await scope
            .ServiceProvider
            .GetRequiredService<IRankingSnapshotStore>()
            .GetAllocationsAsync(run.RunId);

        Assert.Equal(MultiVolumeScenario.DiskA, allocations[MultiVolumeScenario.MovieAProtectedTmdbId].Volume?.Value);
        Assert.Equal(MultiVolumeScenario.DiskB, allocations[MultiVolumeScenario.MovieB1TmdbId].Volume?.Value);
        Assert.Equal(MultiVolumeScenario.DiskD, allocations[MultiVolumeScenario.MovieD1TmdbId].Volume?.Value);
        Assert.Equal(StorageAllocationCode.Unmapped, allocations[MultiVolumeScenario.MovieUnmappedTmdbId].Code);
    }

    [Fact]
    public async Task MultiVolume_TvOverviewIsPerVolumeAndRunCompletesInVolumeMode()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.MultiVolume);
        await using var scope = host.Services.CreateAsyncScope();
        var layout = host.Services.GetRequiredService<StorageLayout>();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        var recommendations = overview.Recommendations;
        Assert.True(recommendations.IsPerVolume);
        Assert.False(recommendations.IsAvailable);

        var diskA = Assert.Single(recommendations.Volumes, group => group.GroupName == MultiVolumeScenario.DiskA);
        Assert.Equal(StorageVolumeStatus.Available, diskA.Status);

        Assert.Equal([MultiVolumeScenario.SeriesA2SonarrId, MultiVolumeScenario.SeriesA1SonarrId],
            diskA
                .Items
                .Select(item => item.SonarrId));

        var diskCAndD = Assert.Single(recommendations.Volumes,
            group => group.GroupName == MultiVolumeScenario.DiskCAndDGroup);

        Assert.Equal(StorageVolumeStatus.Available, diskCAndD.Status);

        Assert.Equal([MultiVolumeScenario.SeriesD1SonarrId, MultiVolumeScenario.SeriesC1SonarrId],
            diskCAndD
                .Items
                .Select(item => item.SonarrId));

        Assert.DoesNotContain(recommendations.Volumes, group => group.Members.Any(m => m.Value == MultiVolumeScenario.DiskB));

        Assert.Equal(new TvUnallocatedSeries(MultiVolumeScenario.SeriesNoPathSonarrId, StorageAllocationCode.PathMissing),
            Assert.Single(recommendations.Unallocated));

        Assert.False(overview.SeasonRecommendations.IsAvailable);

        var run = overview.LatestRun;
        Assert.NotNull(run);
        Assert.Equal(RankingRunStatus.Completed, run.Status);
        Assert.Equal(layout.Fingerprint, run.StorageLayoutFingerprint);
        Assert.Equal(4, run.VolumeMeasurements.Count);

        // Sonarr maps nothing to disk_b, so its failure is informational on the TV run.
        var storage = Assert.Single(run.Failures, failure => failure.Source == StorageSourceNames.Storage);
        Assert.Equal(SourceFailureSeverity.Informational, storage.Severity);

        var allocation = Assert.Single(run.Failures, failure => failure.Source == StorageSourceNames.StorageAllocation);
        Assert.Equal(SourceFailureSeverity.Informational, allocation.Severity);
    }

    [Fact]
    public async Task MultiVolume_LayoutChangedMovieRun_WithholdsEveryGroup()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.MultiVolume);
        var original = await GetLatestMovieRunAsync(host);

        var runId = await MultiVolumeScenario.SeedLayoutChangedMovieRunAsync(host.Services);

        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal(runId, overview.LatestRun?.RunId);
        Assert.NotEqual(original.RunId, runId);
        Assert.Equal(MultiVolumeScenario.ChangedLayoutFingerprint, overview.LatestRun?.StorageLayoutFingerprint);
        Assert.All(overview.Snapshots, snapshot => Assert.Equal(runId, snapshot.RunId));
        Assert.Equal(original.SnapshotCount, overview.Snapshots.Count);
        Assert.Equal(StorageMeasurementStatus.RankingOutdated, overview.Recommendations.MeasurementStatus);
        Assert.Equal(StorageVolumeMode.LayoutChangedReason, overview.Recommendations.WithheldReason);
        Assert.Empty(overview.Recommendations.Volumes);
    }

    [Fact]
    public async Task MultiVolume_LayoutChangedTvRun_WithholdsEveryGroup()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.MultiVolume);

        var runId = await MultiVolumeScenario.SeedLayoutChangedTvRunAsync(host.Services);

        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal(runId, overview.LatestRun?.RunId);
        Assert.Equal(runId, overview.SnapshotRun?.RunId);
        Assert.Equal(MultiVolumeScenario.ChangedLayoutFingerprint, overview.LatestRun?.StorageLayoutFingerprint);
        Assert.Equal(5, overview.Snapshots.Count);
        Assert.False(overview.Recommendations.IsAvailable);
        Assert.Equal(StorageVolumeMode.LayoutChangedReason, overview.Recommendations.UnavailableReason);
        Assert.Empty(overview.Recommendations.Volumes);
    }

    [Fact]
    public async Task MultiVolume_MeasurementChangesReachTheNextOverview()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.MultiVolume);

        var measurements = Assert.IsType<FakeStorageVolumeMeasurementService>(
            host.Services.GetRequiredService<IStorageVolumeMeasurementService>());

        measurements.FailVolume(MultiVolumeScenario.DiskA);
        measurements.SetIdentity(MultiVolumeScenario.DiskD, "synthetic-volume-d");

        await using var scope = host.Services.CreateAsyncScope();

        var movies = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal(
            [MultiVolumeScenario.DiskA, MultiVolumeScenario.DiskB, MultiVolumeScenario.DiskC, MultiVolumeScenario.DiskD],
            movies.Recommendations.Volumes.Select(group => group.GroupName));

        Assert.Equal(
            [StorageVolumeStatus.Failed, StorageVolumeStatus.Failed, StorageVolumeStatus.Available, StorageVolumeStatus.Available],
            movies.Recommendations.Volumes.Select(group => group.Status));

        Assert.Equal([MultiVolumeScenario.MovieD1TmdbId],
            movies.Recommendations.Volumes[3].Set!.Items.Select(item => item.Movie.TmdbId));

        var tv = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal([MultiVolumeScenario.DiskA, MultiVolumeScenario.DiskC, MultiVolumeScenario.DiskD],
            tv.Recommendations.Volumes.Select(group => group.GroupName));

        Assert.Equal(StorageVolumeStatus.Failed, tv.Recommendations.Volumes[0].Status);
    }

    [Theory]
    [InlineData(E2EScenario.Populated)]
    [InlineData(E2EScenario.Automation)]
    public async Task OtherScenarios_StayInLegacyMode(E2EScenario scenario)
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(scenario);

        Assert.True(host.Services.GetRequiredService<StorageLayout>().IsLegacy);

        Assert.IsType<UnconfiguredStorageVolumeMeasurementService>(
            host.Services.GetRequiredService<IStorageVolumeMeasurementService>());

        Assert.IsType<FakeStorageMeasurementProvider>(host.Services.GetRequiredService<IStorageMeasurementProvider>());
        Assert.IsType<FakeTvStorageMeasurementProvider>(host.Services.GetRequiredService<ITvStorageMeasurementProvider>());

        await using var scope = host.Services.CreateAsyncScope();

        var run = await scope
            .ServiceProvider
            .GetRequiredService<IRankingRunStore>()
            .GetLatestAsync();

        Assert.NotNull(run);
        Assert.Null(run.StorageLayoutFingerprint);
        Assert.Empty(run.VolumeMeasurements);
    }

    private static async Task<(Guid RunId, int SnapshotCount)> GetLatestMovieRunAsync(CleanarrE2EHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, overview.Recommendations.MeasurementStatus);

        return (overview.LatestRun!.RunId, overview.Snapshots.Count);
    }
}
