using Cleanarr.Application.Protection;
using Cleanarr.Application.Ranking;
using Cleanarr.Application.Requests;
using Cleanarr.Application.Scoring;
using Cleanarr.Application.Storage;
using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Movies;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Time;

namespace Cleanarr.Application.Tests.Storage;

public sealed partial class StorageRecommendationWorkflowTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static ScoringPolicyContext CreatePolicy(
        long freeSpaceBufferBytes = 1_000,
        TimeSpan? freshnessThreshold = null) =>
        new()
        {
            PolicyVersion = 1,
            PostReleaseGracePeriod = TimeSpan.FromDays(30),
            WatchLookbackWindow = TimeSpan.FromDays(365),
            DataFreshnessThreshold = TimeSpan.FromDays(1),
            RecentlyAddedGracePeriod = TimeSpan.FromDays(30),
            FreeSpaceBufferBytes = freeSpaceBufferBytes,
            StorageMeasurementFreshnessThreshold = freshnessThreshold ?? TimeSpan.FromHours(1),
        };

    private static RankingSnapshot CreateSnapshot(int tmdbId = 1) =>
        new()
        {
            RunId = Guid.NewGuid(),
            Movie = new()
            {
                TmdbId = tmdbId,
            },
            Eligibility = EligibilityResult.Eligible(),
            Protection = ProtectionResult.NotProtected(),
            Score = new()
            {
                Contributions = [],
                PolicyVersion = 1,
                CalculatedAtUtc = Now,
            },
            ReclaimableBytes = 500,
            DistinctViewersInLookback = 1,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = Now,
        };

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsUnavailable_ReturnsUnavailableWithoutQueryingSnapshots()
    {
        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(null),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            new RecordingSelector(),
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Unavailable, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsStale_ReturnsStaleWithoutQueryingSnapshots()
    {
        var staleMeasurement = new StorageMeasurement
        {
            FreeBytes = 100,
            TotalBytes = 1_000,
            AsOfUtc = Now - TimeSpan.FromHours(2),
        };

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(staleMeasurement),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy(freshnessThreshold: TimeSpan.FromHours(1))),
            new FakeProtectionRuleStore([]),
            new RecordingSelector(),
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Stale, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task RecommendAsync_WhenMeasurementFails_ReturnsFailedWithoutSelecting(Type exceptionType)
    {
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(
            new ThrowingMeasurementProvider((Exception)Activator.CreateInstance(exceptionType, "Volume not ready.")!),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            selector,
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Failed, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
        Assert.Null(selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsCancelled_PropagatesTheCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var workflow = new StorageRecommendationWorkflow(
            new ThrowingMeasurementProvider(new OperationCanceledException(cancellation.Token)),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            new RecordingSelector(),
            new FrozenClock(Now),
            new FakeDeletionHistory());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workflow.RecommendAsync(cancellation.Token));
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsExactlyAtFreshnessBoundary_IsTreatedAsFresh()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 100,
            TotalBytes = 1_000,
            AsOfUtc = Now - TimeSpan.FromHours(1),
        };

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStore([]),
            new FakePolicyProvider(CreatePolicy(freshnessThreshold: TimeSpan.FromHours(1))),
            new FakeProtectionRuleStore([]),
            new RecordingSelector(),
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
    }

    [Fact]
    public async Task RecommendAsync_WhenMeasurementIsFresh_DelegatesSelectionToTheSelector()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 250,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

        var snapshots = new[] { CreateSnapshot() };
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStore(snapshots),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            selector,
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
        Assert.Equal(snapshots, selector.ReceivedCandidates);
        Assert.Equal(250, selector.ReceivedCurrentFreeBytes);
        Assert.Equal(1_000, selector.ReceivedFreeSpaceBufferBytes);
    }

    [Fact]
    public async Task RecommendAsync_LegacyAvailableSet_CarriesTheMeasurementTotalAndAsOfTime()
    {
        // Automation checks the preview's own measurement (design 08 section 8.2 step 8).
        var measurement = new StorageMeasurement
        {
            FreeBytes = 250,
            TotalBytes = 1_000,
            AsOfUtc = Now.AddMinutes(-5),
        };

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStore([CreateSnapshot()]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            new StorageRecommendationSelector(),
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
        Assert.Equal(250, outcome.Recommendations.CurrentFreeBytes);
        Assert.Equal(1_000, outcome.Recommendations.StorageTotalBytes);
        Assert.Equal(Now.AddMinutes(-5), outcome.Recommendations.StorageAsOfUtc);
    }

    [Fact]
    public void StorageRecommendationSet_WithoutAMeasurement_HasNoTotalOrAsOfTime()
    {
        var set = new StorageRecommendationSet
        {
            GeneratedAtUtc = Now,
            CurrentFreeBytes = 250,
            FreeSpaceBufferBytes = 1_000,
            Items = [],
        };

        Assert.Null(set.StorageTotalBytes);
        Assert.Null(set.StorageAsOfUtc);
    }

    [Fact]
    public async Task RecommendAsync_WithProvidedSnapshots_DoesNotQuerySnapshotStore()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 250,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

        var snapshots = new[] { CreateSnapshot() };
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            selector,
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync(snapshots);

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.Equal(snapshots, selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_WithNoCandidates_StillReturnsAvailableWithEmptySelection()
    {
        var measurement = new StorageMeasurement
        {
            FreeBytes = 0,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(measurement),
            new FakeSnapshotStore([]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            new StorageRecommendationSelector(),
            new FrozenClock(Now),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.NotNull(outcome.Recommendations);
        Assert.Empty(outcome.Recommendations!.Items);
        Assert.False(outcome.Recommendations.MeetsBuffer);
    }

    [Theory]
    [InlineData(ProtectionReason.AllowlistedMovie)]
    [InlineData(ProtectionReason.Manual)]
    public async Task RecommendAsync_ExcludesMoviesProtectedAfterTheRankingRun(ProtectionReason reason)
    {
        var protectedMovie = CreateSnapshot(603);
        var otherMovie = CreateSnapshot(604);
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore([protectedMovie, otherMovie]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([Rule(reason, "603")]),
            selector,
            new FrozenClock(Now),
            new FakeDeletionHistory());

        await workflow.RecommendAsync();

        Assert.Equal([otherMovie], selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_ExcludesMoviesCreditingAProtectedPersonInThatRole()
    {
        var directedByProtectedPerson = WithCredits(CreateSnapshot(603), Credit(31, CreditRole.Director));
        var castOnly = WithCredits(CreateSnapshot(604), Credit(31, CreditRole.Cast));
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore([directedByProtectedPerson, castOnly]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Director))]),
            selector,
            new FrozenClock(Now),
            new FakeDeletionHistory());

        await workflow.RecommendAsync();

        Assert.Equal([castOnly], selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_WhenAPersonRuleExistsAndSnapshotCreditsAreUnknown_ExcludesTheMovie()
    {
        var unknownCredits = CreateSnapshot(603) with
        {
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Tmdb"] = null,
            },
        };

        var knownCredits = WithCredits(CreateSnapshot(604));
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore([unknownCredits, knownCredits]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([Rule(ProtectionReason.AllowlistedPerson, "31", nameof(CreditRole.Cast))]),
            selector,
            new FrozenClock(Now),
            new FakeDeletionHistory());

        await workflow.RecommendAsync();

        Assert.Equal([knownCredits], selector.ReceivedCandidates);
    }

    [Fact]
    public async Task RecommendAsync_KeepsRecommendationsWhenCompanyAndTagRulesPredateTheRun()
    {
        var snapshots = new[] { WithCredits(CreateSnapshot(603)) };
        var selector = new RecordingSelector();

        var workflow = CreateWorkflow(snapshots,
            selector,
            rules:
            [
                Rule(ProtectionReason.AllowlistedCompany, "9") with
                {
                    UpdatedUtc = Now.AddDays(-1),
                },
                Rule(ProtectionReason.RadarrTag, "4") with
                {
                    UpdatedUtc = Now.AddDays(-1),
                },
            ]);

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.Equal(snapshots, selector.ReceivedCandidates);
    }

    [Theory]
    [InlineData(ProtectionReason.AllowlistedCompany, 0)]
    [InlineData(ProtectionReason.AllowlistedCompany, 1)]
    [InlineData(ProtectionReason.RadarrTag, 1)]
    public async Task RecommendAsync_WhenACompanyOrTagRuleChangedAfterTheRun_WithholdsRecommendations(
        ProtectionReason reason,
        int minutesAfterRun)
    {
        var selector = new RecordingSelector();

        var workflow = CreateWorkflow([CreateSnapshot()],
            selector,
            rules:
            [
                Rule(reason, "9") with
                {
                    UpdatedUtc = Now.AddMinutes(minutesAfterRun),
                },
            ]);

        var outcome = await workflow.RecommendAsync();

        AssertOutdated(outcome, selector, "protection rule was added or updated");
    }

    [Fact]
    public async Task RecommendAsync_WhenThePolicyChangedAfterTheRun_WithholdsRecommendations()
    {
        var selector = new RecordingSelector();

        var workflow = CreateWorkflow([
                CreateSnapshot() with
                {
                    PolicyVersion = 2,
                },
            ],
            selector);

        var outcome = await workflow.RecommendAsync();

        AssertOutdated(outcome, selector, "policy changed");
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(1)]
    public async Task RecommendAsync_WhenTheRankingIsStaleOrFutureDated_WithholdsRecommendations(int offsetDays)
    {
        var selector = new RecordingSelector();

        var workflow = CreateWorkflow([
                CreateSnapshot() with
                {
                    CalculatedAtUtc = Now.AddDays(offsetDays),
                },
            ],
            selector);

        var outcome = await workflow.RecommendAsync();

        AssertOutdated(outcome, selector, "stale or future-dated");
    }

    [Fact]
    public async Task RecommendAsync_WhenTheRankingIsExactlyAtTheFreshnessLimit_KeepsRecommendations()
    {
        var selector = new RecordingSelector();

        var workflow = CreateWorkflow([
                CreateSnapshot() with
                {
                    CalculatedAtUtc = Now.AddDays(-1),
                },
            ],
            selector);

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
    }

    [Fact]
    public async Task RecommendAsync_IgnoresStaleSnapshotsThatCouldNotBeRecommended()
    {
        var selector = new RecordingSelector();

        var workflow = CreateWorkflow([
                CreateSnapshot() with
                {
                    Score = null,
                    CalculatedAtUtc = Now.AddDays(-30),
                },
            ],
            selector);

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
    }

    [Fact]
    public async Task RecommendAsync_WithAnExplicitLegacyLayout_BehavesAsBefore()
    {
        var selector = new RecordingSelector();

        var workflow = new StorageRecommendationWorkflow(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore([CreateSnapshot()]),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            selector,
            new FrozenClock(Now),
            StorageLayout.Empty,
            new ThrowingRunStore(),
            new ThrowingVolumeMeasurementService(),
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Available, outcome.MeasurementStatus);
        Assert.Null(outcome.WithheldReason);
        Assert.NotNull(selector.ReceivedCandidates);
    }

    [Fact]
    public void Unavailable_WithoutAReason_HasNoWithheldReason() =>
        Assert.Null(StorageRecommendationOutcome.Unavailable().WithheldReason);

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Unavailable_RefusesABlankReason(string reason) =>
        Assert.Throws<ArgumentException>(() => StorageRecommendationOutcome.Unavailable(reason));

    [Fact]
    public async Task VolumeMode_WithNoRadarrMapping_IsUnavailableWithTheReasonBeforeReadingAnything()
    {
        var measurements = new CountingVolumeMeasurementService(DefaultVolumeSet());
        var runStore = new FingerprintRunStore();

        var workflow = new StorageRecommendationWorkflow(new ThrowingMeasurementProvider(new NotSupportedException()),
            new FakeSnapshotStoreThatThrowsIfCalled(),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore([]),
            new MultiRecordingSelector(),
            new FrozenClock(Now),
            VolumeModeLayouts.SonarrOnly(),
            runStore,
            measurements,
            new FakeDeletionHistory());

        var outcome = await workflow.RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.Unavailable, outcome.MeasurementStatus);
        Assert.Equal(StorageVolumeMode.NoRadarrMappingsReason, outcome.WithheldReason);
        Assert.Empty(outcome.Volumes);
        Assert.Equal(0, measurements.Calls);
        Assert.Empty(runStore.RequestedRunIds);
    }

    [Fact]
    public async Task VolumeMode_WithNoSnapshots_IsPerVolumeWithNoGroups()
    {
        var fixture = new VolumeFixture([]);

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Empty(outcome.Volumes);
        Assert.Empty(outcome.Unallocated);
        Assert.Null(outcome.Recommendations);
        Assert.Equal(0, fixture.Measurements.Calls);
        Assert.Empty(fixture.RunStore.RequestedRunIds);
        Assert.Empty(fixture.Selector.Calls);
    }

    [Fact]
    public async Task VolumeMode_WithSnapshotsFromTwoRuns_IsOutdatedWithTheMixedRunsReason()
    {
        var fixture = new VolumeFixture([
            VolumeSnapshot(Guid.NewGuid(), 1),
            VolumeSnapshot(Guid.NewGuid(), 2),
        ]);

        var outcome = await fixture.Workflow().RecommendAsync();

        AssertVolumeOutdated(outcome, fixture, StorageVolumeMode.MixedRunsReason);
        Assert.Empty(fixture.RunStore.RequestedRunIds);
    }

    [Theory]
    [InlineData(null, StorageVolumeMode.RankingPredatesLayoutReason)]
    [InlineData("0000", StorageVolumeMode.LayoutChangedReason)]
    public async Task VolumeMode_WhenTheRunHasNoOrAnotherFingerprint_IsOutdatedWithTheReason(
        string? runFingerprint,
        string expectedReason)
    {
        var fixture = new VolumeFixture([VolumeSnapshot(RunA, 1)]);
        fixture.RunStore.Fingerprints[RunA] = runFingerprint;

        var outcome = await fixture.Workflow().RecommendAsync();

        AssertVolumeOutdated(outcome, fixture, expectedReason);
        Assert.Equal([RunA], fixture.RunStore.RequestedRunIds);
        Assert.Empty(fixture.SnapshotStore.AllocationRunIds);
    }

    [Theory]
    [InlineData(null, StorageVolumeMode.RankingPredatesLayoutReason)]
    [InlineData("0000", StorageVolumeMode.LayoutChangedReason)]
    public async Task VolumeMode_WhenOnlyANewerFailedRunHasTheCurrentFingerprint_IsStillOutdated(
        string? completedRunFingerprint,
        string expectedReason)
    {
        // The layout changed, then a run started under it and failed on inventory, so the latest snapshots still come
        // from the older completed run. Only the newer, failed run carries the current fingerprint.
        var failedRun = Guid.NewGuid();
        var fixture = new VolumeFixture([VolumeSnapshot(RunA, 1)]);
        fixture.RunStore.Fingerprints[RunA] = completedRunFingerprint;
        fixture.RunStore.Fingerprints[failedRun] = fixture.Layout.Fingerprint;

        var outcome = await fixture.Workflow().RecommendAsync();

        AssertVolumeOutdated(outcome, fixture, expectedReason);
        Assert.Equal([RunA], fixture.RunStore.RequestedRunIds);
    }

    [Fact]
    public async Task VolumeMode_ReadsTheFingerprintAndAllocationsOfTheSnapshotsRun()
    {
        var fixture = new VolumeFixture([VolumeSnapshot(RunA, 1)]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Equal([RunA], fixture.RunStore.RequestedRunIds);
        Assert.Equal([RunA], fixture.SnapshotStore.AllocationRunIds);
    }

    [Fact]
    public async Task QueryService_InVolumeMode_CarriesTheAllocationsOfTheSnapshotsRun()
    {
        var fixture = new VolumeFixture([VolumeSnapshot(RunA, 1), VolumeSnapshot(RunA, 2)]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(2, VolumeModeLayouts.Not(StorageAllocationCode.Unmapped));

        var overview = await Query(fixture).GetOverviewAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, overview.Recommendations.MeasurementStatus);
        Assert.Equal(new Dictionary<int, StorageAllocation>
            {
                [1] = VolumeModeLayouts.On("disk_a"),
                [2] = VolumeModeLayouts.Not(StorageAllocationCode.Unmapped),
            },
            overview.StorageAllocations);
        Assert.All(fixture.SnapshotStore.AllocationRunIds, runId => Assert.Equal(RunA, runId));
    }

    [Fact]
    public async Task QueryService_InVolumeMode_WithAnotherLayoutFingerprint_CarriesNoAllocations()
    {
        var fixture = new VolumeFixture([VolumeSnapshot(RunA, 1)]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.RunStore.Fingerprints[RunA] = "another-layout";

        var overview = await Query(fixture).GetOverviewAsync();

        Assert.Equal(StorageMeasurementStatus.RankingOutdated, overview.Recommendations.MeasurementStatus);
        Assert.Equal(StorageVolumeMode.LayoutChangedReason, overview.Recommendations.WithheldReason);
        Assert.True(StorageVolumeDisplay.IsLayoutMismatch(overview.Recommendations.WithheldReason));
        Assert.Empty(overview.StorageAllocations);
        Assert.Empty(fixture.SnapshotStore.AllocationRunIds);
    }

    [Fact]
    public async Task VolumeMode_AFailedVolumeFormsNoGroup_WhileASiblingSelectsFromItsOwnItemsOnly()
    {
        var onA = VolumeSnapshot(RunA, 1);
        var onB = VolumeSnapshot(RunA, 2);
        var fixture = new VolumeFixture([onA, onB]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(2, VolumeModeLayouts.On("disk_b"));

        // Both volumes are on one physical disk, but disk_a failed, so its identity cannot be compared.
        fixture.Measurements.Set = VolumeSet(
            Withheld("disk_a", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
            Available("disk_b", "dev:8:1", 300));

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Equal(["disk_a", "disk_b"], outcome.Volumes.Select(volume => volume.GroupName));

        var failed = outcome.Volumes[0];
        Assert.Equal(StorageVolumeStatus.Failed, failed.Status);
        Assert.Equal(StorageVolumeFailureCategory.MeasurementFailed, failed.FailureCategory);
        Assert.Null(failed.Set);

        var sibling = outcome.Volumes[1];
        Assert.Equal(StorageVolumeStatus.Available, sibling.Status);
        Assert.NotNull(sibling.Set);

        var call = Assert.Single(fixture.Selector.Calls);
        Assert.Equal([onB], call.Candidates);
        Assert.Equal(300, call.CurrentFreeBytes);

        Assert.Equal([new UnallocatedItem(1, StorageAllocationCode.Allocated)], outcome.Unallocated);
    }

    [Fact]
    public async Task VolumeMode_TwoVolumesOnOneIdentity_SelectFromBothTogether()
    {
        var onA = VolumeSnapshot(RunA, 1);
        var onB = VolumeSnapshot(RunA, 2);
        var fixture = new VolumeFixture([onA, onB]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(2, VolumeModeLayouts.On("disk_b"));
        fixture.Measurements.Set = VolumeSet(Available("disk_a", "dev:8:1", 300), Available("disk_b", "dev:8:1", 300));

        var outcome = await fixture.Workflow().RecommendAsync();

        var group = Assert.Single(outcome.Volumes);
        Assert.Equal("disk_a + disk_b", group.GroupName);
        Assert.Equal([onA, onB], Assert.Single(fixture.Selector.Calls).Candidates);
        Assert.Empty(outcome.Unallocated);
    }

    [Fact]
    public async Task VolumeMode_WhenThePolicyChangedAfterTheRun_IsOutdated()
    {
        var fixture = new VolumeFixture([
            VolumeSnapshot(RunA, 1) with
            {
                PolicyVersion = 2,
            },
        ]);

        var outcome = await fixture.Workflow().RecommendAsync();

        AssertVolumeOutdated(outcome, fixture, "The movie scoring policy changed after the latest ranking.");
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(1)]
    public async Task VolumeMode_WhenTheRankingIsStaleOrFutureDated_IsOutdated(int offsetDays)
    {
        var fixture = new VolumeFixture([
            VolumeSnapshot(RunA, 1) with
            {
                CalculatedAtUtc = Now.AddDays(offsetDays),
            },
        ]);

        var outcome = await fixture.Workflow().RecommendAsync();

        AssertVolumeOutdated(outcome, fixture, "The latest ranking is stale or future-dated.");
    }

    [Theory]
    [InlineData(ProtectionReason.AllowlistedCompany)]
    [InlineData(ProtectionReason.RadarrTag)]
    public async Task VolumeMode_WhenACompanyOrTagRuleChangedAfterTheRun_IsOutdated(ProtectionReason reason)
    {
        var fixture = new VolumeFixture([VolumeSnapshot(RunA, 1)]);
        fixture.Rules.Add(Rule(reason, "9") with
        {
            UpdatedUtc = Now.AddMinutes(1),
        });

        var outcome = await fixture.Workflow().RecommendAsync();

        AssertVolumeOutdated(outcome,
            fixture,
            "A company or Radarr-tag protection rule was added or updated after the latest ranking.");
    }

    [Theory]
    [InlineData(ProtectionReason.AllowlistedMovie)]
    [InlineData(ProtectionReason.Manual)]
    public async Task VolumeMode_ExcludesMoviesProtectedAfterTheRunFromTheirGroup(ProtectionReason reason)
    {
        var protectedOnA = VolumeSnapshot(RunA, 603);
        var otherOnA = VolumeSnapshot(RunA, 604);
        var onB = VolumeSnapshot(RunA, 605);
        var fixture = new VolumeFixture([protectedOnA, otherOnA, onB]);
        fixture.Allocate(603, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(604, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(605, VolumeModeLayouts.On("disk_b"));
        fixture.Rules.Add(Rule(reason, "603"));

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Equal(2, fixture.Selector.Calls.Count);
        Assert.Equal([otherOnA], fixture.Selector.Calls[0].Candidates);
        Assert.Equal([onB], fixture.Selector.Calls[1].Candidates);
        Assert.Empty(outcome.Unallocated);
    }

    [Fact]
    public async Task VolumeMode_ARuleSavedWhileMeasuring_StillExcludesItsMovie()
    {
        var protectedOnA = VolumeSnapshot(RunA, 603);
        var otherOnA = VolumeSnapshot(RunA, 604);
        var fixture = new VolumeFixture([protectedOnA, otherOnA]);
        fixture.Allocate(603, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(604, VolumeModeLayouts.On("disk_a"));

        // Another tab protects 603 while the volumes are being measured.
        fixture.Measurements.OnMeasure = () => fixture.Rules.Add(Rule(ProtectionReason.Manual, "603"));

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Equal([otherOnA], fixture.Selector.Calls[0].Candidates);
    }

    [Fact]
    public async Task VolumeMode_ASnapshotWithNoAllocationRow_IsListedAsPathMissingAndNeverSelected()
    {
        var allocated = VolumeSnapshot(RunA, 1);
        var missing = VolumeSnapshot(RunA, 7);
        var unmapped = VolumeSnapshot(RunA, 8);
        var fixture = new VolumeFixture([allocated, missing, unmapped]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Allocate(8, VolumeModeLayouts.Not(StorageAllocationCode.Unmapped));

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(
        [
            new UnallocatedItem(7, StorageAllocationCode.PathMissing),
            new UnallocatedItem(8, StorageAllocationCode.Unmapped),
        ], outcome.Unallocated);

        Assert.All(fixture.Selector.Calls,
            call => Assert.DoesNotContain(call.Candidates, snapshot => snapshot.Movie.TmdbId is 7 or 8));

        Assert.Equal([allocated], fixture.Selector.Calls[0].Candidates);
    }

    [Fact]
    public async Task VolumeMode_ANonRankableSnapshotWithNoAllocation_IsNotListed()
    {
        var fixture = new VolumeFixture([
            VolumeSnapshot(RunA, 7) with
            {
                Score = null,
            },
        ]);

        var outcome = await fixture.Workflow().RecommendAsync();

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Empty(outcome.Unallocated);
    }

    [Fact]
    public async Task VolumeMode_WithAGivenMeasurementSet_DoesNotMeasureAgain()
    {
        var snapshot = VolumeSnapshot(RunA, 1);
        var fixture = new VolumeFixture([snapshot]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        var given = VolumeSet(Available("disk_a", "dev:8:1", 777), Available("disk_b", "dev:8:2", 888));

        var outcome = await fixture.Workflow().RecommendAsync([snapshot], given);

        Assert.Equal(StorageMeasurementStatus.PerVolume, outcome.MeasurementStatus);
        Assert.Equal(0, fixture.Measurements.Calls);
        Assert.Equal(777, fixture.Selector.Calls[0].CurrentFreeBytes);
        Assert.Equal(888, fixture.Selector.Calls[1].CurrentFreeBytes);
    }

    [Fact]
    public async Task VolumeMode_WithoutAGivenMeasurementSet_MeasuresOnce()
    {
        var snapshot = VolumeSnapshot(RunA, 1);
        var fixture = new VolumeFixture([snapshot]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));

        await fixture.Workflow().RecommendAsync([snapshot]);

        Assert.Equal(1, fixture.Measurements.Calls);
    }

    [Fact]
    public async Task VolumeMode_AnAvailableGroupGetsASetBuiltWithTheMovieBuffer()
    {
        var snapshot = VolumeSnapshot(RunA, 1);
        var fixture = new VolumeFixture([snapshot], CreatePolicy(1_234));
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Measurements.Set = VolumeSet(Available("disk_a", "dev:8:1", 250), Available("disk_b", "dev:8:2", 400));

        var outcome = await fixture.Workflow().RecommendAsync();

        var diskA = outcome.Volumes.Single(volume => volume.GroupName == "disk_a");
        Assert.Equal(StorageVolumeStatus.Available, diskA.Status);
        Assert.Null(diskA.FailureCategory);
        Assert.Equal(250, diskA.FreeBytes);
        Assert.Equal(1_000_000, diskA.TotalBytes);
        Assert.Equal(Now, diskA.AsOfUtc);
        Assert.NotNull(diskA.Set);
        Assert.Equal(250, diskA.Set!.CurrentFreeBytes);
        Assert.Equal(1_234, diskA.Set.FreeSpaceBufferBytes);
        Assert.Equal(Now, diskA.Set.GeneratedAtUtc);

        Assert.All(fixture.Selector.Calls, call => Assert.Equal(1_234, call.FreeSpaceBufferBytes));
        Assert.Equal([snapshot], fixture.Selector.Calls[0].Candidates);
        Assert.Empty(fixture.Selector.Calls[1].Candidates);
    }

    [Fact]
    public async Task VolumeMode_AStaleGroupIsWithheldAndItsItemsAreListed()
    {
        var snapshot = VolumeSnapshot(RunA, 1);
        var fixture = new VolumeFixture([snapshot]);
        fixture.Allocate(1, VolumeModeLayouts.On("disk_a"));
        fixture.Measurements.Set = VolumeSet(Available("disk_a", "dev:8:1", 250) with
            {
                AsOfUtc = Now.AddHours(-2),
            },
            Available("disk_b", "dev:8:2", 400));

        var outcome = await fixture.Workflow().RecommendAsync();

        var diskA = outcome.Volumes.Single(volume => volume.GroupName == "disk_a");
        Assert.Equal(StorageVolumeStatus.Stale, diskA.Status);
        Assert.Equal(StorageVolumeFailureCategory.Stale, diskA.FailureCategory);
        Assert.Null(diskA.Set);
        Assert.Equal([new UnallocatedItem(1, StorageAllocationCode.Allocated)], outcome.Unallocated);
        Assert.DoesNotContain(fixture.Selector.Calls, call => call.Candidates.Contains(snapshot));
    }

    internal static StorageLayout VolumeLayout()
    {
        Assert.True(RemotePathPrefix.TryParse("/remote/movies", out var movies));
        Assert.True(RemotePathPrefix.TryParse("/remote/tv", out var tv));
        var disk = StorageVolumeName.Create("disk_a");

        return new([new StorageVolume(disk, "/media/disk_a")],
            [new StoragePathMapping(StorageSource.Radarr, movies!, disk), new StoragePathMapping(StorageSource.Sonarr, tv!, disk)]);
    }

    private static StorageRecommendationWorkflow CreateWorkflow(
        IReadOnlyList<RankingSnapshot> snapshots,
        RecordingSelector selector,
        IReadOnlyList<ProtectionRuleDefinition>? rules = null,
        FakeDeletionHistory? deletions = null) =>
        new(new FakeMeasurementProvider(FreshMeasurement()),
            new FakeSnapshotStore(snapshots),
            new FakePolicyProvider(CreatePolicy()),
            new FakeProtectionRuleStore(rules ?? []),
            selector,
            new FrozenClock(Now),
            deletions ?? new FakeDeletionHistory());

    private static void AssertOutdated(
        StorageRecommendationOutcome outcome,
        RecordingSelector selector,
        string expectedReason)
    {
        Assert.Equal(StorageMeasurementStatus.RankingOutdated, outcome.MeasurementStatus);
        Assert.Null(outcome.Recommendations);
        Assert.Contains(expectedReason, outcome.WithheldReason);
        Assert.Null(selector.ReceivedCandidates);
    }

    private static StorageMeasurement FreshMeasurement() =>
        new()
        {
            FreeBytes = 250,
            TotalBytes = 1_000,
            AsOfUtc = Now,
        };

    private static RankingSnapshot WithCredits(RankingSnapshot snapshot, params MoviePersonCredit[] people) =>
        snapshot with
        {
            People = people,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Tmdb"] = Now,
            },
        };

    private static MoviePersonCredit Credit(int personId, CreditRole role) =>
        new()
        {
            TmdbPersonId = personId,
            DisplayName = $"Person {personId}",
            Role = role,
        };

    private static ProtectionRuleDefinition Rule(ProtectionReason reason, string externalId, string? role = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            Reason = reason,
            ExternalId = externalId,
            DisplayLabel = $"{reason} {externalId}",
            Role = role,
            IsActive = true,
            CreatedUtc = Now,
            UpdatedUtc = Now,
        };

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

    /// <summary>A run store that the legacy branch must never read.</summary>
    private sealed class ThrowingRunStore : IRankingRunStore
    {
        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            string? storageLayoutFingerprint,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> GetStorageLayoutFingerprintAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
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

        public Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>A measurement service that the legacy branch must never call.</summary>
    private sealed class ThrowingVolumeMeasurementService : IStorageVolumeMeasurementService
    {
        public Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeMeasurementProvider(StorageMeasurement? measurement) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(measurement);
    }

    private sealed class ThrowingMeasurementProvider(Exception exception) : IStorageMeasurementProvider
    {
        public Task<StorageMeasurement?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<StorageMeasurement?>(exception);
    }

    private sealed class FakeSnapshotStore(IReadOnlyList<RankingSnapshot> snapshots) : IRankingSnapshotStore
    {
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
            IReadOnlyList<RankingSnapshot> snapshots2,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots);

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeSnapshotStoreThatThrowsIfCalled : IRankingSnapshotStore
    {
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
            IReadOnlyList<RankingSnapshot> snapshots,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "Snapshots must not be queried when the measurement is unavailable or stale.");

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakePolicyProvider(ScoringPolicyContext policy) : IScoringPolicyProvider
    {
        public Task<ScoringPolicyContext> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(policy);
    }

    private sealed class RecordingSelector : IStorageRecommendationSelector
    {
        public IReadOnlyList<RankingSnapshot>? ReceivedCandidates { get; private set; }

        public long ReceivedCurrentFreeBytes { get; private set; }

        public long ReceivedFreeSpaceBufferBytes { get; private set; }

        public StorageRecommendationSet Select(
            IReadOnlyList<RankingSnapshot> candidates,
            long currentFreeBytes,
            long freeSpaceBufferBytes,
            DateTimeOffset generatedAtUtc)
        {
            ReceivedCandidates = candidates;
            ReceivedCurrentFreeBytes = currentFreeBytes;
            ReceivedFreeSpaceBufferBytes = freeSpaceBufferBytes;

            return new()
            {
                GeneratedAtUtc = generatedAtUtc,
                CurrentFreeBytes = currentFreeBytes,
                FreeSpaceBufferBytes = freeSpaceBufferBytes,
                Items = [],
            };
        }
    }

    private static readonly Guid RunA = new("6f1d0c3e-0000-4000-8000-000000000001");

    private static RankingSnapshot VolumeSnapshot(Guid runId, int tmdbId) =>
        CreateSnapshot(tmdbId) with
        {
            RunId = runId,
            MovieTitle = "Sample Film",
        };

    private static StorageVolumeMeasurementEntry Available(string name, string identity, long freeBytes) =>
        new()
        {
            Name = StorageVolumeName.Create(name),
            Status = StorageVolumeStatus.Available,
            FreeBytes = freeBytes,
            TotalBytes = 1_000_000,
            AsOfUtc = Now,
            Identity = identity,
        };

    private static StorageVolumeMeasurementEntry Withheld(
        string name,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category) =>
        new()
        {
            Name = StorageVolumeName.Create(name),
            Status = status,
            FailureCategory = category,
        };

    private static StorageVolumeMeasurementSet VolumeSet(params StorageVolumeMeasurementEntry[] entries) =>
        new(entries);

    private static StorageVolumeMeasurementSet DefaultVolumeSet() =>
        VolumeSet(Available("disk_a", "dev:8:1", 250), Available("disk_b", "dev:8:2", 400));

    private static void AssertVolumeOutdated(
        StorageRecommendationOutcome outcome,
        VolumeFixture fixture,
        string expectedReason)
    {
        Assert.Equal(StorageMeasurementStatus.RankingOutdated, outcome.MeasurementStatus);
        Assert.Equal(expectedReason, outcome.WithheldReason);
        Assert.Null(outcome.Recommendations);
        Assert.Empty(outcome.Volumes);
        Assert.Empty(outcome.Unallocated);
        Assert.Empty(fixture.Selector.Calls);
    }

    /// <summary>
    ///     A volume-mode workflow over <see cref="VolumeModeLayouts.TwoVolumes" /> whose snapshots' run,
    ///     <see cref="RunA" />, carries the current fingerprint unless a test changes it. The legacy measurement provider
    ///     throws an exception that is not a measurement failure, so volume mode must never call it.
    /// </summary>
    private static RankingQueryService Query(VolumeFixture fixture) =>
        new(fixture.RunStore,
            fixture.SnapshotStore,
            fixture.Workflow(),
            new NoScheduler(),
            new Requests.FakeSeerrRequestHistoryProvider(),
            new SeerrRequesterDirectory());

    private sealed class NoScheduler : IRankingScheduler
    {
        public Task TriggerManualRunAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class VolumeFixture
    {
        private readonly ScoringPolicyContext _policy;

        public VolumeFixture(IReadOnlyList<RankingSnapshot> snapshots, ScoringPolicyContext? policy = null)
        {
            _policy = policy ?? CreatePolicy();
            SnapshotStore = new(snapshots);
            RunStore.Fingerprints[RunA] = Layout.Fingerprint;
        }

        public StorageLayout Layout { get; } = VolumeModeLayouts.TwoVolumes();

        public FingerprintRunStore RunStore { get; } = new();

        public AllocationSnapshotStore SnapshotStore { get; }

        public CountingVolumeMeasurementService Measurements { get; } = new(DefaultVolumeSet());

        public MultiRecordingSelector Selector { get; } = new();

        public List<ProtectionRuleDefinition> Rules { get; } = [];

        public FakeDeletionHistory Deletions { get; } = new();

        /// <summary>Stores an allocation row for <paramref name="tmdbId" /> on <see cref="RunA" />.</summary>
        public void Allocate(int tmdbId, StorageAllocation allocation) =>
            SnapshotStore.Allocations[tmdbId] = allocation;

        public StorageRecommendationWorkflow Workflow() =>
            new(new ThrowingMeasurementProvider(new NotSupportedException("Volume mode must not measure a single path.")),
                SnapshotStore,
                new FakePolicyProvider(_policy),
                new FakeProtectionRuleStore(Rules),
                Selector,
                new FrozenClock(Now),
                Layout,
                RunStore,
                Measurements,
                Deletions);
    }

    /// <summary>A run store that returns a fingerprint per run (null for an unknown run) and records each read.</summary>
    private sealed class FingerprintRunStore : IRankingRunStore
    {
        public Dictionary<Guid, string?> Fingerprints { get; } = [];

        public List<Guid> RequestedRunIds { get; } = [];

        public Task<Guid> StartRunAsync(
            int policyVersion,
            DateTimeOffset startedUtc,
            string? storageLayoutFingerprint,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> GetStorageLayoutFingerprintAsync(
            Guid runId,
            CancellationToken cancellationToken = default)
        {
            RequestedRunIds.Add(runId);

            return Task.FromResult(Fingerprints.GetValueOrDefault(runId));
        }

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

        public Task<RankingRunRecord?> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<RankingRunRecord?>(null);
    }

    /// <summary>
    ///     A snapshot store whose latest snapshots are fixed and whose allocation rows belong to <see cref="RunA" />;
    ///     any other run has none. Records each allocation read.
    /// </summary>
    private sealed class AllocationSnapshotStore(IReadOnlyList<RankingSnapshot> snapshots) : IRankingSnapshotStore
    {
        public Dictionary<int, StorageAllocation> Allocations { get; } = [];

        public List<Guid> AllocationRunIds { get; } = [];

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots2,
            IReadOnlyDictionary<int, StorageAllocation> allocations,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<int, StorageAllocation>> GetAllocationsAsync(
            Guid runId,
            CancellationToken cancellationToken = default)
        {
            AllocationRunIds.Add(runId);

            return Task.FromResult<IReadOnlyDictionary<int, StorageAllocation>>(runId == RunA
                ? new Dictionary<int, StorageAllocation>(Allocations)
                : new Dictionary<int, StorageAllocation>());
        }

        public Task SaveAsync(
            Guid runId,
            IReadOnlyList<RankingSnapshot> snapshots2,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RankingSnapshot>> GetLatestAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshots);

        public Task<RankingSnapshot?> GetLatestForMovieAsync(
            int tmdbId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>Returns a fixed measurement set and counts how often it was asked to measure.</summary>
    private sealed class CountingVolumeMeasurementService(StorageVolumeMeasurementSet set)
        : IStorageVolumeMeasurementService
    {
        public StorageVolumeMeasurementSet Set { get; set; } = set;

        public int Calls { get; private set; }

        /// <summary>Runs during each measurement, to change state while the volumes are being measured.</summary>
        public Action? OnMeasure { get; set; }

        public Task<StorageVolumeMeasurementSet> MeasureAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            OnMeasure?.Invoke();

            return Task.FromResult(Set);
        }
    }

    private sealed record SelectorCall(
        IReadOnlyList<RankingSnapshot> Candidates,
        long CurrentFreeBytes,
        long FreeSpaceBufferBytes);

    /// <summary>Records every call, one per available volume group, and selects nothing.</summary>
    private sealed class MultiRecordingSelector : IStorageRecommendationSelector
    {
        public List<SelectorCall> Calls { get; } = [];

        public StorageRecommendationSet Select(
            IReadOnlyList<RankingSnapshot> candidates,
            long currentFreeBytes,
            long freeSpaceBufferBytes,
            DateTimeOffset generatedAtUtc)
        {
            Calls.Add(new([.. candidates], currentFreeBytes, freeSpaceBufferBytes));

            return new()
            {
                GeneratedAtUtc = generatedAtUtc,
                CurrentFreeBytes = currentFreeBytes,
                FreeSpaceBufferBytes = freeSpaceBufferBytes,
                Items = [],
            };
        }
    }
}
