using Cleanarr.Domain.Storage;

namespace Cleanarr.E2EHost.Scenarios;

/// <summary>
///     The <see cref="E2EScenario.MultiVolume" /> scenario (design 07 section 14): volume mode with four synthetic volumes,
///     Radarr and Sonarr path mappings under <c>/remote/...</c>, and a fake measurement service. Its identifiers, names
///     and figures are public so browser tests can name them, and <see cref="SeedLayoutChangedMovieRunAsync" /> seeds the
///     stale-fingerprint state those tests need. Every title, path and figure is synthetic.
/// </summary>
public static class MultiVolumeScenario
{
    public const string DiskA = "disk_a";
    public const string DiskB = "disk_b";
    public const string DiskC = "disk_c";
    public const string DiskD = "disk_d";

    /// <summary>The group disk_c and disk_d form, because they share one identity.</summary>
    public const string DiskCAndDGroup = DiskC + StorageVolumeMeasurementSet.GroupNameSeparator + DiskD;

    private const long Gibibyte = 1024L * 1024 * 1024;

    /// <summary>The movie free-space buffer, applied to every movie volume group.</summary>
    public const long MovieBufferBytes = 500 * Gibibyte;

    /// <summary>The TV free-space buffer, applied to every TV volume group.</summary>
    public const long TvBufferBytes = 300 * Gibibyte;

    public const long DiskAFreeBytes = 100 * Gibibyte;
    public const long DiskATotalBytes = 2_000 * Gibibyte;

    /// <summary>The free bytes of disk_c and disk_d, which are one filesystem and so report the same figures.</summary>
    public const long DiskCAndDFreeBytes = 50 * Gibibyte;

    public const long DiskCAndDTotalBytes = 4_000 * Gibibyte;

    /// <summary>Rankable movies on disk_a, in TMDb ID order. All three are recommended, because the deficit exceeds them.</summary>
    public const int MovieA1TmdbId = 950_001;

    public const int MovieA2TmdbId = 950_002;
    public const int MovieA3TmdbId = 950_003;

    /// <summary>A movie on disk_a protected by the recently-added grace period, so it is not rankable.</summary>
    public const int MovieAProtectedTmdbId = 950_004;

    /// <summary>A rankable movie on the withheld disk_b: listed as not counted, with code Allocated.</summary>
    public const int MovieB1TmdbId = 950_011;

    public const int MovieC1TmdbId = 950_021;
    public const int MovieC2TmdbId = 950_022;
    public const int MovieD1TmdbId = 950_031;

    /// <summary>A rankable movie whose folder is outside every Radarr mapping: listed as not counted, code Unmapped.</summary>
    public const int MovieUnmappedTmdbId = 950_041;

    /// <summary>Rankable series on disk_a.</summary>
    public const int SeriesA1SonarrId = 960_001;

    public const int SeriesA2SonarrId = 960_002;

    /// <summary>Rankable series on disk_c and disk_d, counted on the group <see cref="DiskCAndDGroup" />.</summary>
    public const int SeriesC1SonarrId = 960_021;

    public const int SeriesD1SonarrId = 960_031;

    /// <summary>A rankable series with no path: listed as not counted, code PathMissing.</summary>
    public const int SeriesNoPathSonarrId = 960_041;

    /// <summary>
    ///     The fingerprint <see cref="SeedLayoutChangedMovieRunAsync" /> stores: a well-formed SHA-256 hex string that no
    ///     layout produces in practice, so it never matches the scenario layout.
    /// </summary>
    public static readonly string ChangedLayoutFingerprint = new('0', 64);

    /// <summary>
    ///     Seeds a newer completed movie run whose stored layout fingerprint differs from the scenario layout, so the
    ///     movie overview withholds every group with <see cref="StorageVolumeMode.LayoutChangedReason" />. The layout is a
    ///     pinned singleton, so the run is written through the run and snapshot stores instead of changing the layout. It
    ///     advances the <see cref="ScenarioClock" /> by a minute first, because movie runs are ordered by start time and a
    ///     run at the same instant would tie. The run copies the latest completed run's snapshots, allocations and volume
    ///     rows. Returns the new run's ID.
    /// </summary>
    public static async Task<Guid> SeedLayoutChangedMovieRunAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var clock = services.GetRequiredService<IClock>() as ScenarioClock ??
                    throw new InvalidOperationException("The E2E host clock is not a ScenarioClock.");

