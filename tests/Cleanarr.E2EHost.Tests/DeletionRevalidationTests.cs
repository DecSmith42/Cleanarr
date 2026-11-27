using System.Globalization;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.Authentication;
using Cleanarr.Domain.Movies;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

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
        await using var scope = CreateSignedInScope(host);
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
            .DeleteMovieAsync(target.RadarrId!.Value, target.TmdbId, DeletionTrigger.SingleRow));

        Assert.Contains(nameof(ProtectionReason.AllowlistedMovie), refused.Message);
        Assert.Empty(radarr.DeletedMovieIds);

        var audit = Assert.Single(await GetAuditTrailAsync(scope));
        Assert.Equal(DeletionAuditOutcome.Refused, audit.Outcome);
        Assert.Equal(refused.Reasons, audit.RefusalReasons);
        Assert.Equal(target.TmdbId, audit.TmdbId);
        Assert.False(audit.DeleteRequestSent);
        Assert.NotNull(audit.Ranking);
    }

    [Fact]
    public async Task DeletingAnUnprotectedRecommendedMovie_PassesRevalidationAndDeletes()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        await using var scope = CreateSignedInScope(host);
        var query = scope.ServiceProvider.GetRequiredService<IRankingQueryService>();
        var target = (await GetRecommendedMoviesAsync(query))[0];
        var ranked = Assert.Single((await query.GetOverviewAsync()).Snapshots, s => s.Movie.TmdbId == target.TmdbId);

        await scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(target.RadarrId!.Value, target.TmdbId, DeletionTrigger.SingleRow);

        Assert.Equal([target.RadarrId.Value], radarr.DeletedMovieIds);

        // The audit entry is read back from the migrated SQLite database, not an in-memory double.
        var audit = Assert.Single(await GetAuditTrailAsync(scope));
        Assert.Equal(DeletionAuditOutcome.Deleted, audit.Outcome);
        Assert.Equal(DeletionMediaKind.Movie, audit.MediaKind);
        Assert.Equal(DeletionTrigger.SingleRow, audit.Trigger);
        Assert.Equal(target.RadarrId.Value, audit.ManagerId);
        Assert.Equal(target.TmdbId, audit.TmdbId);
        Assert.Equal(ranked.MovieTitle, audit.Title);
        Assert.True(audit.DeleteRequestSent);
        Assert.NotNull(audit.CompletedUtc);
        Assert.Null(audit.FailureCategory);

        var ranking = Assert.IsType<DeletionAuditRanking>(audit.Ranking);
        Assert.Equal(ranked.RunId, ranking.RunId);
        Assert.Equal(ranked.PolicyVersion, ranking.PolicyVersion);
        Assert.Equal(ranked.Score!.TotalScore, ranking.TotalScore);

        Assert.Equal(ranked.Score.Contributions.Select(c => (c.RuleId, c.WeightedContribution)),
            ranking.Contributions.Select(c => (c.RuleId, c.WeightedValue)));
    }

    [Fact]
    public async Task DeletingWhenTheRadarrRecordNowBelongsToAnotherMovie_AuditsAnIdentityChange()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        await using var scope = CreateSignedInScope(host);
        var query = scope.ServiceProvider.GetRequiredService<IRankingQueryService>();
        var target = (await GetRecommendedMoviesAsync(query))[0];

        var other = (await query.GetOverviewAsync())
            .Snapshots
            .First(s => s.Movie.TmdbId != target.TmdbId);

        await Assert.ThrowsAsync<DeletionIdentityChangedException>(() => scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(target.RadarrId!.Value, other.Movie.TmdbId, DeletionTrigger.SingleRow));

        Assert.Empty(radarr.DeletedMovieIds);

        var audit = Assert.Single(await GetAuditTrailAsync(scope));
        Assert.Equal(DeletionAuditOutcome.IdentityChanged, audit.Outcome);
        Assert.Equal(target.RadarrId!.Value, audit.ManagerId);
        Assert.Equal(other.Movie.TmdbId, audit.TmdbId);
        Assert.Equal(other.MovieTitle, audit.Title);
        Assert.False(audit.DeleteRequestSent);
    }

    [Fact]
    public async Task OverviewExcludingDeletedMovies_DropsThemFromSnapshotsAndRecommendations()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        await using var scope = CreateSignedInScope(host);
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
        await using var scope = CreateSignedInScope(host);

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        var listed = Assert.Single(overview.Snapshots, s => s.Movie.TmdbId == 100_001).Movie;

        var refused = await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(listed.RadarrId!.Value, listed.TmdbId, DeletionTrigger.Bulk));

        Assert.Contains(nameof(ProtectionReason.RadarrList), refused.Message);
        Assert.Empty(radarr.DeletedMovieIds);

        var audit = Assert.Single(await GetAuditTrailAsync(scope));
        Assert.Equal(DeletionAuditOutcome.Refused, audit.Outcome);
        Assert.Equal(DeletionTrigger.Bulk, audit.Trigger);
        Assert.Contains(audit.RefusalReasons, reason => reason.Contains(nameof(ProtectionReason.RadarrList)));
    }

    [Fact]
    public async Task TvDeletion_RefusesAProtectedSeriesAndDeletesAnEligibleOne()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
        await using var scope = CreateSignedInScope(host);
        var management = scope.ServiceProvider.GetRequiredService<ISonarrSeriesManagementService>();

        var snapshots = (await scope
                .ServiceProvider
                .GetRequiredService<ITvRankingQueryService>()
                .GetOverviewAsync())
            .Snapshots;

        var continuing = Assert.Single(snapshots, s => s.SonarrId == SeriesFixture.ContinuingId);
        var unwatched = Assert.Single(snapshots, s => s.SonarrId == SeriesFixture.UnwatchedId);

        var refused = await Assert.ThrowsAsync<DeletionRefusedException>(() =>
            management.DeleteSeriesAsync(continuing.SonarrId,
                continuing.TvdbId,
                continuing.TmdbId,
                DeletionTrigger.Bulk));

        Assert.Contains("continuing-series", refused.Message);
        Assert.Empty(sonarr.DeletedSeriesIds);

        await management.DeleteSeriesAsync(unwatched.SonarrId,
            unwatched.TvdbId,
            unwatched.TmdbId,
            DeletionTrigger.SingleRow);

        Assert.Equal(SeriesFixture.UnwatchedId, Assert.Single(sonarr.DeletedSeriesIds));

        var trail = await GetAuditTrailAsync(scope);
        Assert.Equal([DeletionAuditOutcome.Deleted, DeletionAuditOutcome.Refused],
            trail.Select(entry => entry.Outcome));

        var deleted = trail[0];
        Assert.Equal(DeletionMediaKind.Series, deleted.MediaKind);
        Assert.Equal(DeletionTrigger.SingleRow, deleted.Trigger);
        Assert.Equal(unwatched.SonarrId, deleted.ManagerId);
        Assert.Equal(unwatched.TvdbId, deleted.TvdbId);
        Assert.Equal(unwatched.TmdbId, deleted.TmdbId);
        Assert.Equal(unwatched.Title, deleted.Title);
        Assert.Equal(unwatched.PolicyVersion, deleted.Ranking?.PolicyVersion);
        Assert.Equal(unwatched.TotalScore, deleted.Ranking?.TotalScore);

        var refusal = trail[1];
        Assert.Equal(DeletionTrigger.Bulk, refusal.Trigger);
        Assert.Equal(continuing.SonarrId, refusal.ManagerId);
        Assert.Equal(refused.Reasons, refusal.RefusalReasons);
    }

    [Fact]
    public async Task Delete_AfterRevokeAll_IsRefusedAndAudited()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());
        var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
        await using var scope = CreateSignedInScope(host);
        var target = (await GetRecommendedMoviesAsync(scope.ServiceProvider.GetRequiredService<IRankingQueryService>()))[0];

        var series = Assert.Single((await scope
                .ServiceProvider
                .GetRequiredService<ITvRankingQueryService>()
                .GetOverviewAsync())
            .Snapshots,
            snapshot => snapshot.SonarrId == SeriesFixture.UnwatchedId);

        host
            .Services
            .GetRequiredService<AdminSessions>()
            .RevokeAll();

        var movieRefusal = await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(target.RadarrId!.Value, target.TmdbId, DeletionTrigger.Bulk));

        var seriesRefusal = await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<ISonarrSeriesManagementService>()
            .DeleteSeriesAsync(series.SonarrId, series.TvdbId, series.TmdbId, DeletionTrigger.Bulk));

        Assert.Empty(radarr.DeletedMovieIds);
        Assert.Empty(sonarr.DeletedSeriesIds);

        var trail = await GetAuditTrailAsync(scope);

        Assert.Equal(2, trail.Count);

        Assert.All(trail,
            entry =>
            {
                Assert.Equal(DeletionAuditOutcome.Refused, entry.Outcome);
                Assert.False(entry.DeleteRequestSent);
                Assert.Equal(movieRefusal.Reasons, entry.RefusalReasons);
            });

        Assert.Equal(movieRefusal.Reasons, seriesRefusal.Reasons);
        Assert.Contains("session ended", Assert.Single(movieRefusal.Reasons));
    }

    [Fact]
    public async Task Delete_WithoutAuthenticationState_IsRefused()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var radarr = Assert.IsType<FakeRadarrClient>(host.Services.GetRequiredService<IRadarrClient>());

        // A plain scope never had a session set, unlike any circuit.
        await using var scope = host.Services.CreateAsyncScope();
        var target = (await GetRecommendedMoviesAsync(scope.ServiceProvider.GetRequiredService<IRankingQueryService>()))[0];

        await Assert.ThrowsAsync<DeletionRefusedException>(() => scope
            .ServiceProvider
            .GetRequiredService<IRadarrMovieManagementService>()
            .DeleteMovieAsync(target.RadarrId!.Value, target.TmdbId, DeletionTrigger.SingleRow));

        Assert.Empty(radarr.DeletedMovieIds);

        var audit = Assert.Single(await GetAuditTrailAsync(scope));
        Assert.Equal(DeletionAuditOutcome.Refused, audit.Outcome);
        Assert.False(audit.DeleteRequestSent);
    }

    /// <summary>Creates a scope carrying a real admin session, as a signed-in circuit's scope does.</summary>
    private static AsyncServiceScope CreateSignedInScope(CleanarrE2EHost host)
    {
        var scope = host.Services.CreateAsyncScope();

        var principal = host
            .Services
            .GetRequiredService<AdminSessions>()
            .CreatePrincipal(host.AdminUsername);

        var authenticationState = Assert.IsAssignableFrom<IHostEnvironmentAuthenticationStateProvider>(scope
            .ServiceProvider
            .GetRequiredService<AuthenticationStateProvider>());

        authenticationState.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));

        return scope;
    }

    private static Task<IReadOnlyList<DeletionAuditEntry>> GetAuditTrailAsync(AsyncServiceScope scope) =>
        scope
            .ServiceProvider
            .GetRequiredService<IDeletionAuditHistory>()
            .GetRecentAsync(50);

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
