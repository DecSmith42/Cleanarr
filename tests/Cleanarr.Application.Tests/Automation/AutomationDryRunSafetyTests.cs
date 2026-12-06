using Cleanarr.Seerr;
using System.Reflection;
using Cleanarr.Application.Automation;
using Cleanarr.Application.Deletion;
using Cleanarr.Application.Protection;
using Cleanarr.Application.Radarr;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Television;
using Cleanarr.Application.Tests.Deletion;
using Cleanarr.Application.Tests.Requests;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Application.Tmdb;
using Cleanarr.Domain.Automation;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Time;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Automation;

/// <summary>
///     Design 08 section 5 invariant 1 and PR 3's acceptance: a dry-run through the real library sources and the real
///     shared revalidators sends no DELETE, writes no deletion audit row and never takes a deletion target lock.
/// </summary>
public sealed class AutomationDryRunSafetyTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AutomationMode.DryRun, AutomationRunTrigger.ManualDryRun)]
    [InlineData(AutomationMode.DryRun, AutomationRunTrigger.Scheduled)]
    [InlineData(AutomationMode.Execute, AutomationRunTrigger.ManualDryRun)]
    public async Task MovieDryRun_PassingRevalidation_SendsNoDeleteAndWritesNoAudit(
        AutomationMode mode,
        AutomationRunTrigger trigger)
    {
        var harness = new MovieHarness();

        harness.Policies.Current = harness.Policies.Current with
        {
            Mode = mode,
        };

        var outcome = await harness.RunAsync(trigger);

        Assert.Equal(AutomationStopReason.TargetProjected, outcome.StopReason);
        var item = Assert.Single(harness.Runs.Items(outcome.RunId!.Value));
        Assert.Equal(AutomationItemOutcome.WouldDelete, item.Outcome);
        Assert.Equal("Synthetic movie (ranked)", item.Title);
        Assert.Equal(AutomationMode.DryRun, harness.Runs.SingleRun().Mode);

        // The revalidator really read Radarr, and nothing was sent or audited.
        Assert.True(harness.Radarr.GetMoviesCalls > 0);
        Assert.Equal(0, harness.Radarr.DeleteCalls);
        Assert.Empty(harness.Audits.Entries);
    }

    [Fact]
    public async Task MovieDryRun_RevalidationVeto_IsWouldRefuseWithTheRevalidatorReasons()
    {
        var harness = new MovieHarness();

        harness.Rules.Add(new()
        {
            Id = Guid.NewGuid(),
            Reason = ProtectionReason.AllowlistedMovie,
            ExternalId = "603",
            DisplayLabel = "Synthetic protection",
            IsActive = true,
            CreatedUtc = Now,
            UpdatedUtc = Now,
        });

        var outcome = await harness.RunAsync();

        var item = Assert.Single(harness.Runs.Items(outcome.RunId!.Value));
        Assert.Equal(AutomationItemOutcome.WouldRefuse, item.Outcome);
        Assert.NotEmpty(item.Reasons);
        Assert.Equal(0, harness.Radarr.DeleteCalls);
        Assert.Empty(harness.Audits.Entries);
    }

    [Fact]
    public async Task MovieExecute_PassingRevalidation_SendsOneDeleteThroughTheManagementService()
    {
        var harness = new MovieHarness();

        harness.Policies.Current = harness.Policies.Current with
        {
            Mode = AutomationMode.Execute,
        };

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled, execute: true);

        // The fixed measurement never shows the space, so the run latches after its one deletion.
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, outcome.StopReason);
        Assert.Equal(1, harness.Radarr.DeleteCalls);

        var entry = Assert.Single(harness.Audits.Entries);
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(DeletionTrigger.Automated, entry.Trigger);
        Assert.Equal(outcome.RunId, entry.AutomationRunId);
        Assert.Equal(harness.Policies.Current.Version, entry.AutomationPolicyVersion);
        Assert.NotNull(entry.Ranking);
        Assert.NotNull(entry.RevalidationPolicyVersion);
        Assert.Equal("Synthetic movie (ranked)", entry.Title);
    }

    /// <summary>
    ///     The same veto through the manual path, an execute run and a dry-run gives the same refusal reasons, because
    ///     every path runs the one shared revalidator.
    /// </summary>
    [Fact]
    public async Task OneVeto_GivesTheSameReasonsOnTheManualAutomatedAndDryRunPaths()
    {
        var harness = new MovieHarness();

        harness.Rules.Add(new()
        {
            Id = Guid.NewGuid(),
            Reason = ProtectionReason.AllowlistedMovie,
            ExternalId = "603",
            DisplayLabel = "Synthetic protection",
            IsActive = true,
            CreatedUtc = Now,
            UpdatedUtc = Now,
        });

        var manual = await Assert.ThrowsAsync<DeletionRefusedException>(() => harness
            .CreateManagementService()
            .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));

        var dryRun = await harness.RunAsync();
        var dryRunReasons = Assert.Single(harness.Runs.Items(dryRun.RunId!.Value)).Reasons;

        harness.Policies.Current = harness.Policies.Current with
        {
            Mode = AutomationMode.Execute,
        };

        var execute = await harness.RunAsync(AutomationRunTrigger.Scheduled, execute: true);
        var automated = harness.Audits.Entries.Single(entry => entry.AutomationRunId == execute.RunId);

        Assert.NotEmpty(manual.Reasons);
        Assert.Equal(manual.Reasons, dryRunReasons);
        Assert.Equal(manual.Reasons, automated.RefusalReasons);
        Assert.Equal(0, harness.Radarr.DeleteCalls);
    }

    [Fact]
    public async Task MovieDryRun_ChangedIdentity_IsWouldBeIdentityChanged()
    {
        var harness = new MovieHarness();
        harness.Radarr.Movies = [Movie(tmdbId: 999)];

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationItemOutcome.WouldBeIdentityChanged,
            Assert.Single(harness.Runs.Items(outcome.RunId!.Value)).Outcome);

        Assert.Equal(0, harness.Radarr.DeleteCalls);
        Assert.Empty(harness.Audits.Entries);
    }

    [Fact]
    public async Task MovieDryRun_WhileAManualAttemptHoldsTheTargetLock_CompletesWithoutWaiting()
    {
        var harness = new MovieHarness();

        // A manual attempt holds the planned movie's lock for the whole dry-run.
        await using (await harness.Locks.AcquireAsync(DeletionTargetKey.For(DeletionMediaKind.Movie, 42),
                         CancellationToken.None))
        {
            var outcome = await harness
                .RunAsync()
                .WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AutomationItemOutcome.WouldDelete,
                Assert.Single(harness.Runs.Items(outcome.RunId!.Value)).Outcome);

            // The lock really is held: a manual delete of the same movie waits for it and is refused as busy.
            await Assert.ThrowsAsync<DeletionTargetBusyException>(() => harness
                .CreateManagementService()
                .DeleteMovieAsync(42, 603, DeletionTrigger.SingleRow));
        }

        Assert.Equal(0, harness.Radarr.DeleteCalls);
        Assert.Equal(DeletionAuditOutcome.Refused, Assert.Single(harness.Audits.Entries).Outcome);
    }

    [Fact]
    public async Task MovieSource_PreviewFromSnapshotsOfAnotherRun_IsARunMismatch()
    {
        var harness = new MovieHarness();
        harness.Snapshots.Latest = [Snapshot(Guid.NewGuid())];

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationSkipReason.RecommendationsWithheld, outcome.SkipReason);
        Assert.Equal(AutomationText.RankingChangedBeforeStartDetail, harness.Runs.SingleRun().SkipDetail);
        Assert.Equal(0, harness.Recommendations.Calls);
    }

    [Fact]
    public async Task MovieSource_WithheldPreview_PassesTheWorkflowReason()
    {
        var harness = new MovieHarness();
        harness.Recommendations.Outcome = StorageRecommendationOutcome.RankingOutdated("Synthetic outdated ranking.");

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationSkipReason.RecommendationsWithheld, outcome.SkipReason);
        Assert.Equal("Synthetic outdated ranking.", harness.Runs.SingleRun().SkipDetail);
    }

    [Fact]
    public async Task MovieSource_SetWithoutTotalOrAsOf_IsAnInvalidPreviewMeasurement()
    {
        var harness = new MovieHarness();

        harness.Recommendations.Outcome = StorageRecommendationOutcome.Available(harness.Recommendations.Set() with
        {
            StorageTotalBytes = null,
        });

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationSkipReason.MeasurementUnavailable, outcome.SkipReason);
        Assert.Equal(AutomationText.PreviewMeasurementInvalidDetail, harness.Runs.SingleRun().SkipDetail);
    }

    [Theory]
    [InlineData(AutomationRunTrigger.ManualDryRun)]
    [InlineData(AutomationRunTrigger.Scheduled)]
    public async Task TvDryRun_PassingRevalidation_SendsNoDeleteAndWritesNoAudit(AutomationRunTrigger trigger)
    {
        var harness = new TvHarness();

        var outcome = await harness.RunAsync(trigger);

        Assert.Equal(AutomationStopReason.TargetProjected, outcome.StopReason);
        var item = Assert.Single(harness.Runs.Items(outcome.RunId!.Value));
        Assert.Equal(AutomationItemOutcome.WouldDelete, item.Outcome);
        Assert.Equal(DeletionMediaKind.Series, item.MediaKind);
        Assert.Equal(7, item.ManagerId);
        Assert.Equal(101, item.TvdbId);
        Assert.True(harness.Sonarr.GetSeriesCalls > 0);
        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.Empty(harness.Audits.Entries);
    }

    [Fact]
    public async Task TvExecute_PassingRevalidation_SendsOneSeriesDeleteThroughTheManagementService()
    {
        var harness = new TvHarness();

        harness.Policies.Current = harness.Policies.Current with
        {
            Mode = AutomationMode.Execute,
        };

        var outcome = await harness.RunAsync(AutomationRunTrigger.Scheduled, execute: true);

        // The fixed measurement never shows the space, so the run latches after its one deletion.
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, outcome.StopReason);
        Assert.Equal(7, harness.Sonarr.DeletedSeriesId);

        var entry = Assert.Single(harness.Audits.Entries);
        Assert.Equal(DeletionAuditOutcome.Deleted, entry.Outcome);
        Assert.Equal(DeletionMediaKind.Series, entry.MediaKind);
        Assert.Equal(DeletionTrigger.Automated, entry.Trigger);
        Assert.Equal(outcome.RunId, entry.AutomationRunId);
        Assert.Equal(101, entry.TvdbId);
        Assert.NotNull(entry.Ranking);
    }

    [Fact]
    public async Task TvDryRun_ChangedIdentity_IsWouldBeIdentityChangedWithNoDelete()
    {
        var harness = new TvHarness();

        harness.Sonarr.Series =
        [
            new()
            {
                Id = 7,
                Title = "Synthetic",
                Status = "ended",
                TvdbId = 999,
                TmdbId = 201,
                Added = TvTestData.Now.AddYears(-2),
                Tags = [],
            },
        ];

        var outcome = await harness.RunAsync();

        Assert.Equal(AutomationItemOutcome.WouldBeIdentityChanged,
            Assert.Single(harness.Runs.Items(outcome.RunId!.Value)).Outcome);

        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.Empty(harness.Audits.Entries);
    }

    [Fact]
    public async Task TvDryRun_WhileTheSeriesLockIsHeld_CompletesWithoutWaiting()
    {
        var harness = new TvHarness();
        var locks = new DeletionTargetLocks(TimeSpan.FromMilliseconds(200));

        await using (await locks.AcquireAsync(DeletionTargetKey.For(DeletionMediaKind.Series, 7), CancellationToken.None))
        {
            var outcome = await harness
                .RunAsync()
                .WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(AutomationItemOutcome.WouldDelete,
                Assert.Single(harness.Runs.Items(outcome.RunId!.Value)).Outcome);

            // The lock really is held: a manual delete of the same series waits for it and is refused as busy.
            await Assert.ThrowsAsync<DeletionTargetBusyException>(() => harness
                .CreateManagementService(locks)
                .DeleteSeriesAsync(7, 101, 201, DeletionTrigger.SingleRow));
        }

        Assert.Null(harness.Sonarr.DeletedSeriesId);
        Assert.Equal(DeletionAuditOutcome.Refused, Assert.Single(harness.Audits.Entries).Outcome);
    }

    /// <summary>
    ///     The runner reaches a delete only through an <see cref="IAutomationExecutor" />, which only an execute run
    ///     calls. It takes nothing else that deletes, by constructor or by field. The dry-run tests run with executors
    ///     that throw if called, so a dry-run that reached one would fail.
    /// </summary>
    [Fact]
    public void Runner_ReachesADeleteOnlyThroughItsExecutors()
    {
        var parameters = typeof(AutomationRunner)
            .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .ToList();

        Assert.Contains(typeof(IEnumerable<IAutomationExecutor>), parameters);
        AssertDependsOnNothingThatDeletes(typeof(AutomationRunner));
    }

    /// <summary>
    ///     No library source, shared revalidator or UI service takes the deletion auditor, a management service, the
    ///     session gate, the live-attempt set or the target locks, by constructor or by field. The revalidators do hold
    ///     the Radarr or Sonarr client, which they only read; the DELETE-counting tests above cover that.
    /// </summary>
    [Theory]
    [InlineData(typeof(MovieAutomationSource))]
    [InlineData(typeof(TvAutomationSource))]
    [InlineData(typeof(MovieDeletionRevalidator))]
    [InlineData(typeof(SeriesDeletionRevalidator))]
    [InlineData(typeof(AutomationSettingsService))]
    [InlineData(typeof(AutomationQueryService))]
    public void DryRunTypes_DependOnNothingThatDeletes(Type type) =>
        AssertDependsOnNothingThatDeletes(type);

    private static void AssertDependsOnNothingThatDeletes(Type type)
    {
        Type[] forbidden =
        [
            typeof(DeletionAuditor),
            typeof(DeletionTargetLocks),
            typeof(IRadarrMovieManagementService),
            typeof(ISonarrSeriesManagementService),
            typeof(IDeletionSessionGate),
            typeof(ILiveDeletionAttempts),
        ];

        var dependencies = type
            .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Concat(type
                .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Select(field => field.FieldType))
            .ToList();

        Assert.NotEmpty(dependencies);

        foreach (var dependency in dependencies)
            Assert.DoesNotContain(forbidden,
                candidate => candidate.IsAssignableFrom(dependency) || dependency.IsAssignableFrom(candidate));
    }

    private static RadarrMovie Movie(int tmdbId = 603) =>
        new()
        {
            Id = 42,
            TmdbId = tmdbId,
            Title = "Synthetic movie",
            Year = 2001,
            HasFile = true,
            SizeOnDisk = 1_000,
            MovieFile = new()
            {
                Size = 1_000,
                DateAdded = Now.AddYears(-2),
            },
            ReleaseDate = Now.AddYears(-5),
            Added = Now.AddYears(-2),
            Tags = [],
        };

    private static RankingSnapshot Snapshot(Guid runId)
    {
        var asOfUtc = Now.AddHours(-1);

        return new()
        {
            RunId = runId,
            Movie = new()
            {
                TmdbId = 603,
                RadarrId = 42,
            },
            MovieTitle = "Synthetic movie (ranked)",
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = new()
            {
                Contributions = [],
                PolicyVersion = 1,
                CalculatedAtUtc = asOfUtc,
            },
            ReclaimableBytes = 1_000,
            DistinctViewersInLookback = 0,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                [RankingInputGatherer.SourceNames.Radarr] = asOfUtc,
                [RankingInputGatherer.SourceNames.Tautulli] = asOfUtc,
                [RankingInputGatherer.SourceNames.Tmdb] = asOfUtc,
            },
            PolicyVersion = 1,
            CalculatedAtUtc = asOfUtc,
        };
    }

    /// <summary>
    ///     A movie library with one ranked movie (Radarr 42, TMDb 603, 1,000 bytes), 1,000 bytes free of 10,000 and a
    ///     1,500-byte target, read through the real <see cref="MovieAutomationSource" /> and
    ///     <see cref="MovieDeletionRevalidator" />.
    /// </summary>
    private sealed class MovieHarness
    {
        public MovieHarness()
        {
            Snapshots.Latest = [Snapshot(Run.RunId)];
            Recommendations.Set = () => new()
            {
                GeneratedAtUtc = Now,
                CurrentFreeBytes = 1_000,
                FreeSpaceBufferBytes = 2_000,
                StorageTotalBytes = 10_000,
                StorageAsOfUtc = Now.AddMinutes(-1),
                Items =
                [
                    new()
                    {
                        Movie = new()
                        {
                            TmdbId = 603,
                            RadarrId = 42,
                        },
                        ReclaimableBytes = 1_000,
                        CumulativeReclaimedBytes = 1_000,
                        Score = new()
                        {
                            Contributions = [],
                            PolicyVersion = 1,
                            CalculatedAtUtc = Now.AddHours(-1),
                        },
                    },
                ],
            };

            Recommendations.Outcome = StorageRecommendationOutcome.Available(Recommendations.Set());
        }

        public RankingRunRecord Run { get; } = new()
        {
            RunId = Guid.NewGuid(),
            StartedUtc = Now.AddMinutes(-30),
            CompletedUtc = Now.AddMinutes(-20),
            Status = RankingRunStatus.Completed,
            PolicyVersion = 1,
            Failures = [],
        };

        public FakeRadarrClient Radarr { get; } = new();

        public FakeSnapshotStore Snapshots { get; } = new();

        public FakeScoringPolicyStore Scoring { get; } = new();

        public List<ProtectionRuleDefinition> Rules { get; } = [];

        public MemoryPolicyStore Policies { get; } = new();

        public FakeMovieRecommendations Recommendations { get; } = new();

        public MemoryDeletionAuditStore Audits { get; } = new();

        public DeletionTargetLocks Locks { get; } = new(TimeSpan.FromMilliseconds(200));

        public MemoryAutomationRunStore Runs { get; } = new();

        public MovieDeletionRevalidator CreateRevalidator() =>
            new(Radarr,
                Snapshots,
                Scoring,
                new FakeProtectionRuleStore(Rules),
                new RadarrImportListProvider(Radarr),
                new FakeMetadataProvider(),
                new EligibilityEvaluator(),
                new MovieProtectionEvaluator(new ProtectionEvaluator()),
                new FakeSeerrRequestHistoryProvider(),
                new FrozenClock(Now));

        /// <summary>The manual path, sharing this harness's audit store and target locks.</summary>
        public RadarrMovieManagementService CreateManagementService() =>
            new(Radarr,
                Snapshots,
                Scoring,
                new FakeProtectionRuleStore(Rules),
                new RadarrImportListProvider(Radarr),
                new FakeMetadataProvider(),
                new EligibilityEvaluator(),
                new MovieProtectionEvaluator(new ProtectionEvaluator()),
                new FakeSeerrRequestHistoryProvider(),
                new FrozenClock(Now),
                new DeletionAuditor(Audits,
                    new AllowingDeletionSessionGate(),
                    Locks,
                    new LiveDeletionAttempts(),
                    new FrozenClock(Now),
                    NullLogger<DeletionAuditor>.Instance),
                new UnconfiguredSeerrClient());

        /// <summary>
        ///     Runs movie automation. With <paramref name="execute" /> the master switch is on and the executor is the real
        ///     one over <see cref="CreateManagementService" />, so an execute run goes through the real management service,
        ///     revalidator and auditor; otherwise the executor throws if called.
        /// </summary>
        public Task<AutomationRunOutcome> RunAsync(
            AutomationRunTrigger trigger = AutomationRunTrigger.ManualDryRun,
            bool execute = false)
        {
            var source = new MovieAutomationSource(Policies,
                Scoring,
                new SingleRunStore(Run),
                Snapshots,
                new FixedMeasurement(new()
                {
                    FreeBytes = 1_000,
                    TotalBytes = 10_000,
                    AsOfUtc = Now.AddMinutes(-1),
                }),
                Recommendations,
                CreateRevalidator());

            IAutomationExecutor executor = execute
                ? new MovieAutomationExecutor(CreateManagementService())
                : new ThrowingExecutor(source.Library);

            return new AutomationRunner([source],
                    [executor],
                    Runs,
                    new MemoryAutomationControlStore(),
                    new AutomationRunControl(),
                    Audits,
                    new StoreDeletionReviewService(Audits, new LiveDeletionAttempts()),
                    new FixedMasterSwitch(execute),
                    new FixedVolumeModeIndicator(false),
                    new FrozenClock(Now),
                    NullLogger<AutomationRunner>.Instance)
                {
                    Delay = (_, _) => Task.CompletedTask,
                }
                .RunAsync(AutomationLibrary.Movies, trigger, Now.AddHours(-1), CancellationToken.None);
        }
    }

    /// <summary>
    ///     A TV library with one ranked series (Sonarr 7, TVDb 101, TMDb 201, 1,000 bytes) read through the real
    ///     <see cref="TvAutomationSource" /> and <see cref="SeriesDeletionRevalidator" />.
    /// </summary>
    private sealed class TvHarness
    {
        private static DateTimeOffset TvNow => TvTestData.Now;

        public TvHarness()
        {
            Stores.Policy = new()
            {
                FreeSpaceBufferBytes = 2_000,
            };

            var runId = Guid.NewGuid();

            Stores.Runs.Add(new()
            {
                RunId = runId,
                StartedUtc = TvNow.AddMinutes(-30),
                CompletedUtc = TvNow.AddMinutes(-20),
                Status = RankingRunStatus.Completed,
                PolicyVersion = 1,
                Failures = [],
            });

            Stores.Snapshots[runId] = [TvTestData.Item() with
            {
                SonarrId = 7,
            }];

            Policies.Current = Policies.Current with
            {
                ApprovedRankingPolicyVersion = 1,
            };
        }

        public TvMemoryStores Stores { get; } = new();

        public TvSonarrClient Sonarr { get; } = new()
        {
            Series =
            [
                new()
                {
                    Id = 7,
                    Title = "Synthetic",
                    Status = "ended",
                    TvdbId = 101,
                    TmdbId = 201,
                    Added = TvNow.AddYears(-2),
                    Tags = [],
                },
            ],
            Episodes =
            [
                new()
                {
                    Id = 1,
                    SeriesId = 7,
                    SeasonNumber = 1,
                    EpisodeNumber = 1,
                    AirDateUtc = TvNow.AddYears(-1),
                    EpisodeFileId = 10,
                    HasFile = true,
                },
            ],
            Files =
            [
                new()
                {
                    Id = 10,
                    SeriesId = 7,
                    Size = 1_000,
                    DateAdded = TvNow.AddYears(-1),
                },
            ],
        };

        public MemoryPolicyStore Policies { get; } = new();

        public MemoryDeletionAuditStore Audits { get; } = new();

        public MemoryAutomationRunStore Runs { get; } = new();

        /// <summary>
        ///     Runs TV automation. With <paramref name="execute" /> the master switch is on and the executor is the real one
        ///     over <see cref="CreateManagementService" />; otherwise the executor throws if called.
        /// </summary>
        public Task<AutomationRunOutcome> RunAsync(
            AutomationRunTrigger trigger = AutomationRunTrigger.ManualDryRun,
            bool execute = false)
        {
            var revalidator = new SeriesDeletionRevalidator(new SonarrInventoryProvider(Sonarr),
                new TvMetadataProvider(new TvTmdbClient(), Stores),
                Stores,
                Stores,
                Stores,
                new FakeSeerrRequestHistoryProvider(),
                new FrozenClock(TvNow));

            var source = new TvAutomationSource(Policies,
                Stores,
                Stores,
                new FixedMeasurement(new()
                {
                    FreeBytes = 1_000,
                    TotalBytes = 10_000,
                    AsOfUtc = TvNow.AddMinutes(-1),
                }),
                new FakeTvRecommendations(TvNow),
                revalidator);

            IAutomationExecutor executor = execute
                ? new TvAutomationExecutor(CreateManagementService(new DeletionTargetLocks()))
                : new ThrowingExecutor(source.Library);

            return new AutomationRunner([source],
                    [executor],
                    Runs,
                    new MemoryAutomationControlStore(),
                    new AutomationRunControl(),
                    Audits,
                    new StoreDeletionReviewService(Audits, new LiveDeletionAttempts()),
                    new FixedMasterSwitch(execute),
                    new FixedVolumeModeIndicator(false),
                    new FrozenClock(TvNow),
                    NullLogger<AutomationRunner>.Instance)
                {
                    Delay = (_, _) => Task.CompletedTask,
                }
                .RunAsync(AutomationLibrary.Television, trigger, TvNow.AddHours(-1), CancellationToken.None);
        }

        /// <summary>The manual path over the same Sonarr client, stores and audit store, with the given locks.</summary>
        public SonarrSeriesManagementService CreateManagementService(DeletionTargetLocks locks) =>
            new(Sonarr,
                new SonarrInventoryProvider(Sonarr),
                new TvMetadataProvider(new TvTmdbClient(), Stores),
                Stores,
                Stores,
                Stores,
                new FakeSeerrRequestHistoryProvider(),
                new FrozenClock(TvNow),
                new DeletionAuditor(Audits,
                    new AllowingDeletionSessionGate(),
                    locks,
                    new LiveDeletionAttempts(),
                    new FrozenClock(TvNow),
                    NullLogger<DeletionAuditor>.Instance),
                new UnconfiguredSeerrClient());
    }

    /// <summary>One store for both libraries' automation policies: a 1,500-byte dry-run target, approved against v1.</summary>
    internal sealed class MemoryPolicyStore : IMovieAutomationPolicyStore, ITvAutomationPolicyStore
    {
        public AutomationPolicySettings Current { get; set; } = new()
        {
            Version = 1,
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = 5,
                MaxBytesPerRun = 1_000_000,
            },
            TargetFreeBytes = 1_500,
            ApprovedRankingPolicyVersion = 1,
        };

        public Task<AutomationPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);

        public Task<AutomationPolicySettings> SaveNewVersionAsync(
            AutomationPolicySettings policy,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<AutomationPolicySettings>> GetHistoryAsync(
            int limit,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FixedMeasurement(StorageMeasurement measurement) : ITvStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<StorageMeasurement?>(measurement);
    }

    private sealed class FakeTvRecommendations(DateTimeOffset now) : ITvStorageRecommendationWorkflow
    {
        public Task<TvStorageRecommendation> RecommendAsync(
            IReadOnlyList<TvRankingItem> snapshots,
            TvPolicySettings policy,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new TvStorageRecommendation
            {
                IsAvailable = true,
                CurrentFreeBytes = 1_000,
                StorageTotalBytes = 10_000,
                StorageAsOfUtc = now.AddMinutes(-1),
                TargetFreeBytes = policy.FreeSpaceBufferBytes,
                Items = snapshots,
            });

        public Task<TvStorageRecommendation> RecommendAsync(
            IReadOnlyList<TvRankingItem> snapshots,
            TvPolicySettings policy,
            TvStorageRunContext run,
            StorageVolumeMeasurementSet? measurements,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Automation uses the legacy overload only.");

        public Task<TvSeasonStorageRecommendation> RecommendSeasonsAsync(
            IReadOnlyList<TvSeasonRankingItem> seasons,
            IReadOnlyList<TvRankingItem> snapshots,
            TvPolicySettings policy,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Automation never reads the season preview.");
    }

    private sealed class FakeMovieRecommendations : IStorageRecommendationWorkflow
    {
        public Func<StorageRecommendationSet> Set { get; set; } = () => throw new InvalidOperationException();

        public StorageRecommendationOutcome Outcome { get; set; } = StorageRecommendationOutcome.Unavailable();

        public int Calls { get; private set; }

        public Task<StorageRecommendationOutcome> RecommendAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Automation passes the snapshots it checked.");

        public Task<StorageRecommendationOutcome> RecommendAsync(
            IReadOnlyList<RankingSnapshot> snapshots,
            CancellationToken cancellationToken = default)
        {
            Calls++;

            return Task.FromResult(Outcome);
        }

        public Task<StorageRecommendationOutcome> RecommendAsync(
            IReadOnlyList<RankingSnapshot> snapshots,
            StorageVolumeMeasurementSet measurements,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Automation never runs in volume mode.");
    }

    private sealed class SingleRunStore(RankingRunRecord run) : IRankingRunStore
    {
        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            string? storageLayoutFingerprint,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> GetStorageLayoutFingerprintAsync(Guid runId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CompleteRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            long? storageFreeBytes,
            long? storageTotalBytes,
            DateTimeOffset? storageAsOfUtc,
            int? recommendationItemCount,
            long? recommendationTotalReclaimedBytes,
            IReadOnlyList<RankingRunSourceFailure>? failures = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task FailRunAsync(
            Guid runId,
            DateTimeOffset completedUtc,
            IReadOnlyList<RankingRunSourceFailure> failures,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        // GetLatestCompletedAsync uses the interface's default, which reads this.
        public Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<RankingRunRecord?>(run);
    }

    private sealed class FakeRadarrClient : IRadarrClient
    {
        public IReadOnlyList<RadarrMovie> Movies { get; set; } = [Movie()];

        public int DeleteCalls { get; private set; }

        public int GetMoviesCalls { get; private set; }

        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default)
        {
            GetMoviesCalls++;

            return Task.FromResult(Movies.ToArray());
        }

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Array.Empty<RadarrImportListMovie>());

        public Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default)
        {
            DeleteCalls++;

            return Task.CompletedTask;
        }
    }

    private sealed class FakeSnapshotStore : IRankingSnapshotStore
    {
        public IReadOnlyList<RankingSnapshot> Latest { get; set; } = [];

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots,
            IReadOnlyDictionary<int, StorageAllocation> allocations,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshotsToSave,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Latest);

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Latest.FirstOrDefault(snapshot => snapshot.Movie.TmdbId == tmdbId));
    }

    private sealed class FakeScoringPolicyStore : IScoringPolicyStore, IScoringPolicyProvider
    {
        private static readonly ScoringPolicyContext Policy = new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(7),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = 2_000,
        };

        public Task<ScoringPolicyContext> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Policy);

        public Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScoringPolicyDefinition
            {
                Policy = Policy,
                RuleSettings = [],
            });

        public Task<ScoringPolicyDefinition> SaveNewVersionAsync(
            ScoringPolicyContext newPolicy,
            IReadOnlyList<ScoringRuleSetting> ruleSettings,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProtectionRuleStore(IReadOnlyList<ProtectionRuleDefinition> rules) : IProtectionRuleStore
    {
        public Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(rules);

        public Task<ProtectionRuleDefinition> AddOrUpdateAsync(
            ProtectionRuleDefinition rule,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeMetadataProvider : ITmdbMovieMetadataProvider
    {
        public Task<MovieCredits> GetCreditsAsync(int tmdbMovieId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MovieCredits
            {
                People = [],
                ProductionCompanyTmdbIds = [],
            });
    }
}