        clock.Advance(TimeSpan.FromMinutes(1));

        await using var scope = services.CreateAsyncScope();
        var runStore = scope.ServiceProvider.GetRequiredService<IRankingRunStore>();
        var snapshotStore = scope.ServiceProvider.GetRequiredService<IRankingSnapshotStore>();

        var latest = await runStore
                         .GetLatestCompletedAsync(cancellationToken)
                         .ConfigureAwait(false) ??
                     throw new InvalidOperationException("No completed movie ranking run to copy.");

        var snapshots = await snapshotStore
            .GetLatestAsync(cancellationToken)
            .ConfigureAwait(false);

        var allocations = await snapshotStore
            .GetAllocationsAsync(latest.RunId, cancellationToken)
            .ConfigureAwait(false);

        var startedUtc = clock.UtcNow;

        var runId = await runStore
            .StartRunAsync(latest.PolicyVersion, startedUtc, ChangedLayoutFingerprint, cancellationToken)
            .ConfigureAwait(false);

        var copies = snapshots
            .Select(snapshot => snapshot with
            {
                RunId = runId,
                CalculatedAtUtc = startedUtc,
            })
            .ToList();

        await snapshotStore
            .SaveAsync(runId, copies, allocations, cancellationToken)
            .ConfigureAwait(false);

        await runStore
            .CompleteVolumeRunAsync(runId, startedUtc, [], latest.VolumeMeasurements, cancellationToken)
            .ConfigureAwait(false);

