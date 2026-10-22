using System.Text.Json;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;
using Cleanarr.Persistence.DependencyInjection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Cleanarr.Persistence.Tests;

public sealed class TvPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 9, 19, 10, 0, 0, TimeSpan.Zero);
    private readonly FrozenClock _clock = new(Now);
    private readonly SqliteDatabaseFixture _fixture = new();

    private IDbContextFactory<CleanarrDbContext> Factory => new TestFactory(_fixture.CreateContext);

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task Policies_HaveIndependentDefaultsAndVersions_AndRoundTripEverySetting()
    {
        await using var movieDb = _fixture.CreateContext();
        var movies = new ScoringPolicyRepository(movieDb, _clock);
        var movieDefaults = await movies.GetCurrentAsync();

        await movies.SaveNewVersionAsync(movieDefaults with
            {
                FreeSpaceBufferBytes = 987,
            },
            []);

        var store = new TvPolicyRepository(Factory, _clock);
        var defaults = await store.GetCurrentAsync();
        AssertJsonEqual(new(), defaults);

        var settings = defaults with
        {
            PolicyVersion = 999,
            ProtectContinuingSeries = false,
            LatestAiringGracePeriod = TimeSpan.FromTicks(111),
            RecentlyAddedGracePeriod = TimeSpan.FromTicks(222),
            WatchLookbackWindow = TimeSpan.FromTicks(333),
            DataFreshnessThreshold = TimeSpan.FromTicks(444),
            StorageMeasurementFreshnessThreshold = TimeSpan.FromTicks(555),
            FreeSpaceBufferBytes = 123456789012,
            MinimumVoteCountForRatingConfidence = 42,
            EpisodePlaysNormalizationCap = 123,
            DistinctViewersNormalizationCap = 14,
            NoPlaysNormalizedValue = 0.35,
            MaxTimeSinceLastWatchedForNormalization = TimeSpan.FromTicks(666),
            MaxTimeSinceAddedForNormalization = TimeSpan.FromTicks(777),
            StorageImpactNormalizationCapBytes = 987654321234,
            RuleSettings = defaults
                .RuleSettings
                .Select((r, i) => r with
                {
                    DisplayName = $"Custom rule {i}",
                    Weight = i / 2d,
                    IsEnabled = i % 2 == 0,
                })
                .ToArray(),
        };

        var saved = await store.SaveNewVersionAsync(settings);
        Assert.Equal(2, saved.PolicyVersion);

        AssertJsonEqual(settings with
            {
                PolicyVersion = 2,
            },
            await new TvPolicyRepository(Factory, _clock).GetCurrentAsync());

        Assert.Equal(987, (await movies.GetCurrentAsync()).FreeSpaceBufferBytes);
        await using var db = _fixture.CreateContext();

        var old = await db
            .Set<TvPolicyEntity>()
            .Include(p => p.RuleWeights)
            .SingleAsync(p => p.Version == 1);

        Assert.True(old.ProtectContinuingSeries);
        Assert.Equal(20, old.EpisodePlaysNormalizationCap);
        Assert.All(old.RuleWeights, r => Assert.True(r.IsEnabled));
    }

    [Fact]
    public async Task Protections_RoundTripEveryKindAndRole_WithoutChangingMovieRules()
    {
        var sharedId = Guid.NewGuid();

        await using (var db = _fixture.CreateContext())
        {
            db.ProtectionRules.Add(new()
            {
                Id = sharedId,
                Reason = nameof(ProtectionReason.Manual),
                ExternalId = "7",
                DisplayLabel = "Movie rule",
                IsActive = true,
                CreatedUtc = Now,
                UpdatedUtc = Now,
            });

            await db.SaveChangesAsync();
        }

        var repository = new TvProtectionRepository(Factory, _clock);

        foreach (var kind in Enum.GetValues<TvProtectionKind>())
            await repository.SaveAsync(new()
            {
                Id = kind == TvProtectionKind.Manual
                    ? sharedId
                    : Guid.NewGuid(),
                Kind = kind,
                ExternalId = 7,
                DisplayLabel = $"TV {kind}",
            });

        foreach (var role in Enum.GetValues<TvCreditRole>())
            await repository.SaveAsync(new()
            {
                Kind = TvProtectionKind.Person,
                ExternalId = 8,
                Role = role,
                DisplayLabel = $"TV {role}",
            });

        var reloaded = await new TvProtectionRepository(Factory, _clock).GetActiveAsync();
        Assert.Equal(10, reloaded.Count);

        Assert.All(reloaded,
            r =>
            {
                Assert.Equal(Now, r.CreatedUtc);
                Assert.Equal(Now, r.UpdatedUtc);
            });

        Assert.Equal(Enum.GetValues<TvCreditRole>(),
            reloaded
                .Where(r => r.Role.HasValue)
                .Select(r => r.Role!.Value)
                .OrderBy(r => r));

        var original = Assert.Single(reloaded, r => r.Id == sharedId);

        var edited = await repository.SaveAsync(original with
        {
            DisplayLabel = "Edited TV manual rule",
        });

        Assert.Equal(original.CreatedUtc, edited.CreatedUtc);
        Assert.Equal(10, (await repository.GetActiveAsync()).Count);
        await repository.DeactivateAsync(sharedId);
        Assert.Equal(9, (await repository.GetActiveAsync()).Count);
        await using var fresh = _fixture.CreateContext();
        Assert.True((await fresh.ProtectionRules.SingleAsync()).IsActive);
    }

    [Fact]
    public async Task Metadata_AndMappings_KeepNamespacesFreshnessOrderingAndReplacement()
    {
        var cache = new TvMetadataRepository(Factory);

        var metadata = new CachedTvMetadata
        {
            TmdbId = 7,
            TvdbId = 27,
            ImdbId = "tt0000007",
            AudienceRating = 8.5,
            AudienceVotes = 314,
            FetchedUtc = Now.AddDays(-3),
            Credits = Enum
                .GetValues<SeriesCreditRole>()
                .Select(r => new SeriesPersonCredit(10, $"Person {r}", r))
                .ToArray(),
            Companies = [new(12, "Company twelve"), new(11, "Company eleven")],
        };

        await cache.SaveAsync(metadata);

        await new TmdbMovieMetadataRepository(Factory).SaveAsync(new()
        {
            TmdbMovieId = 7,
            CachedUtc = Now.AddDays(-9),
            Credits = new()
            {
                People = [],
                ProductionCompanyTmdbIds = [98],
            },
        });

        AssertJsonEqual(metadata, await new TvMetadataRepository(Factory).GetAsync(7));
        Assert.Equal(Now.AddDays(-9), (await new TmdbMovieMetadataRepository(Factory).TryGetAsync(7))!.CachedUtc);

        var replacement = metadata with
        {
            AudienceRating = null,
            AudienceVotes = null,
            Credits = [],
            Companies = [],
        };

        await cache.SaveAsync(replacement);
        AssertJsonEqual(replacement, await cache.GetAsync(7));
        Assert.Null(await cache.GetAsync(999));

        var mappings = new TvIdentityMappingRepository(Factory);
        var first = new TvIdentityMapping("plex:instance-a", "show:7", 10, 27, 7, Now.AddDays(-2));

        var second = first with
        {
            SourceInstance = "plex:instance-b",
            SonarrId = 20,
            TmdbId = 8,
        };

        await mappings.SaveAsync(first);
        await mappings.SaveAsync(second);

        Assert.Equal(first,
            await new TvIdentityMappingRepository(Factory).GetAsync(first.SourceInstance, first.SourceKey));

        Assert.Equal(second, await mappings.GetAsync(second.SourceInstance, second.SourceKey));

        var updated = first with
        {
            TmdbId = 17,
            ValidatedUtc = Now,
        };

        await mappings.SaveAsync(updated);
        Assert.Equal(updated, await mappings.GetAsync(first.SourceInstance, first.SourceKey));
        Assert.Equal(second, await mappings.GetAsync(second.SourceInstance, second.SourceKey));
        Assert.Null(await mappings.GetAsync("plex:instance-c", first.SourceKey));
    }

    [Fact]
    public async Task CompletedRuns_RoundTripAllSnapshotFieldsAndKeepUnresolvedLocalIdentities()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);

        var completed = run with
        {
            Status = RankingRunStatus.Completed,
            CompletedUtc = Now.AddMinutes(1),
            StorageFreeBytes = 100,
            StorageTotalBytes = 1000,
            StorageAsOfUtc = Now,
            RecommendationItemCount = 1,
            RecommendationTotalReclaimedBytes = 200,
            Failures =
            [
                new()
                {
                    Source = "Tmdb",
                    ErrorMessage = "Some metadata unavailable.",
                    OccurredUtc = Now,
                },
            ],
        };

        var item = Item();

        var unresolved = item with
        {
            InventoryComplete = false,
            StoredBytes = 0,
            StoredEpisodeCount = 0,
            StoredFileCount = 0,
            SonarrId = 8,
            TvdbId = null,
            TmdbId = null,
            ImdbId = null,
            AudienceRating = null,
            AudienceVotes = null,
            EpisodePlays = null,
            DistinctViewers = null,
            LastWatchedUtc = null,
            LatestAiredUtc = null,
            LatestAddedUtc = null,
            MetadataAsOfUtc = null,
            WatchAsOfUtc = null,
            WatchWindowStartUtc = null,
            TotalScore = null,
            IsEligible = false,
            Contributions = [],
            Credits = [],
        };

        await store.CompleteRunAsync(completed, [item, unresolved]);
        var fresh = new TvRankingRepository(Factory);
        AssertJsonEqual(completed, await fresh.GetLatestRunAsync());
        AssertJsonEqual(completed, await fresh.GetLatestCompletedRunAsync());
        AssertJsonEqual(new[] { item, unresolved }, await fresh.GetSnapshotsAsync(run.RunId));
        AssertJsonEqual(unresolved, await fresh.GetSnapshotAsync(run.RunId, unresolved.SonarrId));
        Assert.Null(await fresh.GetSnapshotAsync(run.RunId, 999_999));
    }

    [Fact]
    public async Task RunningAndFailedAttempts_DoNotReplaceCompletedSnapshots_ButEmptyCompletionDoes()
    {
        var store = await CreateRankingStoreAsync();
        var first = Run();
        await store.StartRunAsync(first);
        await store.CompleteRunAsync(Complete(first), [Item()]);
        var failed = Run(1);
        await store.StartRunAsync(failed);
        Assert.Equal(first.RunId, (await store.GetLatestCompletedRunAsync())!.RunId);
        Assert.Empty(await store.GetSnapshotsAsync(failed.RunId));
        Assert.Null(await store.GetSnapshotAsync(failed.RunId, Item().SonarrId));

        await store.FailRunAsync(failed with
        {
            Status = RankingRunStatus.Failed,
            CompletedUtc = failed.StartedUtc.AddSeconds(1),
            Failures =
            [
                new()
                {
                    Source = "Sonarr",
                    ErrorMessage = "Inventory unavailable.",
                    OccurredUtc = Now,
                },
            ],
        });

        Assert.Equal(failed.RunId, (await store.GetLatestRunAsync())!.RunId);
        Assert.Equal(first.RunId, (await store.GetLatestCompletedRunAsync())!.RunId);
        Assert.Single(await store.GetSnapshotsAsync(first.RunId));
        var empty = Run(2);
        await store.StartRunAsync(empty);
        await store.CompleteRunAsync(Complete(empty), []);
        Assert.Equal(empty.RunId, (await store.GetLatestCompletedRunAsync())!.RunId);
        Assert.Empty(await store.GetSnapshotsAsync(empty.RunId));
        Assert.Single(await store.GetSnapshotsAsync(first.RunId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CompleteRunAsync(Complete(failed), []));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.FailRunAsync(Complete(first) with
        {
            Status = RankingRunStatus.Failed,
        }));
    }

    [Fact]
    public async Task SnapshotWriteFailure_RollsBackRunFailuresAndAllChildren_AndAllowsRecordingFailure()
    {
        var store = await CreateRankingStoreAsync();
        var prior = Run();
        await store.StartRunAsync(prior);
        await store.CompleteRunAsync(Complete(prior), [Item()]);

        var attempt = Run(1) with
        {
            Failures =
            [
                new()
                {
                    Source = "Initial",
                    ErrorMessage = "Original failure.",
                    OccurredUtc = Now,
                },
            ],
        };

        await store.StartRunAsync(attempt);

        await using (var db = _fixture.CreateContext())
        {
            await db.Database.ExecuteSqlRawAsync("""
                                                 CREATE TRIGGER FailTvSnapshotInsert BEFORE INSERT ON TvSnapshotContributions
                                                 BEGIN SELECT RAISE(ABORT, 'Simulated snapshot failure'); END;
                                                 """);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => store.CompleteRunAsync(Complete(attempt) with
            {
                Failures =
                [
                    new()
                    {
                        Source = "Replacement",
                        ErrorMessage = "Must roll back.",
                        OccurredUtc = Now,
                    },
                ],
            },
            [Item()]));

        var latest = await store.GetLatestRunAsync();
        Assert.Equal(RankingRunStatus.Running, latest!.Status);

        Assert.Equal("Initial",
            Assert.Single(latest.Failures)
                .Source);

        Assert.Equal(prior.RunId, (await store.GetLatestCompletedRunAsync())!.RunId);

        await using (var db = _fixture.CreateContext())
        {
            Assert.False(await db
                .Set<TvSnapshotEntity>()
                .AnyAsync(s => s.RunId == attempt.RunId));

            Assert.False(await db
                .Set<TvSnapshotFindingEntity>()
                .AnyAsync(s => s.RunId == attempt.RunId));

            Assert.False(await db
                .Set<TvSnapshotCreditEntity>()
                .AnyAsync(s => s.RunId == attempt.RunId));

            Assert.False(await db
                .Set<TvSnapshotTimestampEntity>()
                .AnyAsync(s => s.RunId == attempt.RunId));
        }

        await store.FailRunAsync(Complete(attempt) with
        {
            Status = RankingRunStatus.Failed,
        });

        Assert.Equal(RankingRunStatus.Failed, (await store.GetLatestRunAsync())!.Status);
    }

    [Fact]
    public async Task InvalidSnapshotIdentityOrPolicy_CannotPublish()
    {
        var store = await CreateRankingStoreAsync();
        var run = Run();
        await store.StartRunAsync(run);
        await Assert.ThrowsAsync<ArgumentException>(() => store.CompleteRunAsync(Complete(run), [Item(), Item()]));

        await Assert.ThrowsAsync<ArgumentException>(() => store.CompleteRunAsync(Complete(run),
        [
            Item() with
            {
                SonarrId = 0,
            },
        ]));

        await Assert.ThrowsAsync<ArgumentException>(() => store.CompleteRunAsync(Complete(run),
        [
            Item() with
            {
                PolicyVersion = 2,
            },
        ]));

        Assert.Null(await store.GetLatestCompletedRunAsync());
        Assert.Equal(RankingRunStatus.Running, (await store.GetLatestRunAsync())!.Status);
    }

    [Fact]
    public async Task RunsWithIdenticalTimestamps_UseInsertionOrderInsteadOfRandomIds()
    {
        var store = await CreateRankingStoreAsync();

        var first = Run() with
        {
            RunId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"),
        };

        var second = Run() with
        {
            RunId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
        };

        await store.StartRunAsync(first);
        await store.CompleteRunAsync(Complete(first), [Item()]);
        await store.StartRunAsync(second);
        await store.CompleteRunAsync(Complete(second), []);
        Assert.Equal(second.RunId, (await store.GetLatestRunAsync())!.RunId);
        Assert.Equal(second.RunId, (await store.GetLatestCompletedRunAsync())!.RunId);
    }

    [Fact]
    public async Task ServiceRegistration_ResolvesAllTvContracts()
    {
        var services = new ServiceCollection();
        services.AddCleanarrPersistence("Data Source=:memory:");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        Assert.IsType<TvPolicyRepository>(scope.ServiceProvider.GetRequiredService<ITvPolicyStore>());
        Assert.IsType<TvProtectionRepository>(scope.ServiceProvider.GetRequiredService<ITvProtectionStore>());
        Assert.IsType<TvRankingRepository>(scope.ServiceProvider.GetRequiredService<ITvRankingStore>());
        Assert.IsType<TvMetadataRepository>(scope.ServiceProvider.GetRequiredService<ITvMetadataCache>());
        Assert.IsType<TvIdentityMappingRepository>(scope.ServiceProvider.GetRequiredService<ITvIdentityMappingCache>());
    }

    [Fact]
    public async Task UpgradeFromMovieSchema_PreservesHistoricalMovieDataAndCreatesIndependentTvDefaults()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(connection)
            .Options;

        await using (var db = new CleanarrDbContext(options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync("20260919063620_AddTmdbMovieMetadataCache");

            var moviePolicy = await new ScoringPolicyRepository(db, _clock).GetCurrentAsync();
            var runId = Guid.NewGuid();

            db.RankingRuns.Add(new()
            {
                Id = runId,
                StartedUtc = Now,
                CompletedUtc = Now,
                Status = "Completed",
                PolicyVersion = moviePolicy.PolicyVersion,
                Failures =
                [
                    new()
                    {
                        Id = Guid.NewGuid(),
                        Source = "Tmdb",
                        ErrorMessage = "Synthetic failure.",
                        OccurredUtc = Now,
                    },
                ],
            });

            db.RankingSnapshots.Add(new()
            {
                Id = Guid.NewGuid(),
                RunId = runId,
                TmdbId = 7,
                MovieTitle = "Synthetic movie",
                PolicyVersion = 1,
                IsEligible = true,
                ScorePolicyVersion = 1,
                CalculatedAtUtc = Now,
                ScoreContributions =
                [
                    new()
                    {
                        Id = Guid.NewGuid(),
                        RuleId = "audience-rating",
                        DisplayName = "Audience",
                        NormalizedValue = 0.5,
                        Weight = 2,
                        Explanation = "Synthetic contribution.",
                    },
                ],
                PersonCredits =
                [
                    new()
                    {
                        Id = Guid.NewGuid(),
                        TmdbPersonId = 8,
                        DisplayName = "Synthetic person",
                        Role = "Cast",
                    },
                ],
            });

            db.ProtectionRules.Add(new()
            {
                Id = Guid.NewGuid(),
                Reason = nameof(ProtectionReason.Manual),
                ExternalId = "7",
                DisplayLabel = "Synthetic movie",
                IsActive = true,
                CreatedUtc = Now,
                UpdatedUtc = Now,
            });

            db.MovieIdentityMappings.Add(new()
            {
                Id = Guid.NewGuid(),
                Source = "Plex",
                SourceId = "7",
                TmdbId = 7,
                Confidence = "Exact",
                LastVerifiedUtc = Now,
            });

            db.TmdbMovieMetadata.Add(new()
            {
                TmdbMovieId = 7,
                CachedUtc = Now.AddDays(-2),
                Credits =
                [
                    new()
                    {
                        Id = Guid.NewGuid(),
                        TmdbPersonId = 8,
                        DisplayName = "Synthetic person",
                        Role = "Cast",
                    },
                ],
                ProductionCompanies =
                [
                    new()
                    {
                        Id = Guid.NewGuid(),
                        TmdbProductionCompanyId = 9,
                    },
                ],
            });

            await db.SaveChangesAsync();
        }

        var before = await ReadMovieTablesAsync(connection);

        await using (var db = new CleanarrDbContext(options))
            await db.Database.MigrateAsync();

        var factory = new TestFactory(() => new(options));
        AssertJsonEqual(new(), await new TvPolicyRepository(factory, _clock).GetCurrentAsync());

        await new TvMetadataRepository(factory).SaveAsync(new()
        {
            TmdbId = 7,
            FetchedUtc = Now,
        });

        var tvRun = Run();
        var tvStore = new TvRankingRepository(factory);
        await tvStore.StartRunAsync(tvRun);
        await tvStore.CompleteRunAsync(Complete(tvRun), [Item()]);
        var after = await ReadMovieTablesAsync(connection);
        Assert.Equal(before.Keys.Order(), after.Keys.Order());

        foreach (var table in before.Keys)
            Assert.Equal(before[table], after[table]);
    }

    private static async Task<Dictionary<string, string>> ReadMovieTablesAsync(SqliteConnection connection)
    {
        var tables = new List<string>();

        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'Tv%' " +
                "AND name NOT LIKE 'DeletionAudit%' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EF%'";

            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
                tables.Add(reader.GetString(0));
        }

        var result = new Dictionary<string, string>();

        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM [{table}] ORDER BY rowid";
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<object[]>();

            while (await reader.ReadAsync())
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(values);
            }

            result.Add(table, JsonSerializer.Serialize(rows));
        }

        return result;
    }

    private async Task<TvRankingRepository> CreateRankingStoreAsync()
    {
        await new TvPolicyRepository(Factory, _clock).GetCurrentAsync();

        return new(Factory);
    }

    private static RankingRunRecord Run(int hours = 0) =>
        new()
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now.AddHours(hours),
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

    private static TvRankingItem Item() =>
        new()
        {
            SonarrId = 7,
            TvdbId = 27,
            TmdbId = 17,
            ImdbId = "tt0000007",
            Title = "Synthetic series",
            Year = 2001,
            Lifecycle = "Ended",
            StoredFileCount = 2,
            StoredEpisodeCount = 3,
            StoredBytes = 123456789012,
            LatestAiredUtc = Now.AddYears(-2),
            LatestAddedUtc = Now.AddDays(-40),
            EpisodePlays = 12,
            DistinctViewers = 3,
            LastWatchedUtc = Now.AddDays(-50),
            AudienceRating = 8.25,
            AudienceVotes = 314,
            PolicyVersion = 1,
            EvaluatedUtc = Now,
            InventoryAsOfUtc = Now,
            MetadataAsOfUtc = Now.AddDays(-3),
            WatchAsOfUtc = Now.AddHours(-2),
            WatchWindowStartUtc = Now.AddDays(-365),
            IsEligible = true,
            IsProtected = true,
            TotalScore = 0.75,
            EligibilityFindings = [new("inventory", "Synthetic inventory finding.")],
            ProtectionFindings = [new("person", "Synthetic protection finding.")],
            ScoringFindings = [new("watch", "Synthetic scoring finding.")],
            Contributions = [new("audience-rating", "Audience rating", 0.25, 3, 0.75, "Synthetic explanation.")],
            Credits = [new(8, "Synthetic creator", TvCreditRole.Creator), new(9, "Synthetic actor", TvCreditRole.Cast)],
        };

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
