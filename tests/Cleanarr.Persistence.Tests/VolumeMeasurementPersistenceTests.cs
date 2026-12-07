using System.Globalization;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Television;

namespace Cleanarr.Persistence.Tests;

/// <summary>
///     The per-volume run records of design 07 PR 4: movie and TV volume rows round-trip through the run repositories,
///     are ordered by volume name, cascade with their run, are never shown for another run, and read back fail-closed
///     when stored values are garbled. No row written by a volume-mode run holds a path. Every path is a placeholder.
/// </summary>
public sealed class VolumeMeasurementPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly SqliteDatabaseFixture _fixture = new();

    public void Dispose() =>
        _fixture.Dispose();

    [Fact]
    public async Task MovieVolumeRows_RoundTripWithEveryField_OrderedByName_AndLeaveTheLegacyColumnsNull()
    {
        var repository = new RankingRunRepository(_fixture.CreateContext());
        var runId = await repository.StartRunAsync(1, Now, "fingerprint-a");

        var failure = new RankingRunSourceFailure
        {
            Source = StorageSourceNames.Storage,
            ErrorMessage = "Storage volume 'disk_c' did not respond within the measurement timeout.",
            OccurredUtc = Now,
            Severity = SourceFailureSeverity.Informational,
        };

        await repository.CompleteVolumeRunAsync(runId, Now.AddMinutes(1), [failure], [.. Enumerable.Reverse(Records())]);

        var latest = (await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync())!;

        Assert.Equal(RankingRunStatus.Completed, latest.Status);
        Assert.Equal(Now.AddMinutes(1), latest.CompletedUtc);
        Assert.Equal("fingerprint-a", latest.StorageLayoutFingerprint);
        Assert.Equal(Records(), latest.VolumeMeasurements);
        Assert.Null(latest.StorageFreeBytes);
        Assert.Null(latest.StorageTotalBytes);
        Assert.Null(latest.StorageAsOfUtc);
        Assert.Null(latest.RecommendationItemCount);
        Assert.Null(latest.RecommendationTotalReclaimedBytes);
        Assert.Equal([failure], latest.Failures);
    }

    [Fact]
    public async Task TvVolumeRows_RoundTripWithEveryField_OrderedByName_FromBothLatestRunQueries()
    {
        var (store, run) = await StartTvRunAsync("fingerprint-a");

        await store.CompleteRunAsync(Completed(run) with
            {
                VolumeMeasurements = [.. Enumerable.Reverse(Records())],
            },
            [TvItem(1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = StorageAllocation.Allocated(StorageVolumeName.Create("disk_a")),
            });

        var read = new TvRankingRepository(Factory());

        Assert.Equal(Records(), (await read.GetLatestRunAsync())!.VolumeMeasurements);
        Assert.Equal(Records(), (await read.GetLatestCompletedRunAsync())!.VolumeMeasurements);
    }

    [Fact]
    public async Task StoredCodes_AreTheFixedValues_NotEnumOrdinals()
    {
        var movieRun = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, "fingerprint-a");

        await new RankingRunRepository(_fixture.CreateContext()).CompleteVolumeRunAsync(movieRun,
            Now.AddMinutes(1),
            [],
            Records());

        var (store, tvRun) = await StartTvRunAsync(null);

        await store.CompleteRunAsync(Completed(tvRun) with
            {
                VolumeMeasurements = Records(),
            },
            [TvItem(1)]);

        await using var db = _fixture.CreateContext();

        var movieRows = await db.Set<RankingRunVolumeMeasurementEntity>().ToListAsync();
        var tvRows = await db.Set<TvRunVolumeMeasurementEntity>().ToListAsync();

        // Available 1, Stale 3, Failed 4; Stale 6, TimedOut 5 (design 07 section 9 style fixed codes, none zero).
        List<(string, int, int?)> expected = [("disk_a", 1, null), ("disk_b", 3, 6), ("disk_c", 4, 5)];

        Assert.Equal(expected,
            movieRows
                .OrderBy(row => row.VolumeName, StringComparer.Ordinal)
                .Select(row => (row.VolumeName, row.Status, row.FailureCategory)));

        Assert.Equal(expected,
            tvRows
                .OrderBy(row => row.VolumeName, StringComparer.Ordinal)
                .Select(row => (row.VolumeName, row.Status, row.FailureCategory)));
    }

    [Fact]
    public async Task LegacyRuns_ReadBackWithNoVolumeRows_AndNeverShowAnOlderRunsRows()
    {
        var movieRepository = new RankingRunRepository(_fixture.CreateContext());
        var olderMovieRun = await movieRepository.StartRunAsync(1, Now, "fingerprint-a");
        await movieRepository.CompleteVolumeRunAsync(olderMovieRun, Now.AddMinutes(1), [], Records());
        var legacyMovieRun = await movieRepository.StartRunAsync(1, Now.AddHours(1));
        await movieRepository.CompleteRunAsync(legacyMovieRun, Now.AddHours(1), 10, 100, Now.AddHours(1), 0, 0);

        var latestMovie = (await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync())!;
        Assert.Equal(legacyMovieRun, latestMovie.RunId);
        Assert.Empty(latestMovie.VolumeMeasurements);
        Assert.Equal(10, latestMovie.StorageFreeBytes);

        var (store, olderTvRun) = await StartTvRunAsync("fingerprint-a");

        await store.CompleteRunAsync(Completed(olderTvRun) with
            {
                VolumeMeasurements = Records(),
            },
            [TvItem(1)],
            new Dictionary<int, StorageAllocation>
            {
                [1] = StorageAllocation.NotAllocated(StorageAllocationCode.Unmapped),
            });

        var legacyTvRun = new RankingRunRecord
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now.AddHours(1),
            Status = RankingRunStatus.Running,
            PolicyVersion = 1,
            Failures = [],
        };

        await store.StartRunAsync(legacyTvRun);

        // A running run already reads with no rows of its own.
        Assert.Empty((await new TvRankingRepository(Factory()).GetLatestRunAsync())!.VolumeMeasurements);

        await store.CompleteRunAsync(legacyTvRun with
            {
                Status = RankingRunStatus.Completed,
                CompletedUtc = Now.AddHours(1),
            },
            [TvItem(1)]);

        var read = new TvRankingRepository(Factory());
        Assert.Equal(legacyTvRun.RunId, (await read.GetLatestCompletedRunAsync())!.RunId);
        Assert.Empty((await read.GetLatestCompletedRunAsync())!.VolumeMeasurements);
        Assert.Empty((await read.GetLatestRunAsync())!.VolumeMeasurements);
    }

    [Fact]
    public async Task VolumeRowsWrittenByTheRepositories_CascadeWithTheirRun()
    {
        var movieRun = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, "fingerprint-a");

        await new RankingRunRepository(_fixture.CreateContext()).CompleteVolumeRunAsync(movieRun,
            Now.AddMinutes(1),
            [],
            Records());

        var (store, tvRun) = await StartTvRunAsync(null);

        await store.CompleteRunAsync(Completed(tvRun) with
            {
                VolumeMeasurements = Records(),
            },
            [TvItem(1)]);

        await using var db = _fixture.CreateContext();
        Assert.Equal(3, await db.Set<RankingRunVolumeMeasurementEntity>().CountAsync());
        Assert.Equal(3, await db.Set<TvRunVolumeMeasurementEntity>().CountAsync());

        await db.RankingRuns.ExecuteDeleteAsync();
        await db.Set<TvRunEntity>().ExecuteDeleteAsync();

        Assert.Empty(await db.Set<RankingRunVolumeMeasurementEntity>().ToListAsync());
        Assert.Empty(await db.Set<TvRunVolumeMeasurementEntity>().ToListAsync());
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(99, null)]
    [InlineData(-1, 1)]
    [InlineData(1, 3)]
    [InlineData(2, null)]
    [InlineData(4, 99)]
    [InlineData(4, 0)]
    public async Task GarbledStoredStatusOrCategory_ReadsBackAsFailedMeasurement(int status, int? category)
    {
        var movieRun = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, "fingerprint-a");
        var (_, tvRun) = await StartTvRunAsync("fingerprint-a");

        await using (var db = _fixture.CreateContext())
        {
            db.Add(MovieRow(movieRun, "disk_a", status, category));
            db.Add(MovieRow(movieRun, "disk_b", 1, null));
            db.Add(TvRow(tvRun.RunId, "disk_a", status, category));
            db.Add(TvRow(tvRun.RunId, "disk_b", 1, null));
            await db.SaveChangesAsync();
        }

        var movie = (await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync())!.VolumeMeasurements;
        var tv = (await new TvRankingRepository(Factory()).GetLatestRunAsync())!.VolumeMeasurements;

        foreach (var rows in new[] { movie, tv })
        {
            Assert.Equal(2, rows.Count);

            // The figures and counts still read back; only the status and category fail closed.
            Assert.Equal(new RunVolumeMeasurement
                {
                    VolumeName = StorageVolumeName.Create("disk_a"),
                    GroupName = "disk_a",
                    Status = StorageVolumeStatus.Failed,
                    FailureCategory = StorageVolumeFailureCategory.MeasurementFailed,
                    FreeBytes = 400,
                    TotalBytes = 1_000,
                    AsOfUtc = Now,
                    RecommendationItemCount = 2,
                    RecommendationReclaimedBytes = 300,
                },
                rows[0]);

            Assert.Equal((StorageVolumeStatus.Available, (StorageVolumeFailureCategory?)null),
                (rows[1].Status, rows[1].FailureCategory));
        }
    }

    [Theory]
    [InlineData("Disk-A")]
    [InlineData("")]
    [InlineData("disk a")]
    public async Task AnUnreadableStoredVolumeName_DropsOnlyThatRow(string volumeName)
    {
        var movieRun = await new RankingRunRepository(_fixture.CreateContext()).StartRunAsync(1, Now, "fingerprint-a");
        var (_, tvRun) = await StartTvRunAsync("fingerprint-a");

        await using (var db = _fixture.CreateContext())
        {
            db.Add(MovieRow(movieRun, volumeName, 1, null));
            db.Add(MovieRow(movieRun, "disk_b", 1, null));
            db.Add(TvRow(tvRun.RunId, volumeName, 1, null));
            db.Add(TvRow(tvRun.RunId, "disk_b", 1, null));
            await db.SaveChangesAsync();
        }

        var movie = (await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync())!.VolumeMeasurements;
        var tv = (await new TvRankingRepository(Factory()).GetLatestRunAsync())!.VolumeMeasurements;

        Assert.Equal("disk_b", Assert.Single(movie).VolumeName.Value);
        Assert.Equal("disk_b", Assert.Single(tv).VolumeName.Value);
    }

    /// <summary>
    ///     Volume-mode movie and TV runs driven through the real workflows and repositories, with a group, a withheld
    ///     volume, and sentinel paths in both styles, write volume rows and failures that hold no <c>/</c> or <c>\</c>.
    /// </summary>
    [Fact]
    public async Task VolumeModeRuns_WriteVolumeRowsAndFailuresWithNoPath()
    {
        var layout = Layout();
        var clock = new FrozenClock(Now);

        var measurements = new FixedMeasurements(new([
            Available("disk_a", "fs-1"),
            Available("disk_b", "fs-1"),
            new()
            {
                Name = StorageVolumeName.Create("disk_c"),
                Status = StorageVolumeStatus.Failed,
                FailureCategory = StorageVolumeFailureCategory.NotMounted,
            },
        ]));

        await new RankingWorkflow(clock,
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
                layout,
                measurements)
            .RunAsync();

        var tvProtections = new TvProtectionRepository(Factory(), clock);

        await new TvRankingWorkflow(new TvPolicyRepository(Factory(), clock),
                tvProtections,
                new TvGatherer(),
                new TvRankingRepository(Factory()),
                new TvRankingProgressTracker(),
                clock,
                new TvStorageRecommendationWorkflow(new NullTvStorageMeasurementProvider(),
                    tvProtections,
                    new DeletionAuditRepository(Factory()),
                    clock,
                    layout,
                    measurements),
                new SeerrRequesterDirectory(),
                layout,
                measurements)
            .RunAsync();

        Assert.Equal(2, measurements.Calls);

        var movieRun = (await new RankingRunRepository(_fixture.CreateContext()).GetLatestAsync())!;
        var tvRun = (await new TvRankingRepository(Factory()).GetLatestCompletedRunAsync())!;

        foreach (var records in new[] { movieRun.VolumeMeasurements, tvRun.VolumeMeasurements })
        {
            Assert.Equal(["disk_a", "disk_b", "disk_c"], records.Select(record => record.VolumeName.Value));
            Assert.Equal(["disk_a + disk_b", "disk_a + disk_b", null], records.Select(record => record.GroupName));
        }

        Assert.Contains(movieRun.Failures,
            failure => failure is
            {
                ErrorMessage: "Storage volume 'disk_c' is not on a mounted volume.",
                Severity: SourceFailureSeverity.Informational,
            });

        Assert.Contains(tvRun.Failures,
            failure => failure is
            {
                ErrorMessage: "Storage volume 'disk_c' is not on a mounted volume.",
                Severity: SourceFailureSeverity.Informational,
            });

        await using var db = _fixture.CreateContext();

        var text = new List<string?>();
        text.AddRange(await db.Set<RankingRunVolumeMeasurementEntity>().Select(row => row.VolumeName).ToListAsync());
        text.AddRange(await db.Set<RankingRunVolumeMeasurementEntity>().Select(row => row.GroupName).ToListAsync());
        text.AddRange(await db.Set<TvRunVolumeMeasurementEntity>().Select(row => row.VolumeName).ToListAsync());
        text.AddRange(await db.Set<TvRunVolumeMeasurementEntity>().Select(row => row.GroupName).ToListAsync());
        text.AddRange(await db.RankingRunSourceFailures.Select(row => row.ErrorMessage).ToListAsync());
        text.AddRange(await db.Set<TvRunFailureEntity>().Select(row => row.ErrorMessage).ToListAsync());

        Assert.Contains(text, value => value is not null && value.Contains(" + ", StringComparison.Ordinal));

        Assert.DoesNotContain(text,
            value => value is not null &&
                     (value.Contains('/') ||
                      value.Contains('\\') ||
                      value.Contains("Sample", StringComparison.Ordinal) ||
                      value.Contains("media", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    ///     One full available row, one stale row that keeps its group and figures, and one withheld row with nulls, in
    ///     name order.
    /// </summary>
    private static List<RunVolumeMeasurement> Records() =>
    [
        new()
        {
            VolumeName = StorageVolumeName.Create("disk_a"),
            GroupName = "disk_a",
            Status = StorageVolumeStatus.Available,
            FreeBytes = 400,
            TotalBytes = 1_000,
            AsOfUtc = Now,
            RecommendationItemCount = 2,
            RecommendationReclaimedBytes = 300,
        },
        new()
        {
            VolumeName = StorageVolumeName.Create("disk_b"),
            GroupName = "disk_b",
            Status = StorageVolumeStatus.Stale,
            FailureCategory = StorageVolumeFailureCategory.Stale,
            FreeBytes = 5,
            TotalBytes = 50,
            AsOfUtc = Now.AddHours(-3),
        },
        new()
        {
            VolumeName = StorageVolumeName.Create("disk_c"),
            Status = StorageVolumeStatus.Failed,
            FailureCategory = StorageVolumeFailureCategory.TimedOut,
        },
    ];

    private static RankingRunVolumeMeasurementEntity MovieRow(Guid runId, string volume, int status, int? category) =>
        new()
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            VolumeName = volume,
            GroupName = "disk_a",
            Status = status,
            FailureCategory = category,
            FreeBytes = 400,
            TotalBytes = 1_000,
            AsOfUtc = Now,
            RecommendationItemCount = 2,
            RecommendationReclaimedBytes = 300,
        };

    private static TvRunVolumeMeasurementEntity TvRow(Guid runId, string volume, int status, int? category) =>
        new()
        {
            Id = Guid.NewGuid(),
            RunId = runId,
            VolumeName = volume,
            GroupName = "disk_a",
            Status = status,
            FailureCategory = category,
            FreeBytes = 400,
            TotalBytes = 1_000,
            AsOfUtc = Now,
            RecommendationItemCount = 2,
            RecommendationReclaimedBytes = 300,
        };

    private static StorageVolumeMeasurementEntry Available(string volume, string identity) =>
        new()
        {
            Name = StorageVolumeName.Create(volume),
            Status = StorageVolumeStatus.Available,
            FreeBytes = 0,
            TotalBytes = 1_000,
            AsOfUtc = Now,
            Identity = identity,
        };

    private static StorageLayout Layout()
    {
        return new([Volume("disk_a", "/media/disk_a"), Volume("disk_b", "/media/disk_b"), Volume("disk_c", "/media/disk_c")],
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
            Title = "Synthetic series",
            PolicyVersion = 1,
            EvaluatedUtc = Now,
        };

    private sealed class FixedMeasurements(StorageVolumeMeasurementSet set) : IStorageVolumeMeasurementService
    {
        public int Calls { get; private set; }

        public Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default)
        {
            Calls++;

            return Task.FromResult(set);
        }
    }

    /// <summary>Two movies: one on disk_a, and one Radarr maps nowhere. Neither is scored, so nothing is selected.</summary>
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
                    Candidate(1, new("/remote/movies/Sample Film A", ["/remote/movies/Sample Film A/a.mkv"])),
                    Candidate(2, new(@"C:\Elsewhere\Sample Film B", [])),
                ],
                Failures = [],
            });

        private static RankingCandidate Candidate(int tmdbId, ArrStorageLocation location)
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

    /// <summary>Two series: one on disk_b through a Windows-style prefix, and one Sonarr maps nowhere.</summary>
    private sealed class TvGatherer : ITvRankingInputGatherer
    {
        public Task<TvGatheringResult> GatherAsync(
            SeriesPolicy policy,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new TvGatheringResult([Input(1), Input(2)], [])
            {
                StorageLocations = new Dictionary<int, ArrStorageLocation>
                {
                    [1] = new(@"D:\Media\TV\Sample Series A", [@"D:\Media\TV\Sample Series A\s01e01.mkv"]),
                    [2] = new("/remote/elsewhere/Sample Series B", []),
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
