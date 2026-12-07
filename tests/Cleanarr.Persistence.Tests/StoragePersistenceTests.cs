using System.Globalization;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Television;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     Multi-volume storage persistence (design 07 PR 3): snapshot allocations, run fingerprints, the volume measurement
///     tables, the upgrade of an existing database, and the rule that no path is ever persisted. Every path is a
///     placeholder.
/// </summary>
public sealed class StoragePersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task MovieAllocations_RoundTripByRunAndTmdbId()
    {
        var runId = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, Layout().Fingerprint);

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId,
            [Snapshot(runId, 1), Snapshot(runId, 2)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_a"),
                [2] = Not(StorageAllocationCode.Inconsistent),
            });

        // A run that is not completed offers no allocations, as for TV.
        Assert.Empty(await new RankingSnapshotRepository(_fixture.CreateContext()).GetAllocationsAsync(runId));

        await CompleteMovieRunAsync(runId);

        var allocations = await new RankingSnapshotRepository(_fixture.CreateContext()).GetAllocationsAsync(runId);

        Assert.Equal(new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_a"),
                [2] = Not(StorageAllocationCode.Inconsistent),
            },
            allocations);

        Assert.Empty(await new RankingSnapshotRepository(_fixture.CreateContext()).GetAllocationsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task MovieFingerprint_IsReadByRunId_AndOnTheRunRecord()
    {
        var fingerprint = Layout().Fingerprint;
        var repository = new RankingRunRepository(_fixture.CreateContext());
        var volumeRun = await repository.StartRunAsync(1, Now, fingerprint);
        var legacyRun = await repository.StartRunAsync(1, Now.AddMinutes(1));

        Assert.Equal(fingerprint, await repository.GetStorageLayoutFingerprintAsync(volumeRun));
        Assert.Null(await repository.GetStorageLayoutFingerprintAsync(legacyRun));
        Assert.Null(await repository.GetStorageLayoutFingerprintAsync(Guid.NewGuid()));

        Assert.Null((await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync())!.StorageLayoutFingerprint);
    }

    [Fact]
    public async Task MovieLegacySave_StoresNoAllocations()
    {
        var runId = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now);

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId, [Snapshot(runId, 1)]);

        await using var db = _fixture.CreateContext();
        Assert.Empty(await db.Set<RankingSnapshotStorageAllocationEntity>().ToListAsync());
    }

    [Fact]
    public async Task MovieResave_ReplacesTheRunsAllocations()
    {
        var runId = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, Layout().Fingerprint);

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId,
            [Snapshot(runId, 1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_a"),
            });

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId,
            [Snapshot(runId, 1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = Not(StorageAllocationCode.Unmapped),
            });

        await CompleteMovieRunAsync(runId);

        await using var db = _fixture.CreateContext();
        var row = Assert.Single(await db.Set<RankingSnapshotStorageAllocationEntity>().ToListAsync());
        Assert.Null(row.VolumeName);

        Assert.Equal(Not(StorageAllocationCode.Unmapped),
            (await new RankingSnapshotRepository(_fixture.CreateContext()).GetAllocationsAsync(runId))[1]);
    }

    [Fact]
    public async Task MovieSave_RefusesAllocationsThatDoNotNameExactlyTheSnapshots()
    {
        var runId = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, Layout().Fingerprint);
        var repository = new RankingSnapshotRepository(_fixture.CreateContext());

        await Assert.ThrowsAsync<ArgumentException>(() => repository.SaveAsync(runId,
            [Snapshot(runId, 1), Snapshot(runId, 2)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_a"),
            }));

        await Assert.ThrowsAsync<ArgumentException>(() => repository.SaveAsync(runId,
            [Snapshot(runId, 1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_a"),
                [3] = On("disk_a"),
            }));

        await using var db = _fixture.CreateContext();
        Assert.Empty(await db.RankingSnapshots.ToListAsync());
    }

    [Fact]
    public async Task TvAllocationsAndFingerprint_RoundTrip()
    {
        var fingerprint = Layout().Fingerprint;
        var (store, run) = await StartTvRunAsync(fingerprint);

        await store.CompleteRunAsync(Completed(run),
            [TvItem(1), TvItem(2)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_b"),
                [2] = Not(StorageAllocationCode.PathMissing),
            });

        var read = new TvRankingRepository(Factory());

        Assert.Equal(fingerprint, (await read.GetLatestCompletedRunAsync())!.StorageLayoutFingerprint);

        Assert.Equal(new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_b"),
                [2] = Not(StorageAllocationCode.PathMissing),
            },
            await read.GetAllocationsAsync(run.RunId));
    }

    [Fact]
    public async Task TvLegacyRun_StoresNoFingerprintAndNoAllocations()
    {
        var (store, run) = await StartTvRunAsync(null);

        await store.CompleteRunAsync(Completed(run), [TvItem(1)]);

        var read = new TvRankingRepository(Factory());
        Assert.Null((await read.GetLatestCompletedRunAsync())!.StorageLayoutFingerprint);
        Assert.Empty(await read.GetAllocationsAsync(run.RunId));
    }

    [Fact]
    public async Task TvComplete_RefusesMismatchedAllocationsAndAChangedFingerprint()
    {
        var (store, run) = await StartTvRunAsync(Layout().Fingerprint);

        await Assert.ThrowsAsync<ArgumentException>(() => store.CompleteRunAsync(Completed(run),
            [TvItem(1), TvItem(2)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_b"),
            }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CompleteRunAsync(Completed(run) with
            {
                StorageLayoutFingerprint = null,
            },
            [TvItem(1)],
            null));
    }

    [Fact]
    public async Task TvAllocations_OfARunThatIsNotCompleted_AreEmpty()
    {
        var (_, run) = await StartTvRunAsync(Layout().Fingerprint);

        Assert.Empty(await new TvRankingRepository(Factory()).GetAllocationsAsync(run.RunId));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(0, "disk_a")]
    [InlineData(1, null)]
    [InlineData(1, "Disk-A")]
    [InlineData(2, "disk_a")]
    [InlineData(99, null)]
    [InlineData(-1, null)]
    public async Task StoredRowsThatCannotBeReadBackExactly_AreUnallocated(int code, string? volumeName)
    {
        var runId = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, Layout().Fingerprint);

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId,
            [Snapshot(runId, 1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_a"),
            });

        await CompleteMovieRunAsync(runId);

        var (tvStore, tvRun) = await StartTvRunAsync(Layout().Fingerprint);

        await tvStore.CompleteRunAsync(Completed(tvRun),
            [TvItem(1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_b"),
            });

        await using (var db = _fixture.CreateContext())
        {
            await db
                .Set<RankingSnapshotStorageAllocationEntity>()
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Code, code)
                    .SetProperty(a => a.VolumeName, volumeName));

            await db
                .Set<TvSnapshotStorageAllocationEntity>()
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Code, code)
                    .SetProperty(a => a.VolumeName, volumeName));
        }

        Assert.Equal(Not(StorageAllocationCode.PathMissing),
            (await new RankingSnapshotRepository(_fixture.CreateContext()).GetAllocationsAsync(runId))[1]);

        Assert.Equal(Not(StorageAllocationCode.PathMissing),
            (await new TvRankingRepository(Factory()).GetAllocationsAsync(tvRun.RunId))[1]);
    }

    [Fact]
    public async Task Allocations_CascadeWithTheirSnapshots()
    {
        var runId = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, Layout().Fingerprint);

        await new RankingSnapshotRepository(_fixture.CreateContext()).SaveAsync(runId,
            [Snapshot(runId, 1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_a"),
            });

        var (tvStore, tvRun) = await StartTvRunAsync(Layout().Fingerprint);

        await tvStore.CompleteRunAsync(Completed(tvRun),
            [TvItem(1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = On("disk_b"),
            });

        await using var db = _fixture.CreateContext();
        await db.RankingSnapshots.ExecuteDeleteAsync();
        await db.Set<TvRunEntity>().ExecuteDeleteAsync();

        Assert.Empty(await db.Set<RankingSnapshotStorageAllocationEntity>().ToListAsync());
        Assert.Empty(await db.Set<TvSnapshotStorageAllocationEntity>().ToListAsync());
    }

    [Fact]
    public async Task VolumeMeasurements_RoundTrip_CascadeWithTheirRun_AndAreUniquePerVolume()
    {
        var movieRun = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, Layout().Fingerprint);
        var (_, tvRun) = await StartTvRunAsync(Layout().Fingerprint);

        await using (var db = _fixture.CreateContext())
        {
            db.Add(MovieMeasurement(movieRun, "disk_a"));
            db.Add(TvMeasurement(tvRun.RunId, "disk_a"));
            await db.SaveChangesAsync();
        }

        await using (var db = _fixture.CreateContext())
        {
            var movie = Assert.Single(await db.Set<RankingRunVolumeMeasurementEntity>().ToListAsync());
            Assert.Equal(("disk_a", "disk_a + disk_b", 400L, 1_000L, Now), (movie.VolumeName, movie.GroupName, movie.FreeBytes!.Value, movie.TotalBytes!.Value, movie.AsOfUtc!.Value));
            Assert.Single(await db.Set<TvRunVolumeMeasurementEntity>().ToListAsync());
        }

        await using (var db = _fixture.CreateContext())
        {
            db.Add(MovieMeasurement(movieRun, "disk_a"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = _fixture.CreateContext())
        {
            db.Add(TvMeasurement(tvRun.RunId, "disk_a"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }

        await using (var db = _fixture.CreateContext())
        {
            await db.RankingRuns.ExecuteDeleteAsync();
            await db.Set<TvRunEntity>().ExecuteDeleteAsync();

            Assert.Empty(await db.Set<RankingRunVolumeMeasurementEntity>().ToListAsync());
            Assert.Empty(await db.Set<TvRunVolumeMeasurementEntity>().ToListAsync());
        }
    }

    /// <summary>
    ///     Volume-mode movie and TV runs, driven through the real workflows and repositories with sentinel Radarr and
    ///     Sonarr paths in both styles, persist no path: every text column of the new tables, and both fingerprint
    ///     columns, are free of <c>/</c> and <c>\</c>. The columns come from the EF model, so a new text column is
    ///     scanned without changing this test.
    /// </summary>
    [Fact]
    public async Task VolumeModeRuns_PersistNoPath()
    {
        var layout = Layout();
        var clock = new FrozenClock(Now);

        var movieWorkflow = new RankingWorkflow(clock,
            new ScoringPolicyRepository(_fixture.CreateContext(), clock),
            new ProtectionRuleRepository(new TestDbContextFactory(_fixture.CreateContext), clock),
            new MovieGatherer(),
            new EligibilityEvaluator(),
            new MovieProtectionEvaluator(new ProtectionEvaluator()),
            new ScoreAggregator([]),
            new NullStorageMeasurementProvider(),
            new StorageRecommendationSelector(),
            new RankingSnapshotRepository(_fixture.CreateContext()),
            new RankingRunRepository(_fixture.CreateContext()),
            new RankingProgressTracker(),
            new SeerrRequesterDirectory(),
            layout);

        await movieWorkflow.RunAsync();

        var tvProtections = new TvProtectionRepository(Factory(), clock);

        var tvWorkflow = new TvRankingWorkflow(new TvPolicyRepository(Factory(), clock),
            tvProtections,
            new TvGatherer(),
            new TvRankingRepository(Factory()),
            new TvRankingProgressTracker(),
            clock,
            new TvStorageRecommendationWorkflow(new NullTvStorageMeasurementProvider(), tvProtections, new DeletionAuditRepository(Factory()), clock, layout),
            new SeerrRequesterDirectory(),
            layout);

        await tvWorkflow.RunAsync();

        await using var db = _fixture.CreateContext();

        // The runs really allocated: every outcome is present, so the scan covers rows of each kind.
        Assert.Equal(4, await db.Set<RankingSnapshotStorageAllocationEntity>().CountAsync());
        Assert.Equal(3, await db.Set<TvSnapshotStorageAllocationEntity>().CountAsync());
        Assert.Contains(await db.Set<RankingSnapshotStorageAllocationEntity>().Select(a => a.VolumeName).ToListAsync(), name => name is not null);

        List<(string Table, string Column)> columns =
        [
            .. new[]
                {
                    typeof(RankingSnapshotStorageAllocationEntity),
                    typeof(TvSnapshotStorageAllocationEntity),
                    typeof(RankingRunVolumeMeasurementEntity),
                    typeof(TvRunVolumeMeasurementEntity),
                }
                .SelectMany(type => TextColumns(db, type)),
            (Table(db, typeof(RankingRunEntity)), "StorageLayoutFingerprint"),
            (Table(db, typeof(TvRunEntity)), "StorageLayoutFingerprint"),
        ];

        Assert.Contains(columns, c => c.Column == "VolumeName");
        Assert.Contains(columns, c => c.Column == "GroupName");

        foreach (var (table, column) in columns)
        {
            // Table and column names come from the EF model, never from input.
            var sql = $"SELECT \"{column}\" AS \"Value\" FROM \"{table}\" WHERE \"{column}\" IS NOT NULL";

            var values = await db
                .Database
                .SqlQueryRaw<string>(sql)
                .ToListAsync();

            Assert.DoesNotContain(values, value => value.Contains('/') || value.Contains('\\'));
            Assert.DoesNotContain(values, value => value.Contains("Sample", StringComparison.Ordinal));
        }

        var runFailures = await db.RankingRunSourceFailures.Select(f => f.ErrorMessage).ToListAsync();
        var tvFailures = await db.Set<TvRunFailureEntity>().Select(f => f.ErrorMessage).ToListAsync();
        Assert.Contains("3 movies could not be assigned to a storage volume.", runFailures);
        Assert.Contains("2 series could not be assigned to a storage volume.", tvFailures);
        Assert.DoesNotContain(runFailures.Concat(tvFailures), value => value.Contains('/') || value.Contains('\\'));
    }

    /// <summary>
    ///     A database at the migration before this feature, holding movie and TV runs and snapshots, migrates with every
    ///     existing value unchanged, no fingerprint, and no allocation or measurement rows.
    /// </summary>
    [Fact]
    public async Task UpgradedDatabase_KeepsEveryExistingRowUntouched()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<CleanarrDbContext>().UseSqlite(connection)
            .Options;

        var movieRun = Guid.NewGuid();
        var tvRun = Guid.NewGuid();
        string[] tables = ["RankingRuns", "RankingSnapshots", "TvRuns", "TvSnapshots"];
        Dictionary<string, List<string>> before;
        Dictionary<string, List<string>> beforeColumns = [];

        await using (var db = new CleanarrDbContext(options))
        {
            await db
                .GetService<IMigrator>()
                .MigrateAsync("20261130134410_AddSourceFailureSeverity");

            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");

            await InsertAsync(connection,
                "RankingRuns",
                new()
                {
                    ["Id"] = Text(movieRun),
                    ["Status"] = "Completed",
                });

            await InsertAsync(connection,
                "RankingSnapshots",
                new()
                {
                    ["Id"] = Text(Guid.NewGuid()),
                    ["RunId"] = Text(movieRun),
                });

            await InsertAsync(connection,
                "TvRuns",
                new()
                {
                    ["Id"] = Text(tvRun),
                    ["Status"] = "Completed",
                });

            await InsertAsync(connection,
                "TvSnapshots",
                new()
                {
                    ["RunId"] = Text(tvRun),
                });

            before = [];

            foreach (var table in tables)
            {
                beforeColumns[table] = await ColumnsAsync(connection, table);
                before[table] = await RowsAsync(connection, table, beforeColumns[table]);
            }
        }

        await using (var db = new CleanarrDbContext(options))
            await db.Database.MigrateAsync();

        // Later migrations may add columns to these tables; every value that existed before must be unchanged.
        foreach (var table in tables)
        {
            Assert.Single(before[table]);
            Assert.Equal(before[table], await RowsAsync(connection, table, beforeColumns[table]));
        }

        await using (var db = new CleanarrDbContext(options))
        {
            Assert.Null(await db.RankingRuns.Select(r => r.StorageLayoutFingerprint).SingleAsync());
            Assert.Null(await db.Set<TvRunEntity>().Select(r => r.StorageLayoutFingerprint).SingleAsync());
            Assert.Empty(await db.Set<RankingSnapshotStorageAllocationEntity>().ToListAsync());
            Assert.Empty(await db.Set<TvSnapshotStorageAllocationEntity>().ToListAsync());
            Assert.Empty(await db.Set<RankingRunVolumeMeasurementEntity>().ToListAsync());
            Assert.Empty(await db.Set<TvRunVolumeMeasurementEntity>().ToListAsync());
        }

        Assert.Null(await new RankingRunRepository(new(options)).GetStorageLayoutFingerprintAsync(movieRun));
        Assert.Empty(await new RankingSnapshotRepository(new(options)).GetAllocationsAsync(movieRun));
    }

    private static StorageLayout Layout()
    {
        return new([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b")],
        [
            Mapping(StorageSource.Radarr, "/remote/movies", "disk_a"),
            Mapping(StorageSource.Sonarr, "/remote/tv", "disk_b"),
            Mapping(StorageSource.Sonarr, @"D:\Media\TV", "disk_b"),
        ]);

        static StorageVolume Volume(string name, string path) =>
            new(StorageVolumeName.Create(name), path);

        static StoragePathMapping Mapping(StorageSource source, string remotePath, string volume)
        {
            Assert.True(RemotePathPrefix.TryParse(remotePath, out var prefix));

            return new(source, prefix!, StorageVolumeName.Create(volume));
        }
    }

    private static StorageAllocation On(string volume) =>
        StorageAllocation.Allocated(StorageVolumeName.Create(volume));

    private static StorageAllocation Not(StorageAllocationCode code) =>
        StorageAllocation.NotAllocated(code);

    private static RankingSnapshot Snapshot(Guid runId, int tmdbId) =>
        new()
        {
            RunId = runId,
            Movie = new()
            {
                TmdbId = tmdbId,
            },
            MovieTitle = "Sample Film",
            ReleaseYear = 2000,
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = Now,
        };

    private async Task CompleteMovieRunAsync(Guid runId) =>
        await new RankingRunRepository(_fixture.CreateContext()).CompleteRunAsync(runId,
            Now.AddMinutes(1),
            null,
            null,
            null,
            null,
            null);

    private TestFactory Factory() =>
        new(_fixture.CreateContext);

    private async Task<(TvRankingRepository Store, RankingRunRecord Run)> StartTvRunAsync(string? fingerprint)
    {
        // A TV run references its policy version; reading the current policy creates the default row.
        await new TvPolicyRepository(Factory(), new FrozenClock(Now)).GetCurrentAsync();

        var store = new TvRankingRepository(Factory());

        var run = new RankingRunRecord
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now,
            Status = RankingRunStatus.Running,
            PolicyVersion = 1,
            StorageLayoutFingerprint = fingerprint,
            Failures = [],
        };

        await store.StartRunAsync(run);

        return (store, run);
    }

    private static RankingRunRecord Completed(RankingRunRecord run) =>
        run with
        {
            Status = RankingRunStatus.Completed,
            CompletedUtc = Now.AddMinutes(1),
        };

    private static TvRankingItem TvItem(int sonarrId) =>
        new()
        {
            SonarrId = sonarrId,
            Title = "Sample Series",
            PolicyVersion = 1,
            EvaluatedUtc = Now,
        };

    private static RankingRunVolumeMeasurementEntity MovieMeasurement(Guid runId, string volume) =>
        new()
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            VolumeName = volume,
            GroupName = "disk_a + disk_b",
            FreeBytes = 400,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

    private static TvRunVolumeMeasurementEntity TvMeasurement(Guid runId, string volume) =>
        new()
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            VolumeName = volume,
            GroupName = "disk_a + disk_b",
            FreeBytes = 400,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

    private static string Table(CleanarrDbContext db, Type entity) =>
        db.Model.FindEntityType(entity)!.GetTableName()!;

    private static IEnumerable<(string Table, string Column)> TextColumns(CleanarrDbContext db, Type entity)
    {
        var type = db.Model.FindEntityType(entity)!;
        var table = type.GetTableName()!;

        return type
            .GetProperties()
            .Where(property => property.ClrType == typeof(string))
            .Select(property => (table, property.GetColumnName()));
    }

    private static string Text(Guid value) =>
        value.ToString().ToUpperInvariant();

    /// <summary>Inserts a row with the given values and a placeholder for every other required column.</summary>
    private static async Task InsertAsync(SqliteConnection connection, string table, Dictionary<string, object> values)
    {
        foreach (var column in await TableInfoAsync(connection, table))
        {
            if (values.ContainsKey(column.Name) || !column.NotNull || column.HasDefault)
                continue;

            values[column.Name] = column.Type.ToUpperInvariant() switch
            {
                "TEXT" => "sample-value",
                "REAL" => 1.5,
                _ => 7,
            };
        }

        await using var command = connection.CreateCommand();
        var names = values.Keys.ToList();

        command.CommandText =
            $"INSERT INTO \"{table}\" ({string.Join(", ", names.Select(n => $"\"{n}\""))}) " +
            $"VALUES ({string.Join(", ", names.Select((_, i) => $"$p{i}"))})";

        for (var i = 0; i < names.Count; i++)
            command.Parameters.AddWithValue($"$p{i}", values[names[i]]);

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ColumnsAsync(SqliteConnection connection, string table) =>
        (await TableInfoAsync(connection, table))
        .Select(c => c.Name)
        .ToList();

    /// <summary>Reads every row of a table as one string per row, using only the given columns.</summary>
    private static async Task<List<string>> RowsAsync(SqliteConnection connection, string table, List<string> columns)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {string.Join(", ", columns.Select(c => $"\"{c}\""))} FROM \"{table}\"";
        await using var reader = await command.ExecuteReaderAsync();
        List<string> rows = [];

        while (await reader.ReadAsync())
            rows.Add(string.Join("|",
                Enumerable
                    .Range(0, reader.FieldCount)
                    .Select(i => $"{reader.GetName(i)}={Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)}")));

        return rows;
    }

    private static async Task<List<(string Name, string Type, bool NotNull, bool HasDefault)>> TableInfoAsync(
        SqliteConnection connection,
        string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\")";
        await using var reader = await command.ExecuteReaderAsync();
        List<(string, string, bool, bool)> columns = [];

        while (await reader.ReadAsync())
            columns.Add((reader.GetString(1), reader.GetString(2), reader.GetInt64(3) != 0, !reader.IsDBNull(4)));

        return columns;
    }

    /// <summary>Four movies: one allocated, one unmapped, one with no folder, and one with an inconsistent file.</summary>
    private sealed class MovieGatherer : IRankingInputGatherer
    {
        public Task<RankingInputGatheringResult> GatherAsync(
            ScoringPolicyContext policy,
            DateTimeOffset asOfUtc,
            bool requesterWatchEnabled = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new RankingInputGatheringResult
            {
                InventoryAvailable = true,
                Candidates =
                [
                    Candidate(1, new("/remote/movies/Sample Film A (2001)", ["/remote/movies/Sample Film A (2001)/a.mkv"])),
                    Candidate(2, new(@"C:\Elsewhere\Sample Film B", [])),
                    Candidate(3, null),
                    Candidate(4, new("/remote/movies/Sample Film D", [@"E:\Other\Sample Film D\d.mkv"])),
                ],
                Failures = [],
            });

        private static RankingCandidate Candidate(int tmdbId, ArrStorageLocation? location)
        {
            var identity = new MovieIdentity
            {
                TmdbId = tmdbId,
            };

            return new()
            {
                Correlation = MovieIdentityCorrelation.Resolved(new()
                    {
                        Source = MovieSource.Radarr,
                        SourceId = tmdbId.ToString(CultureInfo.InvariantCulture),
                    },
                    identity,
                    CorrelationConfidence.Confirmed,
                    Now),
                MovieTitle = "Synthetic movie",
                ReleaseYear = 2000,
                Input = new()
                {
                    Identity = identity,
                    Release = new(),
                    File = new()
                    {
                        HasFile = false,
                    },
                },
                SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
                StorageLocation = location,
            };
        }
    }

    /// <summary>Three series: one allocated through a Windows-style prefix, one unmapped, and one with no location.</summary>
    private sealed class TvGatherer : ITvRankingInputGatherer
    {
        public Task<TvGatheringResult> GatherAsync(
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new TvGatheringResult([Input(1), Input(2), Input(3)], [])
            {
                StorageLocations = new Dictionary<int, ArrStorageLocation>
                {
                    [1] = new(@"D:\Media\TV\Sample Series A", [@"D:\Media\TV\Sample Series A\s01e01.mkv"]),
                    [2] = new("/remote/elsewhere/Sample Series B", ["/remote/elsewhere/Sample Series B/e.mkv"]),
                },
            });

        private static SeriesScoringInput Input(int sonarrId) =>
            new()
            {
                Identity = new(sonarrId, 100 + sonarrId, 200 + sonarrId, null),
                Title = "Synthetic series",
                InventoryAsOfUtc = Now,
            };
    }

    private sealed class TestFactory(Func<CleanarrDbContext> create) : IDbContextFactory<CleanarrDbContext>
    {
        public CleanarrDbContext CreateDbContext() =>
            create();
    }
}