        return runId;
    }

    /// <summary>
    ///     Seeds a newer completed TV run whose stored layout fingerprint differs from the scenario layout, so the TV
    ///     overview withholds every group with <see cref="StorageVolumeMode.LayoutChangedReason" />. Like
    ///     <see cref="SeedLayoutChangedMovieRunAsync" />, it advances the <see cref="ScenarioClock" /> by a minute and
    ///     copies the latest completed TV run's series snapshots, allocations and volume rows through
    ///     <see cref="ITvRankingStore" />. The scenario ranks no seasons, so none are copied. Returns the new run's ID.
    /// </summary>
    public static async Task<Guid> SeedLayoutChangedTvRunAsync(
        IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        var clock = services.GetRequiredService<IClock>() as ScenarioClock ??
                    throw new InvalidOperationException("The E2E host clock is not a ScenarioClock.");

        clock.Advance(TimeSpan.FromMinutes(1));

        await using var scope = services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ITvRankingStore>();

        var latest = await store
                         .GetLatestCompletedRunAsync(cancellationToken)
                         .ConfigureAwait(false) ??
                     throw new InvalidOperationException("No completed TV ranking run to copy.");

        var snapshots = await store
            .GetSnapshotsAsync(latest.RunId, cancellationToken)
            .ConfigureAwait(false);

        var allocations = await store
            .GetAllocationsAsync(latest.RunId, cancellationToken)
            .ConfigureAwait(false);

        var startedUtc = clock.UtcNow;

        var run = new RankingRunRecord
        {
            RunId = Guid.NewGuid(),
            StartedUtc = startedUtc,
            PolicyVersion = latest.PolicyVersion,
            Status = RankingRunStatus.Running,
            StorageLayoutFingerprint = ChangedLayoutFingerprint,
            Failures = [],
        };

        await store
            .StartRunAsync(run, cancellationToken)
            .ConfigureAwait(false);

        await store
            .CompleteRunAsync(run with
                {
                    Status = RankingRunStatus.Completed,
                    CompletedUtc = startedUtc,
                    VolumeMeasurements = latest.VolumeMeasurements,
                },
                snapshots,
                allocations,
                [],
                cancellationToken)
            .ConfigureAwait(false);

        return run.RunId;
    }

    internal static ScenarioDefinition Create(DateTimeOffset utcNow)
    {
        var longAgo = utcNow.AddYears(-2);

        var movies = new[]
        {
            Movie(MovieA1TmdbId, "Sample Film A1", 9_000_000_000, "/remote/movies/a/sample-film-a1", longAgo, 48m),
            Movie(MovieA2TmdbId, "Sample Film A2", 8_000_000_000, "/remote/movies/a/sample-film-a2", longAgo, 58m),
            Movie(MovieA3TmdbId, "Sample Film A3", 7_000_000_000, "/remote/movies/a/sample-film-a3", longAgo, 68m),
            Movie(MovieAProtectedTmdbId,
                "Sample Film A4",
                6_000_000_000,
                "/remote/movies/a/sample-film-a4",
                utcNow.AddDays(-3),
                60m),
            Movie(MovieB1TmdbId, "Sample Film B1", 8_500_000_000, "/remote/movies/b/sample-film-b1", longAgo, 50m),
            Movie(MovieC1TmdbId, "Sample Film C1", 9_500_000_000, "/remote/movies/c/sample-film-c1", longAgo, 52m),
            Movie(MovieC2TmdbId, "Sample Film C2", 6_500_000_000, "/remote/movies/c/sample-film-c2", longAgo, 64m),
            Movie(MovieD1TmdbId, "Sample Film D1", 7_500_000_000, "/remote/movies/d/sample-film-d1", longAgo, 56m),
            Movie(MovieUnmappedTmdbId,
                "Sample Film Elsewhere",
                5_500_000_000,
                "/elsewhere/movies/sample-film-elsewhere",
                longAgo,
                54m),
        };

        // Distinct watch activity, so ranks within a group are stable.
        var (history, metadataByRatingKey) = ScenarioCatalog.BuildWatchFixtures((movies[0], 951_001, 0, 0, null),
            (movies[1], 951_002, 1, 1, utcNow.AddDays(-200)),
            (movies[2], 951_003, 3, 2, utcNow.AddDays(-60)),
            (movies[3], 951_004, 0, 0, null),
            (movies[4], 951_011, 1, 1, utcNow.AddDays(-150)),
            (movies[5], 951_021, 0, 0, null),
            (movies[6], 951_022, 2, 1, utcNow.AddDays(-90)),
            (movies[7], 951_031, 1, 1, utcNow.AddDays(-120)),
            (movies[8], 951_041, 1, 1, utcNow.AddDays(-100)));

        var (credits, details) = ScenarioCatalog.BuildTmdbFixtures(movies);
        var tautulli = new FakeTautulliClient(SyntheticServices.HealthyTautulliInfo(), history, metadataByRatingKey);
        var tmdb = new FakeTmdbClient(credits, details);
        var sonarr = BuildSonarr(utcNow);
        TvScenarioFixture.ConfigureMetadata(tmdb, sonarr.Series);

        return new()
        {
            Scenario = E2EScenario.MultiVolume,
            UtcNow = utcNow,
            RadarrClient = new FakeRadarrClient(movies, SyntheticServices.HealthyRadarrStatus(utcNow)),
            SonarrClient = sonarr,
            PlexClient = new FakePlexClient(SyntheticServices.HealthyPlexIdentity()),
            TautulliClient = tautulli,
            TmdbClient = tmdb,
            // Volume mode registers neither single-path provider; these are required by the definition only.
            StorageMeasurementProvider = new FakeStorageMeasurementProvider(null),
            StorageLayout = CreateLayout(),
            StorageVolumeMeasurements = clock => new FakeStorageVolumeMeasurementService(clock, CreateVolumes()),
            SeedAsync = async (services, cancellationToken) =>
            {
                await ScenarioSeeder
                    .SeedScoringPolicyAsync(services,
                        TimeSpan.FromDays(14),
                        TimeSpan.FromDays(14),
                        TimeSpan.FromDays(14),
                        MovieBufferBytes,
                        cancellationToken)
                    .ConfigureAwait(false);

                await ScenarioSeeder
                    .RunRankingWorkflowAsync(services, cancellationToken)
                    .ConfigureAwait(false);

                await using var scope = services.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<ITvRankingSettingsService>();

                var policy = await settings
                    .GetPolicyAsync(cancellationToken)
                    .ConfigureAwait(false);

                await settings
                    .SavePolicyAsync(policy with
                        {
                            FreeSpaceBufferBytes = TvBufferBytes,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                await scope
                    .ServiceProvider
                    .GetRequiredService<ITvRankingWorkflow>()
                    .RunAsync(cancellationToken)
                    .ConfigureAwait(false);
            },
        };
    }

    /// <summary>
    ///     The validated layout, built from options as the host builds it from configuration. Volume paths are never
    ///     measured, because the measurement service is a fake, but they must be fully qualified on the host.
    /// </summary>
    private static StorageLayout CreateLayout() =>
        StorageLayoutFactory.Create(new()
        {
            Volumes =
            [
                new(DiskA, HostPath(DiskA)),
                new(DiskB, HostPath(DiskB)),
                new(DiskC, HostPath(DiskC)),
                new(DiskD, HostPath(DiskD)),
            ],
            PathMappings =
            [
                new(0, "Radarr", "/remote/movies/a", DiskA),
                new(1, "Radarr", "/remote/movies/b", DiskB),
                new(2, "Radarr", "/remote/movies/c", DiskC),
                new(3, "Radarr", "/remote/movies/d", DiskD),
                new(4, "Sonarr", "/remote/tv/a", DiskA),
                new(5, "Sonarr", "/remote/tv/c", DiskC),
                new(6, "Sonarr", "/remote/tv/d", DiskD),
            ],
        });

    private static string HostPath(string leaf) =>
        OperatingSystem.IsWindows()
            ? $@"C:\cleanarr-e2e\volumes\{leaf}"
            : $"/cleanarr-e2e/volumes/{leaf}";

    private static List<FakeStorageVolume> CreateVolumes() =>
    [
        new()
        {
            Name = DiskA,
            Status = StorageVolumeStatus.Available,
            FreeBytes = DiskAFreeBytes,
            TotalBytes = DiskATotalBytes,
            Identity = "synthetic-volume-a",
        },
        new()
        {
            Name = DiskB,
            Status = StorageVolumeStatus.Failed,
            FailureCategory = StorageVolumeFailureCategory.MeasurementFailed,
        },
        new()
        {
            Name = DiskC,
            Status = StorageVolumeStatus.Available,
            FreeBytes = DiskCAndDFreeBytes,
            TotalBytes = DiskCAndDTotalBytes,
            Identity = "synthetic-volume-cd",
        },
        new()
        {
            Name = DiskD,
            Status = StorageVolumeStatus.Available,
            FreeBytes = DiskCAndDFreeBytes,
            TotalBytes = DiskCAndDTotalBytes,
            Identity = "synthetic-volume-cd",
        },
    ];

    private static RadarrMovie Movie(
        int tmdbId,
        string title,
        long sizeBytes,
        string folderPath,
        DateTimeOffset added,
        decimal criticScore) =>
        MovieBuilder.Create(tmdbId,
            title,
            2016,
            true,
            sizeBytes,
            // Released a year before it was added, so only the added date can put it in a grace period.
            added.AddYears(-1),
            added,
            criticScore,
            audienceScore: criticScore / 10m,
            folderPath: folderPath);

    private static FakeSonarrClient BuildSonarr(DateTimeOffset now)
    {
        (int Id, string Title, string? Path)[] shows =
        [
            (SeriesA1SonarrId, "Sample Series A1", "/remote/tv/a/sample-series-a1"),
            (SeriesA2SonarrId, "Sample Series A2", "/remote/tv/a/sample-series-a2"),
            (SeriesC1SonarrId, "Sample Series C1", "/remote/tv/c/sample-series-c1"),
            (SeriesD1SonarrId, "Sample Series D1", "/remote/tv/d/sample-series-d1"),
            (SeriesNoPathSonarrId, "Sample Series No Path", null),
        ];

        List<SonarrSeries> series = [];
        var episodes = new Dictionary<int, IReadOnlyList<SonarrEpisode>>();
        var files = new Dictionary<int, IReadOnlyList<SonarrEpisodeFile>>();
        var aired = now.AddYears(-2);
        var added = now.AddYears(-1);

        foreach (var (index, (id, title, path)) in shows.Index())
        {
            var firstFile = id * 10;

            // Sizes differ per series, so scores and ranks within a group are stable.
            var scale = 1 + index;

            episodes[id] =
            [
                SeriesFixture.Episode(id, 1, 1, firstFile, aired),
                SeriesFixture.Episode(id, 1, 2, firstFile + 1, aired),
            ];

            files[id] =
            [
                SeriesFixture.EpisodeFile(firstFile,
                    id,
                    2_000_000_000L * scale,
                    1,
                    added,
                    path is null
                        ? null
                        : $"{path}/season-1/{firstFile}.mkv"),
                SeriesFixture.EpisodeFile(firstFile + 1,
                    id,
                    1_500_000_000L * scale,
                    1,
                    added,
                    path is null
                        ? null
                        : $"{path}/season-1/{firstFile + 1}.mkv"),
            ];

            series.Add(SeriesFixture.Create(id, title, now, "ended", episodes[id], files[id], path));
        }

        return new(SyntheticServices.HealthySonarrStatus(now))
        {
            Series = series,
            Episodes = episodes,
            EpisodeFiles = files,
        };
    }
}
