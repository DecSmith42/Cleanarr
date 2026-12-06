using Cleanarr.Application.Settings;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.E2EHost.Fakes;
using Cleanarr.E2EHost.Scenarios;
using Cleanarr.Sonarr;
using Cleanarr.Tautulli;

namespace Cleanarr.E2EHost.Tests;

public sealed class TvScenarioTests
{
    [Fact]
    public async Task TvSettings_RoundTripIndependentlyOfMoviePolicyAndProtections()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ITvRankingSettingsService>();
            var initial = await settings.GetPolicyAsync();

            await settings.SavePolicyAsync(initial with
            {
                ProtectContinuingSeries = false,
                LatestAiringGracePeriod = TimeSpan.FromDays(21),
                EpisodePlaysNormalizationCap = 88,
                DistinctViewersNormalizationCap = 12,
                StorageImpactNormalizationCapBytes = 90_000_000_000,
                RuleSettings = initial
                    .RuleSettings
                    .Select((rule, index) => index == 0
                        ? rule with
                        {
                            Weight = 2.5,
                        }
                        : rule)
                    .ToArray(),
            });

            await settings.SaveProtectionRuleAsync(new()
            {
                Kind = TvProtectionKind.Series,
                ExternalId = SeriesFixture.BaselineId,
                DisplayLabel = "Cobalt Observatory",
            });
        }

        await using var reload = host.Services.CreateAsyncScope();
        var tv = reload.ServiceProvider.GetRequiredService<ITvRankingSettingsService>();
        var policy = await tv.GetPolicyAsync();
        Assert.Equal(2, policy.PolicyVersion);
        Assert.False(policy.ProtectContinuingSeries);
        Assert.Equal(TimeSpan.FromDays(21), policy.LatestAiringGracePeriod);
        Assert.Equal(88, policy.EpisodePlaysNormalizationCap);
        Assert.Equal(12, policy.DistinctViewersNormalizationCap);
        Assert.Equal(90_000_000_000, policy.StorageImpactNormalizationCapBytes);
        Assert.Equal(2.5, policy.RuleSettings[0].Weight);
        Assert.Single(await tv.GetActiveProtectionRulesAsync());
        var movies = reload.ServiceProvider.GetRequiredService<IRankingSettingsService>();
        Assert.Equal(1, (await movies.GetScoringPolicyAsync()).Policy.PolicyVersion);
        Assert.Empty(await movies.GetActiveProtectionRulesAsync());
    }

    [Fact]
    public async Task Populated_AggregatesWholeSeriesWithoutMovieIdentityCollisions()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        await using var scope = host.Services.CreateAsyncScope();

        var tv = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        var movies = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal(SeriesFixture.SeriesCount, tv.Snapshots.Count);
        var baseline = Assert.Single(tv.Snapshots, row => row.SonarrId == SeriesFixture.BaselineId);
        Assert.Equal("Cobalt Observatory", baseline.Title);
        Assert.Equal(1_100_001, baseline.TvdbId);
        Assert.Equal(100_001, baseline.TmdbId);
        Assert.Equal(8_000_000_000, baseline.StoredBytes);
        Assert.Equal(3, baseline.StoredFileCount);
        Assert.Equal(4, baseline.StoredEpisodeCount);
        Assert.Equal(4, baseline.EpisodePlays);
        Assert.Equal(2, baseline.DistinctViewers);
        Assert.True(baseline.CanRecommend);
        Assert.Equal(6, baseline.Contributions.Count);
        Assert.True(tv.Recommendations.IsAvailable);
        Assert.Single(tv.Recommendations.Items, row => row.SonarrId == SeriesFixture.BaselineId);

        Assert.Equal(tv.Recommendations.Items.Count,
            tv
                .Recommendations
                .Items
                .Select(row => row.SonarrId)
                .Distinct()
                .Count());

        Assert.Contains(movies.Snapshots, row => row.Movie.TmdbId == baseline.TmdbId);
        Assert.Equal(StorageMeasurementStatus.Available, movies.Recommendations.MeasurementStatus);
    }

    [Fact]
    public async Task Populated_ProtectsContinuingRecentAndManualSeriesAndKeepsUnknownExplicit()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        foreach (var id in new[]
                 {
                     SeriesFixture.ContinuingId,
                     SeriesFixture.RecentlyAiredId,
                     SeriesFixture.RecentlyAddedId,
                     SeriesFixture.ManualId,
                 })
        {
            var row = Assert.Single(overview.Snapshots, row => row.SonarrId == id);
            Assert.True(row.IsProtected);
            Assert.False(row.CanRecommend);
            Assert.NotEmpty(row.ProtectionFindings);
        }

        var incomplete = Assert.Single(overview.Snapshots, row => row.SonarrId == SeriesFixture.IncompleteId);
        Assert.False(incomplete.CanRecommend);

        Assert.NotEmpty(incomplete
            .EligibilityFindings
            .Concat(incomplete.ProtectionFindings)
            .Concat(incomplete.ScoringFindings));

        var unwatched = Assert.Single(overview.Snapshots, row => row.SonarrId == SeriesFixture.UnwatchedId);
        Assert.Equal(0, unwatched.EpisodePlays);
        Assert.Null(unwatched.LastWatchedUtc);
    }

    [Fact]
    public async Task Empty_SeedsIndependentDefaultTvPolicyAndCompletedEmptyRun()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Empty);
        await using var scope = host.Services.CreateAsyncScope();

        var policy = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingSettingsService>()
            .GetPolicyAsync();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal(1, policy.PolicyVersion);
        Assert.True(policy.ProtectContinuingSeries);
        Assert.Equal(TimeSpan.FromDays(30), policy.LatestAiringGracePeriod);
        Assert.Equal(7, policy.RuleSettings.Count);

        Assert.False(Assert.Single(policy.RuleSettings, r => r.RuleId == SeriesRuleIds.RequesterUnwatched)
            .IsEnabled);

        Assert.NotNull(overview.LatestRun);
        Assert.Equal(RankingRunStatus.Completed, overview.LatestRun.Status);
        Assert.Empty(overview.Snapshots);
        Assert.Empty(overview.Recommendations.Items);
    }

    [Fact]
    public async Task IntegrationErrors_PreservesInventoryButWithholdsRecommendations()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.IntegrationErrors);
        await using var scope = host.Services.CreateAsyncScope();

        var overview = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        Assert.Equal(SeriesFixture.SeriesCount, overview.Snapshots.Count);
        Assert.NotNull(overview.LatestRun);
        Assert.NotEmpty(overview.LatestRun.Failures);
        Assert.False(overview.Recommendations.IsAvailable);
        Assert.Empty(overview.Recommendations.Items);
        Assert.All(overview.Snapshots, row => Assert.False(row.CanRecommend));
    }

    [Fact]
    public async Task ProtectedIncomplete_MissingTvStorageDoesNotBlockMovieStorageOrTvRanking()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.ProtectedIncomplete);
        await using var scope = host.Services.CreateAsyncScope();

        var tv = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        var movies = await scope
            .ServiceProvider
            .GetRequiredService<IRankingQueryService>()
            .GetOverviewAsync();

        Assert.Contains(tv.Snapshots, row => row.CanRecommend);
        var incomplete = Assert.Single(tv.Snapshots, row => row.SonarrId == SeriesFixture.IncompleteId);
        Assert.False(incomplete.InventoryComplete);
        Assert.False(incomplete.CanRecommend);
        Assert.False(tv.Recommendations.IsAvailable);
        Assert.NotEmpty(tv.Recommendations.UnavailableReason ?? string.Empty);
        Assert.Equal(StorageMeasurementStatus.Available, movies.Recommendations.MeasurementStatus);
    }

    [Fact]
    public async Task Loading_LeavesTvWithoutAPriorRun()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Loading);
        await using var scope = host.Services.CreateAsyncScope();

        var tv = await scope
            .ServiceProvider
            .GetRequiredService<ITvRankingQueryService>()
            .GetOverviewAsync();

        Assert.Null(tv.LatestRun);
        Assert.Empty(tv.Snapshots);
    }

    [Fact]
    public async Task FakeIntegrations_ExposeSeriesAndFileDeletionOnlyAndRetainAllOwnedSeasonsAndSpecials()
    {
        await using var host = await CleanarrE2EHostFactory.StartAsync(E2EScenario.Populated);
        var sonarr = Assert.IsType<FakeSonarrClient>(host.Services.GetRequiredService<ISonarrClient>());
        var tautulli = Assert.IsType<FakeTautulliClient>(host.Services.GetRequiredService<ITautulliClient>());
        var episodes = await sonarr.GetEpisodesAsync(SeriesFixture.BaselineId);
        var files = await sonarr.GetEpisodeFilesAsync(SeriesFixture.BaselineId);
        Assert.Contains(episodes, episode => episode.SeasonNumber == 0 && episode.Monitored == false);
        Assert.Equal(3, files.Count);
        Assert.Equal(4, episodes.Count);
        Assert.Equal(2, episodes.Count(episode => episode.EpisodeFileId == files[0].Id));
        Assert.Equal(3, tautulli.ShowMetadata.Count);

        // Design 06 PR 4 adds the file-level DELETE for season cleanup; nothing deletes individual episodes.
        Assert.Equal([nameof(ISonarrClient.DeleteEpisodeFileAsync), nameof(ISonarrClient.DeleteSeriesAsync)],
            typeof(ISonarrClient)
                .GetMethods()
                .Where(method => method.Name.Contains("Delete", StringComparison.OrdinalIgnoreCase))
                .Select(method => method.Name)
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SeasonWrites_AreReachableOnlyThroughTheSeasonService()
    {
        // Design 06 PR 5: the file DELETE, the monitoring change and the stepped auditor are called only by their own
        // definitions, the E2E fake and the season management service. Pages reach them through the service alone.
        string[] allowed =
        [
            Path.Combine("Cleanarr.Application", "Television", "ISonarrSeasonManagementService.cs"),
            Path.Combine("Cleanarr.Application", "Television", "SonarrSeasonManagementService.cs"),
            Path.Combine("Cleanarr.Sonarr", "ISonarrClient.cs"),
            Path.Combine("Cleanarr.Sonarr", "SonarrClient.cs"),
            Path.Combine("Cleanarr.E2EHost", "Fakes", "FakeSonarrClient.cs"),
            Path.Combine("Cleanarr.Application", "Deletion", "DeletionAuditor.cs"),
            Path.Combine("Cleanarr.Application", "Deletion", "DeletionSteps.cs"),
            Path.Combine("Cleanarr.Application", "Deletion", "DeletionAuditEntry.cs"),
        ];

        var source = SourceDirectory();

        var callers = Directory
            .EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) ||
                           path.EndsWith(".razor", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                               StringComparison.Ordinal) &&
                           !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                               StringComparison.Ordinal))
            .Where(path => !allowed.Contains(Path.GetRelativePath(source, path)))
            .Where(path =>
            {
                var text = File.ReadAllText(path);

                return text.Contains(nameof(ISonarrClient.DeleteEpisodeFileAsync), StringComparison.Ordinal) ||
                       text.Contains(nameof(ISonarrClient.SetEpisodesMonitoredAsync), StringComparison.Ordinal) ||
                       text.Contains("ExecuteStepsAsync", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(source, path))
            .ToList();

        Assert.Empty(callers);
    }

    private static string SourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Cleanarr.slnx")))
                return Path.Combine(directory.FullName, "src");
        }

        throw new DirectoryNotFoundException("The repository root was not found above the test output.");
    }
}
