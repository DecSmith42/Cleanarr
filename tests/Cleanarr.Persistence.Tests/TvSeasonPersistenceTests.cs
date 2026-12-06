using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cleanarr.Persistence.Tests;

/// <summary>Season ranking persistence (design 06 sections 8.2, 8.3 and 14).</summary>
public sealed class TvSeasonPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly FrozenClock _clock = new(Now);
    private readonly SqliteDatabaseFixture _fixture = new();

    private IDbContextFactory<CleanarrDbContext> Factory => new TestFactory(_fixture.CreateContext);

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task CompletedRun_RoundTripsSeasonRowsChildrenAndDiagnostics_InStoredOrder()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);

        // Stored order is not season order, so the read must follow Position. Series 8 has no TVDb ID, and its row
        // carries unavailable watch data and no score.
        var seasons = new[]
        {
            Season(7, 2),
            Season(7, 0) with
            {
                IsProtected = true,
                IsEligible = false,
            },
            Season(8, 1, null) with
            {
                EpisodePlays = null,
                DistinctViewers = null,
                LastWatchedUtc = null,
                WatchWindowStartUtc = null,
                LatestAiredUtc = null,
                LatestAddedUtc = null,
                TotalScore = null,
                Contributions = [],
                ScoringFindings = [],
            },
        };

        var diagnostics = new TvSeasonDiagnostics(1, 2, 3_000_000_000_000, 4);

        await store.CompleteRunAsync(Complete(run) with
            {
                SeasonDiagnostics = diagnostics,
            },
            [Item(7), Item(8, null)],
            null,
            seasons);

        var reader = new TvRankingRepository(Factory);
        AssertJsonEqual(seasons, await reader.GetSeasonSnapshotsAsync(run.RunId));
        AssertJsonEqual(seasons[1], await reader.GetSeasonSnapshotAsync(run.RunId, 7, 0));
        AssertJsonEqual(seasons[2], await reader.GetSeasonSnapshotAsync(run.RunId, 8, 1));
        Assert.Null(await reader.GetSeasonSnapshotAsync(run.RunId, 7, 1));
        Assert.Null(await reader.GetSeasonSnapshotAsync(run.RunId, 9, 2));
        Assert.Empty(await reader.GetSeasonSnapshotsAsync(Guid.NewGuid()));

        Assert.Equal(diagnostics, (await reader.GetLatestCompletedRunAsync())!.SeasonDiagnostics);
        Assert.Equal(diagnostics, (await reader.GetLatestRunAsync())!.SeasonDiagnostics);
        Assert.Equal(2, (await reader.GetSnapshotsAsync(run.RunId)).Count);
    }

    [Fact]
    public async Task SeasonRows_OfARunThatIsNotCompleted_AreNotReturned()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);
        await store.CompleteRunAsync(Complete(run), [Item(7)], null, [Season(7, 1)]);

        await using (var db = _fixture.CreateContext())
        {
            var entity = await db
                .Set<TvRunEntity>()
                .SingleAsync(r => r.Id == run.RunId);

            entity.Status = nameof(RankingRunStatus.Failed);
            await db.SaveChangesAsync();
        }

        Assert.Empty(await store.GetSeasonSnapshotsAsync(run.RunId));
        Assert.Null(await store.GetSeasonSnapshotAsync(run.RunId, 7, 1));
    }

    [Fact]
    public async Task SeasonsOff_StoresNoSeasonRowsAndNullDiagnostics()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);
        await store.CompleteRunAsync(Complete(run), [Item(7)]);

        var completed = await store.GetLatestCompletedRunAsync();
        Assert.Null(completed!.SeasonDiagnostics);
        Assert.Empty(await store.GetSeasonSnapshotsAsync(run.RunId));

        await using var db = _fixture.CreateContext();
        Assert.False(await db.Set<TvSeasonSnapshotEntity>().AnyAsync());

        var entity = await db
            .Set<TvRunEntity>()
            .SingleAsync(r => r.Id == run.RunId);

        Assert.Null(entity.DiagSeasonsNumberingOnly);
        Assert.Null(entity.DiagSeasonsSharedFileOnly);
        Assert.Null(entity.DiagBytesSingleSeasonOrDaily);
        Assert.Null(entity.DiagSeasonsPlaysInOneEpisode);
    }

    [Fact]
    public async Task PartlyStoredDiagnostics_ReadBackAsNull()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);

        await store.CompleteRunAsync(Complete(run) with
            {
                SeasonDiagnostics = new(1, 2, 3, 4),
            },
            [Item(7)],
            null,
            []);

        await using (var db = _fixture.CreateContext())
        {
            var entity = await db
                .Set<TvRunEntity>()
                .SingleAsync(r => r.Id == run.RunId);

            entity.DiagBytesSingleSeasonOrDaily = null;
            await db.SaveChangesAsync();
        }

        Assert.Null((await store.GetLatestCompletedRunAsync())!.SeasonDiagnostics);
    }

    [Fact]
    public async Task InvalidSeasonRows_CannotPublish_AndNothingIsWritten()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);
        IReadOnlyList<TvRankingItem> series = [Item(7)];

        // No series row for the season.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.CompleteRunAsync(Complete(run), series, null, [Season(7, 1), Season(8, 1)]));

        // The same series season twice.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.CompleteRunAsync(Complete(run), series, null, [Season(7, 1), Season(7, 1)]));

        // Another policy version than the run's.
        await Assert.ThrowsAsync<ArgumentException>(() => store.CompleteRunAsync(Complete(run),
            series,
            null,
            [
                Season(7, 1) with
                {
                    PolicyVersion = 2,
                },
            ]));

        // A negative season number.
        await Assert.ThrowsAsync<ArgumentException>(() => store.CompleteRunAsync(Complete(run),
            series,
            null,
            [
                Season(7, -1),
            ]));

        // An episode listed twice.
        await Assert.ThrowsAsync<ArgumentException>(() => store.CompleteRunAsync(Complete(run),
            series,
            null,
            [
                Season(7, 1) with
                {
                    Episodes = [new(1, null), new(1, null)],
                },
            ]));

        Assert.Null(await store.GetLatestCompletedRunAsync());
        Assert.Equal(RankingRunStatus.Running, (await store.GetLatestRunAsync())!.Status);

        await using var db = _fixture.CreateContext();
        Assert.False(await db.Set<TvSnapshotEntity>().AnyAsync());
        Assert.False(await db.Set<TvSeasonSnapshotEntity>().AnyAsync());
    }

    [Fact]
    public async Task SeasonWriteFailure_RollsBackTheSeriesSnapshotsAndTheRunInTheSameTransaction()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);

        await using (var db = _fixture.CreateContext())
        {
            await db.Database.ExecuteSqlRawAsync("""
                                                 CREATE TRIGGER FailTvSeasonEpisodeInsert BEFORE INSERT ON TvSeasonSnapshotEpisodes
                                                 BEGIN SELECT RAISE(ABORT, 'Simulated season failure'); END;
                                                 """);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => store.CompleteRunAsync(Complete(run) with
            {
                SeasonDiagnostics = new(1, 2, 3, 4),
            },
            [Item(7)],
            null,
            [Season(7, 1)]));

        var latest = await store.GetLatestRunAsync();
        Assert.Equal(RankingRunStatus.Running, latest!.Status);
        Assert.Null(latest.SeasonDiagnostics);
        Assert.Null(await store.GetLatestCompletedRunAsync());

        await using (var db = _fixture.CreateContext())
        {
            Assert.False(await db.Set<TvSnapshotEntity>().AnyAsync());
            Assert.False(await db.Set<TvSeasonSnapshotEntity>().AnyAsync());
            Assert.False(await db.Set<TvSeasonSnapshotFileEntity>().AnyAsync());
            Assert.False(await db.Set<TvSeasonSnapshotFindingEntity>().AnyAsync());
            Assert.False(await db.Set<TvSeasonSnapshotContributionEntity>().AnyAsync());
        }
    }

    [Fact]
    public async Task NewPolicy_UsesSeasonDefaults_WithEverySeasonRuleEnabled()
    {
        var policy = await new TvPolicyRepository(Factory, _clock).GetCurrentAsync();

        AssertJsonEqual(new TvSeasonPolicySettings(), policy.Season);
        Assert.False(policy.Season.EnableSeasonCandidates);
        Assert.False(policy.Season.SeasonCandidatesInActiveSeries);
        Assert.All(policy.Season.RuleSettings, r => Assert.True(r.IsEnabled));

        Assert.Equal(SeasonRuleIds.All,
            policy
                .Season
                .RuleSettings
                .Select(r => r.RuleId));
    }

    [Fact]
    public async Task SeasonPolicyFields_RoundTrip_IncludingFalseAndNonDefaultValues()
    {
        var store = new TvPolicyRepository(Factory, _clock);
        var defaults = await store.GetCurrentAsync();

        var settings = defaults with
        {
            Season = new()
            {
                EnableSeasonCandidates = true,
                ProtectSpecialsFromSeasonCleanup = false,
                SeasonCandidatesInActiveSeries = true,
                SeasonEpisodePlaysNormalizationCap = 3,
                SeasonDistinctViewersNormalizationCap = 2,
                SeasonStorageImpactNormalizationCapBytes = 1_000,
                RuleSettings = defaults
                    .Season
                    .RuleSettings
                    .Reverse()
                    .Select((r, i) => r with
                    {
                        DisplayName = $"Custom season rule {i}",
                        Weight = i * 1.5,
                        IsEnabled = i % 2 == 1,
                    })
                    .ToArray(),
            },
        };

        Assert.Equal(2, (await store.SaveNewVersionAsync(settings)).PolicyVersion);

        AssertJsonEqual(settings with
            {
                PolicyVersion = 2,
            },
            await new TvPolicyRepository(Factory, _clock).GetCurrentAsync());

        await using var db = _fixture.CreateContext();

        var stored = await db
            .Set<TvPolicyEntity>()
            .SingleAsync(p => p.Version == 2);

        Assert.False(stored.ProtectSpecialsFromSeasonCleanup);
        Assert.True(stored.EnableSeasonCandidates);
        Assert.True(stored.SeasonCandidatesInActiveSeries);
        Assert.Equal(6, await db.Set<TvSeasonRuleWeightEntity>().CountAsync(w => w.PolicyVersion == 2));
    }

    [Fact]
    public async Task UpgradeFromMultiVolumeSchema_LoadsStoredPolicyWithSeasonDefaultsAndEverySeasonRuleDisabled()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(connection)
            .Options;

        await using (var db = new CleanarrDbContext(options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync("20261201000715_AddMultiVolumeStorage");

            // Written with SQL, as the code before this migration stored it: series columns and rules only.
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO TvPolicies (Version, CreatedUtc, ProtectContinuingSeries, LatestAiringGracePeriodTicks, " +
                "RecentlyAddedGracePeriodTicks, WatchLookbackWindowTicks, DataFreshnessThresholdTicks, " +
                "StorageMeasurementFreshnessThresholdTicks, FreeSpaceBufferBytes, " +
                "MinimumVoteCountForRatingConfidence, EpisodePlaysNormalizationCap, DistinctViewersNormalizationCap, " +
                "NoPlaysNormalizedValue, MaxTimeSinceLastWatchedForNormalizationTicks, " +
                "MaxTimeSinceAddedForNormalizationTicks, StorageImpactNormalizationCapBytes) VALUES (1, {0}, 1, " +
                "25920000000000, 25920000000000, 315360000000000, 6048000000000, 36000000000, 0, 100, 20, 5, 1, " +
                "315360000000000, 630720000000000, 50000000000)",
                SqliteText(Now));

            for (var position = 0; position < SeriesRuleIds.All.Count; position++)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO TvRuleWeights (PolicyVersion, RuleId, DisplayName, Position, Weight, IsEnabled) " +
                    "VALUES (1, {0}, {1}, {2}, 1, 1)",
                    SeriesRuleIds.All[position],
                    $"Series rule {position}",
                    position);
        }

        await using (var db = new CleanarrDbContext(options))
            await db.Database.MigrateAsync();

        var policy = await new TvPolicyRepository(new TestFactory(() => new(options)), _clock).GetCurrentAsync();

        Assert.Equal(1, policy.PolicyVersion);
        Assert.False(policy.Season.EnableSeasonCandidates);
        Assert.True(policy.Season.ProtectSpecialsFromSeasonCleanup);
        Assert.False(policy.Season.SeasonCandidatesInActiveSeries);
        Assert.Equal(10, policy.Season.SeasonEpisodePlaysNormalizationCap);
        Assert.Equal(5, policy.Season.SeasonDistinctViewersNormalizationCap);
        Assert.Equal(20_000_000_000, policy.Season.SeasonStorageImpactNormalizationCapBytes);
        AssertJsonEqual(TvSeasonPolicySettings.DefaultRuleSettings(false), policy.Season.RuleSettings);

        TvMapping
            .ToDomain(policy)
            .Validate();

        await using (var db = new CleanarrDbContext(options))
        {
            Assert.Equal(1, await db.Set<TvPolicyEntity>().CountAsync());
            Assert.False(await db.Set<TvSeasonRuleWeightEntity>().AnyAsync());
        }
    }

    [Fact]
    public async Task UpgradeFromSeasonDeletionSchema_ReadsActiveSeriesSeasonsOff_AndKeepsTheStoredSeasonSettings()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(connection)
            .Options;

        await using (var db = new CleanarrDbContext(options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync("20261202053339_AddSeasonDeletionAudit");

            // Written with SQL, as the code before design 06 PR 6b stored it: season candidates on, specials unprotected.
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO TvPolicies (Version, CreatedUtc, ProtectContinuingSeries, LatestAiringGracePeriodTicks, " +
                "RecentlyAddedGracePeriodTicks, WatchLookbackWindowTicks, DataFreshnessThresholdTicks, " +
                "StorageMeasurementFreshnessThresholdTicks, FreeSpaceBufferBytes, " +
                "MinimumVoteCountForRatingConfidence, EpisodePlaysNormalizationCap, DistinctViewersNormalizationCap, " +
                "NoPlaysNormalizedValue, MaxTimeSinceLastWatchedForNormalizationTicks, " +
                "MaxTimeSinceAddedForNormalizationTicks, StorageImpactNormalizationCapBytes, EnableSeasonCandidates, " +
                "ProtectSpecialsFromSeasonCleanup, SeasonEpisodePlaysNormalizationCap, " +
                "SeasonDistinctViewersNormalizationCap, SeasonStorageImpactNormalizationCapBytes) VALUES (1, {0}, 1, " +
                "25920000000000, 25920000000000, 315360000000000, 6048000000000, 36000000000, 0, 100, 20, 5, 1, " +
                "315360000000000, 630720000000000, 50000000000, 1, 0, 4, 3, 1000)",
                SqliteText(Now));

            for (var position = 0; position < SeriesRuleIds.All.Count; position++)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO TvRuleWeights (PolicyVersion, RuleId, DisplayName, Position, Weight, IsEnabled) " +
                    "VALUES (1, {0}, {1}, {2}, 1, 1)",
                    SeriesRuleIds.All[position],
                    $"Series rule {position}",
                    position);

            for (var position = 0; position < SeasonRuleIds.All.Count; position++)
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO TvSeasonRuleWeights (PolicyVersion, RuleId, DisplayName, Position, Weight, " +
                    "IsEnabled) VALUES (1, {0}, {1}, {2}, 2, 1)",
                    SeasonRuleIds.All[position],
                    $"Season rule {position}",
                    position);
        }

        await using (var db = new CleanarrDbContext(options))
            await db.Database.MigrateAsync();

        var policy = await new TvPolicyRepository(new TestFactory(() => new(options)), _clock).GetCurrentAsync();

        Assert.Equal(1, policy.PolicyVersion);
        Assert.False(policy.Season.SeasonCandidatesInActiveSeries);
        Assert.True(policy.Season.EnableSeasonCandidates);
        Assert.False(policy.Season.ProtectSpecialsFromSeasonCleanup);
        Assert.Equal(4, policy.Season.SeasonEpisodePlaysNormalizationCap);
        Assert.Equal(3, policy.Season.SeasonDistinctViewersNormalizationCap);
        Assert.Equal(1_000, policy.Season.SeasonStorageImpactNormalizationCapBytes);
        Assert.All(policy.Season.RuleSettings, r => Assert.True(r.IsEnabled && r.Weight == 2));

        var domain = TvMapping.ToDomain(policy);
        domain.Validate();
        Assert.False(domain.Season.SeasonCandidatesInActiveSeries);

        await using (var db = new CleanarrDbContext(options))
        {
            var stored = await db
                .Set<TvPolicyEntity>()
                .SingleAsync();

            Assert.Equal(1, stored.Version);
            Assert.False(stored.SeasonCandidatesInActiveSeries);
        }
    }

    [Fact]
    public async Task StoredVersionWithoutSeasonRows_LoadsEverySeasonRuleDisabled_WithoutWritingBack()
    {
        await using (var db = _fixture.CreateContext())
        {
            db.Add(PolicyEntity([]));
            await db.SaveChangesAsync();
        }

        var policy = await new TvPolicyRepository(Factory, _clock).GetCurrentAsync();

        Assert.Equal(1, policy.PolicyVersion);
        AssertJsonEqual(TvSeasonPolicySettings.DefaultRuleSettings(false), policy.Season.RuleSettings);

        TvMapping
            .ToDomain(policy)
            .Validate();

        await using (var db = _fixture.CreateContext())
        {
            Assert.Equal(1, await db.Set<TvPolicyEntity>().CountAsync());
            Assert.False(await db.Set<TvSeasonRuleWeightEntity>().AnyAsync());
        }
    }

    [Fact]
    public async Task StoredVersionMissingOneSeasonRow_AppendsOnlyThatRuleDisabled()
    {
        var missing = SeasonRuleIds.WatchRecency;

        var stored = SeasonRuleIds
            .All
            .Where(id => id != missing)
            .Reverse()
            .Select((id, position) => new TvSeasonRuleWeightEntity
            {
                RuleId = id,
                DisplayName = $"Stored {id}",
                Position = position,
                Weight = 2.5 + position,
                IsEnabled = position % 2 == 0,
            })
            .ToList();

        await using (var db = _fixture.CreateContext())
        {
            db.Add(PolicyEntity(stored));
            await db.SaveChangesAsync();
        }

        var policy = await new TvPolicyRepository(Factory, _clock).GetCurrentAsync();

        var expected = stored
            .Select(r => new TvRuleSetting(r.RuleId, r.DisplayName, r.Weight, r.IsEnabled))
            .Append(new(missing, TvSeasonPolicySettings.DefaultDisplayNames[missing], 1, false))
            .ToArray();

        AssertJsonEqual(expected, policy.Season.RuleSettings);

        TvMapping
            .ToDomain(policy)
            .Validate();

        await using var verify = _fixture.CreateContext();
        Assert.Equal(5, await verify.Set<TvSeasonRuleWeightEntity>().CountAsync());
    }

    [Fact]
    public async Task StoredUnknownSeasonRuleId_IsKept_AndFailsValidation()
    {
        const string unknown = "tv-season-from-a-newer-version";

        var stored = SeasonRuleIds
            .All
            .Append(unknown)
            .Select((id, position) => new TvSeasonRuleWeightEntity
            {
                RuleId = id,
                DisplayName = id,
                Position = position,
                Weight = 1,
                IsEnabled = true,
            })
            .ToList();

        await using (var db = _fixture.CreateContext())
        {
            db.Add(PolicyEntity(stored));
            await db.SaveChangesAsync();
        }

        var policy = await new TvPolicyRepository(Factory, _clock).GetCurrentAsync();

        Assert.Contains(policy.Season.RuleSettings, r => r.RuleId == unknown);
        Assert.Equal(7, policy.Season.RuleSettings.Count);
        Assert.Throws<ArgumentException>(() => TvMapping
            .ToDomain(policy)
            .Validate());
    }

    /// <summary>
    ///     A policy version as the repository would store it, with the given season rows. The series part is the default
    ///     policy, so only the season rows decide whether it validates.
    /// </summary>
    private static TvPolicyEntity PolicyEntity(List<TvSeasonRuleWeightEntity> seasonRuleWeights)
    {
        var defaults = new TvPolicySettings();

        return new()
        {
            CreatedUtc = Now,
            ProtectContinuingSeries = defaults.ProtectContinuingSeries,
            RecentlyRequestedGracePeriodTicks = defaults.RecentlyRequestedGracePeriod.Ticks,
            LatestAiringGracePeriodTicks = defaults.LatestAiringGracePeriod.Ticks,
            RecentlyAddedGracePeriodTicks = defaults.RecentlyAddedGracePeriod.Ticks,
            WatchLookbackWindowTicks = defaults.WatchLookbackWindow.Ticks,
            DataFreshnessThresholdTicks = defaults.DataFreshnessThreshold.Ticks,
            StorageMeasurementFreshnessThresholdTicks = defaults.StorageMeasurementFreshnessThreshold.Ticks,
            MinimumVoteCountForRatingConfidence = defaults.MinimumVoteCountForRatingConfidence,
            EpisodePlaysNormalizationCap = defaults.EpisodePlaysNormalizationCap,
            DistinctViewersNormalizationCap = defaults.DistinctViewersNormalizationCap,
            NoPlaysNormalizedValue = defaults.NoPlaysNormalizedValue,
            MaxTimeSinceLastWatchedForNormalizationTicks = defaults.MaxTimeSinceLastWatchedForNormalization.Ticks,
            MaxTimeSinceAddedForNormalizationTicks = defaults.MaxTimeSinceAddedForNormalization.Ticks,
            StorageImpactNormalizationCapBytes = defaults.StorageImpactNormalizationCapBytes,
            RuleWeights = defaults
                .RuleSettings
                .Select((r, position) => new TvRuleWeightEntity
                {
                    RuleId = r.RuleId,
                    DisplayName = r.DisplayName,
                    Position = position,
                    Weight = r.Weight,
                    IsEnabled = r.IsEnabled,
                })
                .ToList(),
            SeasonRuleWeights = seasonRuleWeights,
        };
    }

    private async Task<TvRankingRepository> CreateRankingStoreAsync()
    {
        await new TvPolicyRepository(Factory, _clock).GetCurrentAsync();

        return new(Factory);
    }

    private static RankingRunRecord Run() =>
        new()
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now,
            Status = RankingRunStatus.Running,
            PolicyVersion = 1,
            Failures = [],
        };

    private static RankingRunRecord Complete(RankingRunRecord run) =>
        run with
        {
            Status = RankingRunStatus.Completed,
            CompletedUtc = run.StartedUtc.AddMinutes(1),
        };

    private static TvRankingItem Item(int sonarrId, int? tvdbId = 27) =>
        new()
        {
            SonarrId = sonarrId,
            TvdbId = tvdbId,
            Title = "Synthetic series",
            Year = 2001,
            Lifecycle = "Ended",
            StoredFileCount = 4,
            StoredEpisodeCount = 6,
            StoredBytes = 9_000_000_000,
            PolicyVersion = 1,
            EvaluatedUtc = Now,
            InventoryAsOfUtc = Now,
        };

    /// <summary>A season row with every child list filled; files and episodes in ID order, as the ranking writes them.</summary>
    private static TvSeasonRankingItem Season(int sonarrId, int seasonNumber, int? tvdbId = 27)
    {
        var firstFile = sonarrId * 1_000 + Math.Max(seasonNumber, 0) * 10 + 1;
        var firstEpisode = sonarrId * 10_000 + Math.Max(seasonNumber, 0) * 100 + 1;

        return new()
        {
            SonarrId = sonarrId,
            SeriesTvdbId = tvdbId,
            SeasonNumber = seasonNumber,
            StoredFileCount = 2,
            StoredEpisodeCount = 3,
            StoredBytes = 3_000_000_000,
            LatestAiredUtc = Now.AddYears(-2),
            LatestAddedUtc = Now.AddDays(-40),
            EpisodePlays = 4,
            DistinctViewers = 2,
            LastWatchedUtc = Now.AddDays(-60),
            WatchWindowStartUtc = Now.AddDays(-365),
            PolicyVersion = 1,
            EvaluatedUtc = Now,
            IsEligible = true,
            IsProtected = false,
            TotalScore = 0.625,
            EligibilityFindings = [new("season-eligibility", "Synthetic eligibility finding.")],
            ProtectionFindings =
            [
                new("series-protection", "Synthetic inherited finding."),
                new("protected-specials", "Synthetic season finding."),
            ],
            ScoringFindings = [new("season-scoring", "Synthetic scoring finding.")],
            Contributions =
            [
                new(SeasonRuleIds.EpisodePlays, "Season episode plays", 0.25, 2, 0.5, "Synthetic explanation."),
                new(SeasonRuleIds.StorageImpact, "Season storage impact", 0.75, 1, 0.75, "Synthetic explanation."),
            ],
            Files = [new(firstFile, 1_000_000_000), new(firstFile + 1, 2_000_000_000)],
            Episodes = [new(firstEpisode, firstFile), new(firstEpisode + 1, firstFile), new(firstEpisode + 2, null)],
        };
    }

    [Fact]
    public async Task VersionSavedWhileLoading_DoesNotStripTheLoadedVersionsRuleRows()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var interceptor = new InsertNewerVersionAfterPolicyRead();

        var options = new DbContextOptionsBuilder<CleanarrDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(interceptor)
            .Options;

        await using (var db = new CleanarrDbContext(options))
            await db.Database.MigrateAsync();

        var factory = new TestFactory(() => new(options));
        var saved = await new TvPolicyRepository(factory, _clock).GetCurrentAsync();
        Assert.All(saved.Season.RuleSettings, r => Assert.True(r.IsEnabled));

        // A newer version is committed right after the repository reads which version is current.
        interceptor.Armed = true;
        var policy = await new TvPolicyRepository(factory, _clock).GetCurrentAsync();

        Assert.True(interceptor.Inserted);
        Assert.Equal(saved.PolicyVersion, policy.PolicyVersion);
        Assert.Equal(SeriesRuleIds.All, policy.RuleSettings.Select(r => r.RuleId));
        Assert.Equal(SeasonRuleIds.All, policy.Season.RuleSettings.Select(r => r.RuleId));
        Assert.All(policy.Season.RuleSettings, r => Assert.True(r.IsEnabled));
    }

    /// <summary>
    ///     Once armed, inserts a copy of the newest policy version, with its rule rows disabled, just before the first
    ///     query that reads <c>TvRuleWeights</c> runs, after the current version has been read.
    /// </summary>
    private sealed class InsertNewerVersionAfterPolicyRead : DbCommandInterceptor
    {
        public bool Armed { get; set; }

        public bool Inserted { get; private set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Insert(command);

            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Insert(command);

            return ValueTask.FromResult(result);
        }

        private void Insert(DbCommand command)
        {
            if (!Armed || Inserted || !command.CommandText.Contains("\"TvRuleWeights\"", StringComparison.Ordinal))
                return;

            Inserted = true;
            var connection = command.Connection!;
            List<string> columns = [];

            using (var info = connection.CreateCommand())
            {
                info.CommandText = "SELECT name FROM pragma_table_info('TvPolicies') WHERE name <> 'Version'";
                using var reader = info.ExecuteReader();

                while (reader.Read())
                    columns.Add($"\"{reader.GetString(0)}\"");
            }

            var list = string.Join(", ", columns);

            using var insert = connection.CreateCommand();

            insert.CommandText =
                $"INSERT INTO TvPolicies ({list}) SELECT {list} FROM TvPolicies ORDER BY Version DESC LIMIT 1; " +
                "INSERT INTO TvRuleWeights (PolicyVersion, RuleId, DisplayName, Position, Weight, IsEnabled) " +
                "SELECT (SELECT MAX(Version) FROM TvPolicies), RuleId, DisplayName, Position, Weight, 0 " +
                "FROM TvRuleWeights " +
                "WHERE PolicyVersion = (SELECT MAX(Version) FROM TvPolicies) - 1; " +
                "INSERT INTO TvSeasonRuleWeights (PolicyVersion, RuleId, DisplayName, Position, Weight, IsEnabled) " +
                "SELECT (SELECT MAX(Version) FROM TvPolicies), RuleId, DisplayName, Position, Weight, 0 " +
                "FROM TvSeasonRuleWeights WHERE PolicyVersion = (SELECT MAX(Version) FROM TvPolicies) - 1;";

            insert.ExecuteNonQuery();
        }
    }

    private static string SqliteText(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);

    private static void AssertJsonEqual<T>(T expected, T actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));

    private sealed class TestFactory(Func<CleanarrDbContext> create) : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            create();

        public Task<CleanarrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(create());
    }
}
