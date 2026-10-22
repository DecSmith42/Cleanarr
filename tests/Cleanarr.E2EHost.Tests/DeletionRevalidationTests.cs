using System.Globalization;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Movies;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;

namespace Cleanarr.E2EHost.Tests;

/// <summary>
///     Exercises execution-time deletion revalidation through the production application and persistence
///     composition, against the Populated scenario's synthetic Radarr data and a real migrated SQLite database.
/// </summary>
public sealed class DeletionRevalidationTests
{
    [Fact]
    public async Task ProtectingARecommendedMovie_DropsItFromRecommendationsAndVetoesItsDeletion()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        await using var scope = host.Services.CreateAsyncScope();
        var query = scope.ServiceProvider.GetRequiredService<IRankingQueryService>();
        var target = (await GetRecommendedMoviesAsync(query))[0];

        await scope
            .ServiceProvider
            .GetRequiredService<IRankingSettingsService>()
            .AddOrUpdateProtectionRuleAsync(new()
            {
                Reason = ProtectionReason.AllowlistedMovie,
                ExternalId = target.TmdbId.ToString(CultureInfo.InvariantCulture),
                DisplayLabel = "Protected after ranking",
            });

        Assert.DoesNotContain(await GetRecommendedMoviesAsync(query), movie => movie.TmdbId == target.TmdbId);

        var refused = await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(target.RadarrId!.Value, target.TmdbId));

        Assert.Contains(nameof(ProtectionReason.AllowlistedMovie), refused.Message);
        Assert.Empty(radarr.DeletedMovieIds);
    }

    [Fact]
    public async Task DeletingAnUnprotectedRecommendedMovie_PassesRevalidationAndDeletes()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        await using var scope = host.Services.CreateAsyncScope();
        var target = (await GetRecommendedMoviesAsync(scope.ServiceProvider.GetRequiredService<IRankingQueryService>()))[0];

        await scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(target.RadarrId!.Value, target.TmdbId);

        Assert.Equal([target.RadarrId.Value], radarr.DeletedMovieIds);
    }

    [Fact]
    public async Task OverviewExcludingDeletedMovies_DropsThemFromSnapshotsAndRecommendations()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        await using var scope = host.Services.CreateAsyncScope();
        var query = scope.ServiceProvider.GetRequiredService<IRankingQueryService>();
        var deleted = (await GetRecommendedMoviesAsync(query))[0].TmdbId;

        var overview = await query.GetOverviewAsync(new HashSet<int> { deleted });

        // Recalculation itself is covered by RankingQueryServiceTests; Populated has a single recommendable movie.
        Assert.Equal(StorageMeasurementStatus.Available, overview.Recommendations.MeasurementStatus);
        Assert.DoesNotContain(overview.Snapshots, snapshot => snapshot.Movie.TmdbId == deleted);
        Assert.DoesNotContain(overview.Recommendations.Recommendations!.Items, item => item.Movie.TmdbId == deleted);
    }

    [Fact]
    public async Task DeletingAMovieOnAnImportList_IsRefused()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        var listed = Assert.Single(overview.Snapshots, s => s.Movie.TmdbId == 100_001).Movie;

        var refused = await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(listed.RadarrId!.Value, listed.TmdbId));

        Assert.Contains(nameof(ProtectionReason.RadarrList), refused.Message);
        Assert.Empty(radarr.DeletedMovieIds);
    }

    [Fact]
    public async Task TvDeletion_RefusesAProtectedSeriesAndDeletesAnEligibleOne()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
        await using var scope = host.Services.CreateAsyncScope();
        var management = scope.ServiceProvider.GetRequiredService<ISonarrSeriesManagementService>();

        var snapshots = (await scope
                .ServiceProvider
                .GetRequiredService<ITvRankingQueryService>()
                .GetOverviewAsync())
            .Snapshots;

        var continuing = Assert.Single(snapshots, s => s.SonarrId == SeriesFixture.ContinuingId);
        var unwatched = Assert.Single(snapshots, s => s.SonarrId == SeriesFixture.UnwatchedId);

        var refused = await Assert.ThrowsAsync<DeletionRefusedException>(() =>
            management.DeleteSeriesAsync(continuing.SonarrId, continuing.TvdbId, continuing.TmdbId));

        Assert.Contains("continuing-series", refused.Message);
        Assert.Empty(sonarr.DeletedSeriesIds);

        await management.DeleteSeriesAsync(unwatched.SonarrId, unwatched.TvdbId, unwatched.TmdbId);

        Assert.Equal(SeriesFixture.UnwatchedId, Assert.Single(sonarr.DeletedSeriesIds));
    }

    private static async Task<IReadOnlyList<MovieIdentity>> GetRecommendedMoviesAsync(
        IRankingQueryService query)
    {
        var overview = await query.GetOverviewAsync();

        return overview
            .Recommendations
            .Recommendations
            ?.Items
            .Select(item => item.Movie)
            .ToList() ?? [];
    }
}
