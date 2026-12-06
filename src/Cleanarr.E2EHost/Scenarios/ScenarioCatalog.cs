using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;

namespace Cleanarr.E2EHost.Scenarios;

/// <summary>
///     Builds the fully-populated <see cref="ScenarioDefinition" /> for each <see cref="E2EScenario" />.
///     Every scenario is pinned to a fixed UTC instant, uses only deterministic in-memory fake clients
///     (<see cref="Cleanarr.E2EHost.Fakes" />), and seeds through application/persistence interfaces via
///     <see cref="ScenarioSeeder" /> - never through direct SQL. No real library titles, credentials, or
///     user data are used anywhere in this catalog.
/// </summary>
internal static class ScenarioCatalog
{
    /// <summary>The fixed instant every scenario is pinned to, so runs are byte-for-byte reproducible.</summary>
    public static readonly DateTimeOffset FixedUtcNow = new(2024, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<int, TautulliMovieMetadata> EmptyMetadata =
        new Dictionary<int, TautulliMovieMetadata>();

    private static readonly IReadOnlyDictionary<int, TmdbMovieCredits> EmptyCredits =
        new Dictionary<int, TmdbMovieCredits>();

    private static readonly IReadOnlyDictionary<int, TmdbMovieDetails> EmptyDetails =
        new Dictionary<int, TmdbMovieDetails>();

    public static ScenarioDefinition Create(E2EScenario scenario) =>
        TvScenarioFixture.Configure(scenario switch
        {
            E2EScenario.Populated => CreatePopulated(),
            E2EScenario.Empty => CreateEmpty(),
            E2EScenario.ProtectedIncomplete => CreateProtectedIncomplete(),
            E2EScenario.IntegrationErrors => CreateIntegrationErrors(),
            E2EScenario.Loading => CreateLoading(),
            E2EScenario.Automation => CreateAutomation(),
            E2EScenario.MultiVolume => MultiVolumeScenario.Create(FixedUtcNow),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown E2E scenario."),
        });

    private static ScenarioDefinition CreatePopulated()
    {
        var utcNow = FixedUtcNow;
        var longAgo = utcNow.AddYears(-2);

        var movies = new[]
        {
            MovieBuilder.Create( // Healthy baseline: released long ago, watched moderately, scored and rankable.
                100_001,
                "Harbor Signal",
                2021,
                true,
                7_200_000_000,
                longAgo,
                longAgo,
                68m,
                audienceScore: 6.8m),
            MovieBuilder.Create( // Never watched: highest cleanup priority once ranked.
                100_002,
                "Silent Foundry",
                2020,
                true,
                9_800_000_000,
                longAgo,
                longAgo,
                54m,
                audienceScore: 5.5m),
            MovieBuilder.Create( // Manually protected via a configured protection rule (seeded below).
                100_003,
                "Nocturne Atlas",
                2019,
                true,
                8_100_000_000,
                longAgo,
                longAgo,
                71m,
                audienceScore: 7.2m),
            MovieBuilder.Create( // Protected: recently added, still inside the recently-added grace period.
                100_004,
                "Harbor Lights",
                2024,
                true,
                6_400_000_000,
                longAgo,
                utcNow.AddDays(-4),
                60m,
                audienceScore: 6.1m),
            MovieBuilder.Create( // Protected: recently released, still inside the post-release grace period.
                100_005,
                "Glass Meridian",
                2024,
                true,
                5_600_000_000,
                utcNow.AddDays(-4),
                longAgo,
                58m,
                audienceScore: 5.9m),
            MovieBuilder.Create( // Ineligible: monitored but no file has been imported yet.
                100_006,
                "Paper Orbit",
                2023,
                false,
                0,
                longAgo,
                longAgo,
                63m,
                audienceScore: 6.3m),
            MovieBuilder.Create( // Ineligible: not released yet (future digital release date).
                100_007,
                "Quiet Horizon",
                2025,
                false,
                0,
                utcNow.AddDays(45),
                utcNow.AddDays(-1)),
        };

        var (history, metadataByRatingKey) = BuildWatchFixtures((movies[0], 500_001, 5, 3, utcNow.AddDays(-30)),
            (movies[1], 500_002, 0, 0, null),
            (movies[2], 500_003, 8, 4, utcNow.AddDays(-10)),
            (movies[3], 500_004, 1, 1, utcNow.AddDays(-2)),
            (movies[4], 500_005, 2, 2, utcNow.AddDays(-3)));

        var (credits, details) = BuildTmdbFixtures(movies);

        return new()
        {
            Scenario = E2EScenario.Populated,
            UtcNow = utcNow,
            RadarrClient = new FakeRadarrClient(movies,
                SyntheticServices.HealthyRadarrStatus(utcNow),
                importListMovies:
                [
                    new()
                    {
                        TmdbId = 100_001,
                        Lists = [1],
                    },
                ])
            {
                // Radarr has a recycle bin here, so the movie ranking page and /storage warn about it.
                MediaManagementSettings = new(true),
            },
            SonarrClient = new FakeSonarrClient(SyntheticServices.HealthySonarrStatus(utcNow)),
            PlexClient = new FakePlexClient(SyntheticServices.HealthyPlexIdentity()),
            TautulliClient =
                new FakeTautulliClient(SyntheticServices.HealthyTautulliInfo(), history, metadataByRatingKey),
            TmdbClient = new FakeTmdbClient(credits, details),
            SeerrClient = new FakeSeerrClient(utcNow,
                SyntheticServices.HealthySeerrStatus(),
                requests: SeerrFixture.Populated(utcNow)),
            StorageMeasurementProvider = new FakeStorageMeasurementProvider(new()
            {
                FreeBytes = 100_000_000_000,
                TotalBytes = 4_000_000_000_000,
                AsOfUtc = utcNow,
            }),
            SeedAsync = async (services, cancellationToken) =>
            {
                // A buffer larger than the free space above forces the recommendation selector to
                // actually pick candidates, instead of trivially reporting the buffer already met.
                await ScenarioSeeder
                    .SeedScoringPolicyAsync(services,
                        TimeSpan.FromDays(14),
                        TimeSpan.FromDays(14),
                        TimeSpan.FromDays(14),
                        300_000_000_000,
                        cancellationToken)
                    .ConfigureAwait(false);

                await ScenarioSeeder
                    .AddProtectionRuleAsync(services,
                        ProtectionReason.Manual,
                        "100003",
                        "Manually protected synthetic title",
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);

                await ScenarioSeeder
                    .RunRankingWorkflowAsync(services, cancellationToken)
                    .ConfigureAwait(false);
            },
        };
    }

    private static ScenarioDefinition CreateEmpty()
    {
        var utcNow = FixedUtcNow;

        return new()
        {
            Scenario = E2EScenario.Empty,
            UtcNow = utcNow,
            RadarrClient = new FakeRadarrClient([], SyntheticServices.HealthyRadarrStatus(utcNow)),
            SonarrClient = new FakeSonarrClient(SyntheticServices.HealthySonarrStatus(utcNow)),
            PlexClient = new FakePlexClient(SyntheticServices.HealthyPlexIdentity()),
            TautulliClient = new FakeTautulliClient(SyntheticServices.HealthyTautulliInfo(), [], EmptyMetadata),
            TmdbClient = new FakeTmdbClient(EmptyCredits, EmptyDetails),
            StorageMeasurementProvider = new FakeStorageMeasurementProvider(new()
            {
                FreeBytes = 2_000_000_000_000,
                TotalBytes = 4_000_000_000_000,
                AsOfUtc = utcNow,
            }),
            SeedAsync = (services, cancellationToken) =>
                ScenarioSeeder.RunRankingWorkflowAsync(services, cancellationToken),
        };
    }

    private static ScenarioDefinition CreateProtectedIncomplete()
    {
        var utcNow = FixedUtcNow;
        var longAgo = utcNow.AddYears(-2);

        // Radarr-side movies mirroring the seven candidates ScenarioSeeder.SeedProtectedIncompleteAsync
        // builds directly against the domain evaluators, so the fake Radarr holds the same synthetic titles
        // the ranking page's protected/incomplete rows refer to.
        var movies = new[]
        {
            MovieBuilder.Create(300_001, "Cinder Vale", 2018, true, 6_500_000_000, longAgo, longAgo),
            MovieBuilder.Create(300_002, "Amber Relay", 2024, true, 6_500_000_000, utcNow.AddDays(-2), longAgo),
            MovieBuilder.Create(300_003, "Driftwood Chorus", 2017, false, 0, longAgo, longAgo),
            MovieBuilder.Create(300_004, "Lantern Ferry", 2016, true, 6_500_000_000, longAgo, longAgo),
            MovieBuilder.Create(300_005, "Marrow Static", 2019, true, 6_500_000_000, longAgo, longAgo),
            MovieBuilder.Create(300_006, "Copper Refrain", 2015, true, 6_500_000_000, longAgo, longAgo),
            MovieBuilder.Create(300_007, "Ivory Static", 2014, true, 6_500_000_000, longAgo, longAgo),
        };

        var (credits, details) = BuildTmdbFixtures(movies);

        return new()
        {
            Scenario = E2EScenario.ProtectedIncomplete,
            UtcNow = utcNow,
            RadarrClient = new FakeRadarrClient(movies, SyntheticServices.HealthyRadarrStatus(utcNow)),
            SonarrClient = new FakeSonarrClient(SyntheticServices.HealthySonarrStatus(utcNow)),
            PlexClient = new FakePlexClient(SyntheticServices.HealthyPlexIdentity()),
            TautulliClient = new FakeTautulliClient(SyntheticServices.HealthyTautulliInfo(), [], EmptyMetadata),
            TmdbClient = new FakeTmdbClient(credits, details),
            StorageMeasurementProvider = new FakeStorageMeasurementProvider(new()
            {
                FreeBytes = 500_000_000_000,
                TotalBytes = 4_000_000_000_000,
                AsOfUtc = utcNow,
            }),
            // The ranking snapshots for this scenario are built directly against the eligibility/
            // protection/scoring evaluators (see ScenarioSeeder.SeedProtectedIncompleteAsync's doc
            // comment for why), not produced by running the real ranking workflow.
            SeedAsync = ScenarioSeeder.SeedProtectedIncompleteAsync,
        };
    }

    private static ScenarioDefinition CreateIntegrationErrors()
    {
        var utcNow = FixedUtcNow;
        var longAgo = utcNow.AddYears(-2);

        var movies = new[]
        {
            MovieBuilder.Create(500_001, "Threadbare Compass", 2020, true, 6_000_000_000, longAgo, longAgo),
            MovieBuilder.Create(500_002, "Salt Line Echo", 2019, true, 6_000_000_000, longAgo, longAgo),
            MovieBuilder.Create(500_003, "Vellum District", 2021, true, 6_000_000_000, longAgo, longAgo),
        };

        return new()
        {
            Scenario = E2EScenario.IntegrationErrors,
            UtcNow = utcNow,
            // Radarr's inventory call succeeds (the ranking workflow needs it to proceed at all) but its
            // status probe fails independently, matching the "each integration fails independently" rule.
            RadarrClient = new FakeRadarrClient(movies,
                SyntheticServices.HealthyRadarrStatus(utcNow),
                new HttpRequestException("Synthetic E2E failure: Radarr status probe unreachable."))
            {
                MediaManagementException =
                    new HttpRequestException("Synthetic E2E failure: Radarr media-management settings unavailable."),
            },
            SonarrClient = new FakeSonarrClient(SyntheticServices.HealthySonarrStatus(utcNow),
                new HttpRequestException("Synthetic E2E failure: Sonarr status probe unreachable.")),
            PlexClient = new FakePlexClient(SyntheticServices.HealthyPlexIdentity(),
                new HttpRequestException("Synthetic E2E failure: Plex identity probe unreachable.")),
            TautulliClient = new FakeTautulliClient(SyntheticServices.HealthyTautulliInfo(),
                [],
                EmptyMetadata,
                new HttpRequestException("Synthetic E2E failure: Tautulli status probe unreachable."),
                new HttpRequestException("Synthetic E2E failure: Tautulli history request failed.")),
            TmdbClient = new FakeTmdbClient(EmptyCredits,
                EmptyDetails,
                new HttpRequestException("Synthetic E2E failure: TMDb credits request failed."),
                new HttpRequestException("Synthetic E2E failure: TMDb details request failed.")),
            SeerrClient = new FakeSeerrClient(utcNow,
                SyntheticServices.HealthySeerrStatus(),
                new HttpRequestException("Synthetic E2E failure: Seerr status probe unreachable."),
                new HttpRequestException("Synthetic E2E failure: Seerr request history unavailable.")),
            StorageMeasurementProvider = new FakeStorageMeasurementProvider(null,
                new IOException("Synthetic E2E failure: storage volume is not ready.")),
            // Runs the real workflow: Radarr inventory still loads, but Tautulli/TMDb and storage
            // measurement failures are recorded as independent per-source failures on the completed run
            // rather than aborting it, every movie ends up protected for missing watch data since Tautulli
            // is unavailable, and storage recommendations are withheld.
            SeedAsync = (services, cancellationToken) =>
                ScenarioSeeder.RunRankingWorkflowAsync(services, cancellationToken),
        };
    }

    private static ScenarioDefinition CreateLoading()
    {
        var utcNow = FixedUtcNow;
        var longAgo = utcNow.AddYears(-2);
        var delay = TimeSpan.FromSeconds(4);

        var movies = new[]
        {
            MovieBuilder.Create(700_001, "Tidewater Ledger", 2022, true, 6_000_000_000, longAgo, longAgo),
            MovieBuilder.Create(700_002, "Ferrous Bloom", 2021, true, 6_000_000_000, longAgo, longAgo),
            MovieBuilder.Create(700_003, "Ashgrove Transit", 2020, true, 6_000_000_000, longAgo, longAgo),
        };

        var (history, metadataByRatingKey) = BuildWatchFixtures((movies[0], 900_001, 3, 2, utcNow.AddDays(-15)),
            (movies[1], 900_002, 1, 1, utcNow.AddDays(-60)),
            (movies[2], 900_003, 0, 0, null));

        var (credits, details) = BuildTmdbFixtures(movies);

        return new()
        {
            Scenario = E2EScenario.Loading,
            UtcNow = utcNow,
            RadarrClient = new FakeRadarrClient(movies, SyntheticServices.HealthyRadarrStatus(utcNow), delay: delay),
            SonarrClient = new FakeSonarrClient(SyntheticServices.HealthySonarrStatus(utcNow), delay: delay),
            PlexClient = new FakePlexClient(SyntheticServices.HealthyPlexIdentity(), delay: delay),
            TautulliClient = new FakeTautulliClient(SyntheticServices.HealthyTautulliInfo(),
                history,
                metadataByRatingKey,
                delay: delay),
            TmdbClient = new FakeTmdbClient(credits, details, delay: delay),
            SeerrClient = new FakeSeerrClient(utcNow, SyntheticServices.HealthySeerrStatus(), delay: delay),
            StorageMeasurementProvider = new FakeStorageMeasurementProvider(new()
            {
                FreeBytes = 800_000_000_000,
                TotalBytes = 4_000_000_000_000,
                AsOfUtc = utcNow,
            }),
            // Deliberately does not run the ranking workflow: the host starts with no prior run so
            // every page/manual "run now" observably passes through its in-progress/loading state
            // against the artificially delayed fakes above.
            SeedAsync = (_, _) => Task.CompletedTask,
        };
    }

    /// <summary>The movie the Automation scenario changes after its ranking, so its dry-run refuses it.</summary>
    public const int AutomationRefusedTmdbId = 800_002;

    private const long Gibibyte = 1024L * 1024 * 1024;

    /// <summary>The Automation scenario's movie ranking free-space buffer: a whole number of GiB, so GB fields round-trip.</summary>
    public const long AutomationBufferBytes = 300 * Gibibyte;

    /// <summary>The Automation scenario's movie automation target: below the buffer and far above the free space.</summary>
    public const long AutomationTargetBytes = 250 * Gibibyte;

    private static ScenarioDefinition CreateAutomation()
    {
        var utcNow = FixedUtcNow;
        var longAgo = utcNow.AddYears(-2);

        var movies = new[]
        {
            MovieBuilder.Create(800_001, "Basalt Archive", 2018, true, 9_000_000_000, longAgo, longAgo, 52m,
                audienceScore: 5.2m),
            CreateAutomationRefusedMovie(longAgo, longAgo),
            MovieBuilder.Create(800_003, "Lumen Quarry", 2016, true, 7_000_000_000, longAgo, longAgo, 61m,
                audienceScore: 6.0m),
            MovieBuilder.Create(800_004, "Saffron Tide", 2015, true, 6_000_000_000, longAgo, longAgo, 66m,
                audienceScore: 6.6m),
        };

        var (history, metadataByRatingKey) = BuildWatchFixtures((movies[0], 810_001, 0, 0, null),
            (movies[1], 810_002, 1, 1, utcNow.AddDays(-200)),
            (movies[2], 810_003, 2, 1, utcNow.AddDays(-120)),
            (movies[3], 810_004, 4, 2, utcNow.AddDays(-60)));

        var (credits, details) = BuildTmdbFixtures(movies);

        var radarr = new FakeRadarrClient(movies, SyntheticServices.HealthyRadarrStatus(utcNow));

        return new()
        {
            Scenario = E2EScenario.Automation,
            UtcNow = utcNow,
            RadarrClient = radarr,
            SonarrClient = new FakeSonarrClient(SyntheticServices.HealthySonarrStatus(utcNow)),
            PlexClient = new FakePlexClient(SyntheticServices.HealthyPlexIdentity()),
            TautulliClient =
                new FakeTautulliClient(SyntheticServices.HealthyTautulliInfo(), history, metadataByRatingKey),
            TmdbClient = new FakeTmdbClient(credits, details),
            // Configured with no requests, so a test of automated execution can add requests and clear a deleted movie's
            // Seerr record (design 09). Both request rules stay off, so it changes no ranked or recommended row.
            SeerrClient = new FakeSeerrClient(utcNow, SyntheticServices.HealthySeerrStatus()),
            // Fresh at the frozen scenario instant and well below the buffer, so the preview recommends every
            // rankable movie and agrees with the dry-run's own reading of the same provider. Free space rises by the size
            // of each movie the fake Radarr deletes, at once, so an execute run sees its space reclaimed without waiting.
            StorageMeasurementProvider = new FakeStorageMeasurementProvider(new()
                {
                    FreeBytes = 100_000_000_000,
                    TotalBytes = 4_000_000_000_000,
                    AsOfUtc = utcNow,
                },
                reclaimedBytes: () => radarr.DeletedBytes),
            SeedAsync = async (services, cancellationToken) =>
            {
                await ScenarioSeeder
                    .SeedScoringPolicyAsync(services,
                        TimeSpan.FromDays(14),
                        TimeSpan.FromDays(14),
                        TimeSpan.FromDays(14),
                        AutomationBufferBytes,
                        cancellationToken)
                    .ConfigureAwait(false);

                await ScenarioSeeder
                    .RunRankingWorkflowAsync(services, cancellationToken)
                    .ConfigureAwait(false);

                // After the ranking, Radarr reports one recommended movie as added two days ago. The preview still
                // recommends it from the snapshots, and the dry-run's live revalidation refuses it for the
                // recently-added grace period.
                radarr.ReplaceMovie(CreateAutomationRefusedMovie(longAgo, utcNow.AddDays(-2)));

                // Saved through the settings service, so it is approved against the current ranking policy.
                await using var scope = services.CreateAsyncScope();

                await scope
                    .ServiceProvider
                    .GetRequiredService<IAutomationSettingsService>()
                    .SaveAsync(AutomationLibrary.Movies,
                        new()
                        {
                            Mode = AutomationMode.DryRun,
                            Limits = new()
                            {
                                MaxItemsPerRun = 5,
                                MaxBytesPerRun = 100 * Gibibyte,
                                MinimumGapBetweenRuns = TimeSpan.FromHours(24),
                            },
                            TargetFreeBytes = AutomationTargetBytes,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
            },
        };
    }

    private static RadarrMovie CreateAutomationRefusedMovie(DateTimeOffset released, DateTimeOffset added) =>
        MovieBuilder.Create(AutomationRefusedTmdbId, "Copperline Drift", 2017, true, 8_000_000_000, released, added,
            55m, audienceScore: 5.6m);

    internal static (List<TautulliHistoryRecord> History, Dictionary<int, TautulliMovieMetadata> MetadataByRatingKey)
        BuildWatchFixtures(
            params (RadarrMovie Movie, int RatingKey, int Plays, int Viewers, DateTimeOffset? LastWatchedUtc)[] entries)
    {
        var history = new List<TautulliHistoryRecord>();
        var metadataByRatingKey = new Dictionary<int, TautulliMovieMetadata>();

        foreach (var entry in entries)
        {
            history.AddRange(TautulliFixture.BuildHistory(entry.Movie,
                entry.RatingKey,
                entry.Plays,
                entry.Viewers,
                entry.LastWatchedUtc));

            metadataByRatingKey[entry.RatingKey] = TautulliFixture.BuildMetadata(entry.Movie, entry.RatingKey);
        }

        return (history, metadataByRatingKey);
    }

    internal static (Dictionary<int, TmdbMovieCredits> Credits, Dictionary<int, TmdbMovieDetails> Details)
        BuildTmdbFixtures(IReadOnlyList<RadarrMovie> movies)
    {
        var credits = new Dictionary<int, TmdbMovieCredits>();
        var details = new Dictionary<int, TmdbMovieDetails>();

        foreach (var movie in movies)
        {
            credits[movie.TmdbId] = TmdbFixture.BuildCredits(movie);
            details[movie.TmdbId] = TmdbFixture.BuildDetails(movie);
        }

        return (credits, details);
    }
}
