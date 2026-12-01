using Cleanarr.Domain.Eligibility;
using Cleanarr.Domain.Protection;
using Cleanarr.Domain.Ranking;
using Cleanarr.Domain.Recommendations;
using Cleanarr.Domain.Scoring;
using Cleanarr.Domain.Storage;

namespace Cleanarr.Domain.Tests.Recommendations;

public sealed class MultiVolumeRecommendationPlannerTests
{
    private const long Gb = 1_000_000_000L;

    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Freshness = TimeSpan.FromHours(1);

    private static readonly Guid RunId = new("00000000-0000-0000-0000-000000000001");

    private readonly List<(IReadOnlyList<Candidate> Items, StorageVolumeGroup Group)> _calls = [];

    private readonly StorageRecommendationSelector _selector = new();

    /// <summary>A movie snapshot and its stored allocation. Titles are keyed by TMDb ID in each test.</summary>
    private sealed record Candidate(RankingSnapshot Snapshot, StorageAllocation Allocation)
    {
        public int Id => Snapshot.Movie.TmdbId;
    }

    private static StorageVolumeName Name(string value) =>
        StorageVolumeName.Create(value);

    private static StorageVolumeName[] Names(params string[] values) =>
        [.. values.Select(Name)];

    private static ScoreBreakdown Breakdown(double normalizedValue) =>
        new()
        {
            Contributions =
            [
                new()
                {
                    RuleId = "test-rule",
                    DisplayName = "Test rule",
                    NormalizedValue = normalizedValue,
                    Weight = 1d,
                    Explanation = "Test.",
                },
            ],
            PolicyVersion = 1,
            CalculatedAtUtc = Now,
        };

    private static RankingSnapshot Snapshot(
        int tmdbId,
        double score,
        long reclaimableBytes,
        EligibilityResult? eligibility = null,
        ProtectionResult? protection = null) =>
        new()
        {
            RunId = RunId,
            Movie = new()
            {
                TmdbId = tmdbId,
            },
            Eligibility = eligibility ?? EligibilityResult.Eligible(),
            Protection = protection ?? ProtectionResult.NotProtected(),
            Score = Breakdown(score),
            ReclaimableBytes = reclaimableBytes,
            LastWatchedUtc = null,
            DistinctViewersInLookback = 0,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>(),
            PolicyVersion = 1,
            CalculatedAtUtc = Now,
        };

    private static Candidate On(string volume, int tmdbId, double score, long reclaimableBytes) =>
        new(Snapshot(tmdbId, score, reclaimableBytes), StorageAllocation.Allocated(Name(volume)));

    private static Candidate NotOn(StorageAllocationCode code, int tmdbId, double score, long reclaimableBytes) =>
        new(Snapshot(tmdbId, score, reclaimableBytes), StorageAllocation.NotAllocated(code));

    private static ProtectionResult Protected() =>
        ProtectionResult.Protect(new ProtectionFinding
        {
            Reason = ProtectionReason.Manual,
            Explanation = "Manually protected.",
        });

    private static StorageVolumeMeasurementEntry Available(
        string name,
        string identity,
        long free,
        long total,
        DateTimeOffset? asOf = null) =>
        new()
        {
            Name = Name(name),
            Status = StorageVolumeStatus.Available,
            FreeBytes = free,
            TotalBytes = total,
            AsOfUtc = asOf ?? Now,
            Identity = identity,
        };

    private static StorageVolumeMeasurementEntry Withheld(
        string name,
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category,
        string? identity = null) =>
        new()
        {
            Name = Name(name),
            Status = status,
            FailureCategory = category,
            Identity = identity,
        };

    private VolumePlan<Candidate, StorageRecommendationSet> Plan(
        StorageVolumeMeasurementSet measurements,
        IReadOnlyCollection<StorageVolumeName> libraryVolumes,
        IReadOnlyList<Candidate> candidates,
        long buffer,
        TimeSpan? freshness = null,
        DateTimeOffset? now = null) =>
        MultiVolumeRecommendationPlanner.Plan(measurements,
            libraryVolumes,
            candidates,
            candidate => candidate.Allocation,
            candidate => candidate.Snapshot.IsRankable,
            freshness ?? Freshness,
            now ?? Now,
            (items, group) =>
            {
                _calls.Add((items, group));

                return _selector.Select([.. items.Select(item => item.Snapshot)], group.FreeBytes, buffer, Now);
            });

    private static int[] SelectedIds(VolumeGroupPlan<StorageRecommendationSet> entry) =>
        [.. entry.Set!.Items.Select(item => item.Movie.TmdbId)];

    private static (int Id, StorageAllocationCode Code)[] UnallocatedOf(
        VolumePlan<Candidate, StorageRecommendationSet> plan) =>
        [.. plan.Unallocated.Select(entry => (entry.Item.Id, entry.Code))];

    // --- Section 10 worked example ----------------------------------------------------------

    [Fact]
    public void WorkedExample_FromSection10()
    {
        // 1 = Sample Film A, 2 = Sample Film B, 3 = Sample Film C, 4 = Sample Film D, 5 = Sample Film E.
        var filmE = NotOn(StorageAllocationCode.Unmapped, 5, 0.95, 80 * Gb);
        var filmA = On("disk_a", 1, 0.90, 60 * Gb);
        var filmB = On("disk_b", 2, 0.85, 50 * Gb);
        var filmC = On("disk_a", 3, 0.80, 300 * Gb);
        var filmD = On("disk_a", 4, 0.70, 200 * Gb);

        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100 * Gb, 1_000 * Gb),
            Available("disk_b", "dev:8:2", 900 * Gb, 2_000 * Gb),
        ]);

        var plan = Plan(measurements, Names("disk_a", "disk_b"), [filmE, filmA, filmB, filmC, filmD], 500 * Gb);

        Assert.Collection(plan.Groups,
            diskA =>
            {
                Assert.Equal("disk_a", diskA.GroupName);
                Assert.Equal([Name("disk_a")], diskA.Members);
                Assert.Equal(StorageVolumeStatus.Available, diskA.Status);
                Assert.Null(diskA.FailureCategory);
                Assert.Equal(100 * Gb, diskA.FreeBytes);
                Assert.Equal(1_000 * Gb, diskA.TotalBytes);
                Assert.Equal(Now, diskA.AsOfUtc);
                Assert.Equal([1, 3, 4], SelectedIds(diskA));

                Assert.Equal([60 * Gb, 360 * Gb, 560 * Gb],
                    diskA.Set!.Items.Select(item => item.CumulativeReclaimedBytes));

                Assert.Equal(100 * Gb, diskA.Set.CurrentFreeBytes);
                Assert.True(diskA.Set.MeetsBuffer);
            },
            diskB =>
            {
                Assert.Equal("disk_b", diskB.GroupName);
                Assert.Equal(StorageVolumeStatus.Available, diskB.Status);
                Assert.Empty(diskB.Set!.Items);
                Assert.Equal(900 * Gb, diskB.Set.CurrentFreeBytes);
                Assert.True(diskB.Set.MeetsBuffer);
            });

        Assert.Equal([(5, StorageAllocationCode.Unmapped)], UnallocatedOf(plan));
        Assert.DoesNotContain(plan.Groups, entry => entry.Set!.Items.Any(item => item.Movie.TmdbId == 5));
        Assert.Equal(2, _calls.Count);
    }

    // --- Group membership -------------------------------------------------------------------

    [Fact]
    public void EachGroup_SelectsOnlyItemsAllocatedToItsOwnMembers()
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 0, 1_000),
            Available("disk_b", "dev:8:2", 0, 2_000),
        ]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b"),
            [On("disk_b", 1, 0.9, 10), On("disk_a", 2, 0.8, 10), On("disk_b", 3, 0.7, 10), On("disk_a", 4, 0.6, 10)],
            10_000);

        Assert.Collection(_calls,
            call =>
            {
                Assert.Equal("disk_a", call.Group.Name);
                Assert.Equal([2, 4], call.Items.Select(item => item.Id));
            },
            call =>
            {
                Assert.Equal("disk_b", call.Group.Name);
                Assert.Equal([1, 3], call.Items.Select(item => item.Id));
            });

        Assert.Equal([2, 4], SelectedIds(plan.Groups[0]));
        Assert.Equal([1, 3], SelectedIds(plan.Groups[1]));
        Assert.Empty(plan.Unallocated);
    }

    [Fact]
    public void MergedGroup_SelectsOnceOverTheUnion_AgainstOneFreeFigure()
    {
        // disk_b reports different figures, taken a moment later; the group uses disk_a's (section 6.5).
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100 * Gb, 1_000 * Gb),
            Available("disk_b", "dev:8:1", 300 * Gb, 5_000 * Gb),
        ]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b"),
            [On("disk_a", 1, 0.9, 200 * Gb), On("disk_b", 2, 0.8, 200 * Gb), On("disk_a", 3, 0.7, 200 * Gb)],
            500 * Gb);

        var call = Assert.Single(_calls);
        Assert.Equal("disk_a + disk_b", call.Group.Name);
        Assert.Equal(100 * Gb, call.Group.FreeBytes);
        Assert.Equal([1, 2, 3], call.Items.Select(item => item.Id));

        var entry = Assert.Single(plan.Groups);
        Assert.Equal("disk_a + disk_b", entry.GroupName);
        Assert.Equal(Names("disk_a", "disk_b"), entry.Members);
        Assert.Equal(StorageVolumeStatus.Available, entry.Status);
        Assert.Equal(100 * Gb, entry.FreeBytes);
        Assert.Equal(1_000 * Gb, entry.TotalBytes);
        Assert.Equal(100 * Gb, entry.Set!.CurrentFreeBytes);

        // Deficit 400 GB against the one free figure: 200 + 200 = 400 meets it, so item 3 is not needed.
        Assert.Equal([1, 2], SelectedIds(entry));
        Assert.Empty(plan.Unallocated);
    }

    [Fact]
    public void MergedGroup_WithOneMappedMember_IsKept_AndCountsOnlyThisLibraryItems()
    {
        // disk_b is on the same filesystem as disk_a but only another library maps it.
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 0, 1_000),
            Available("disk_b", "dev:8:1", 0, 1_000),
        ]);

        var plan = Plan(measurements, Names("disk_a"), [On("disk_a", 1, 0.9, 10)], 10_000);

        var entry = Assert.Single(plan.Groups);
        Assert.Equal("disk_a + disk_b", entry.GroupName);
        Assert.Equal([1], SelectedIds(entry));
        Assert.Single(_calls);
    }

    // --- Withheld volumes -------------------------------------------------------------------

    [Theory]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed)]
    [InlineData(StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut)]
    [InlineData(StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady)]
    [InlineData(StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotMounted)]
    [InlineData(StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid)]
    [InlineData(StorageVolumeStatus.IdentityUnknown, StorageVolumeFailureCategory.IdentityUnknown)]
    public void MappedVolumeNotAvailable_IsItsOwnWithheldEntry_AndSiblingSelectsFromItsOwnItemsOnly(
        StorageVolumeStatus status,
        StorageVolumeFailureCategory category)
    {
        // disk_a and disk_b are physically the same disk; disk_a could not be compared, so it forms no group.
        var measurements = new StorageVolumeMeasurementSet(
        [
            Withheld("disk_a", status, category, "dev:8:1"),
            Available("disk_b", "dev:8:1", 0, 1_000),
        ]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b"),
            [On("disk_a", 1, 0.99, 10), On("disk_b", 2, 0.5, 10)],
            10_000);

        Assert.Collection(plan.Groups,
            diskA =>
            {
                Assert.Equal("disk_a", diskA.GroupName);
                Assert.Equal([Name("disk_a")], diskA.Members);
                Assert.Equal(status, diskA.Status);
                Assert.Equal(category, diskA.FailureCategory);
                Assert.Null(diskA.Set);
                Assert.False(diskA.IdenticalFiguresWarning);
            },
            diskB =>
            {
                Assert.Equal("disk_b", diskB.GroupName);
                Assert.Equal([Name("disk_b")], diskB.Members);
                Assert.Equal(StorageVolumeStatus.Available, diskB.Status);
                Assert.Equal([2], SelectedIds(diskB));
            });

        var call = Assert.Single(_calls);
        Assert.Equal("disk_b", call.Group.Name);
        Assert.Equal([2], call.Items.Select(item => item.Id));
        Assert.Equal([(1, StorageAllocationCode.Allocated)], UnallocatedOf(plan));
    }

    [Fact]
    public void WithheldVolumeEntry_CarriesTheVolumeFigures()
    {
        var asOf = Now.AddMinutes(-5);

        var measurements = new StorageVolumeMeasurementSet(
        [
            Withheld("disk_a", StorageVolumeStatus.Invalid, StorageVolumeFailureCategory.Invalid) with
            {
                FreeBytes = 2_000,
                TotalBytes = 1_000,
                AsOfUtc = asOf,
            },
        ]);

        var plan = Plan(measurements, Names("disk_a"), [], 10_000);

        var entry = Assert.Single(plan.Groups);
        Assert.Equal(2_000, entry.FreeBytes);
        Assert.Equal(1_000, entry.TotalBytes);
        Assert.Equal(asOf, entry.AsOfUtc);
        Assert.Null(entry.Set);
        Assert.Empty(_calls);
    }

    [Fact]
    public void StaleGroup_IsWithheldAsStale_AndItsItemsAreOnAWithheldVolume()
    {
        var asOf = Now - Freshness - TimeSpan.FromSeconds(1);

        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100, 1_000, asOf),
            Available("disk_b", "dev:8:1", 100, 1_000, asOf),
            Available("disk_c", "dev:8:2", 0, 1_000),
        ]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b", "disk_c"),
            [On("disk_a", 1, 0.99, 10), On("disk_c", 2, 0.5, 10), On("disk_b", 3, 0.9, 10)],
            10_000);

        Assert.Collection(plan.Groups,
            stale =>
            {
                Assert.Equal("disk_a + disk_b", stale.GroupName);
                Assert.Equal(Names("disk_a", "disk_b"), stale.Members);
                Assert.Equal(StorageVolumeStatus.Stale, stale.Status);
                Assert.Equal(StorageVolumeFailureCategory.Stale, stale.FailureCategory);
                Assert.Equal(100, stale.FreeBytes);
                Assert.Equal(1_000, stale.TotalBytes);
                Assert.Equal(asOf, stale.AsOfUtc);
                Assert.Null(stale.Set);
            },
            diskC => Assert.Equal([2], SelectedIds(diskC)));

        var call = Assert.Single(_calls);
        Assert.Equal("disk_c", call.Group.Name);

        Assert.Equal([(1, StorageAllocationCode.Allocated), (3, StorageAllocationCode.Allocated)],
            UnallocatedOf(plan));
    }

    [Fact]
    public void FutureDatedGroup_IsWithheldAsInvalid_AndItsItemsAreOnAWithheldVolume()
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100, 1_000, Now.AddSeconds(1)),
        ]);

        var plan = Plan(measurements, Names("disk_a"), [On("disk_a", 1, 0.9, 10)], 10_000);

        var entry = Assert.Single(plan.Groups);
        Assert.Equal("disk_a", entry.GroupName);
        Assert.Equal(StorageVolumeStatus.Invalid, entry.Status);
        Assert.Equal(StorageVolumeFailureCategory.Invalid, entry.FailureCategory);
        Assert.Equal(Now.AddSeconds(1), entry.AsOfUtc);
        Assert.Null(entry.Set);
        Assert.Empty(_calls);
        Assert.Equal([(1, StorageAllocationCode.Allocated)], UnallocatedOf(plan));
    }

    [Fact]
    public void GroupAgedExactlyAtTheThreshold_IsFresh()
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 0, 1_000, Now - Freshness),
        ]);

        var plan = Plan(measurements, Names("disk_a"), [On("disk_a", 1, 0.9, 10)], 10_000);

        var entry = Assert.Single(plan.Groups);
        Assert.Equal(StorageVolumeStatus.Available, entry.Status);
        Assert.Equal([1], SelectedIds(entry));
        Assert.Empty(plan.Unallocated);
    }

    [Fact]
    public void GroupMeasuredExactlyNow_IsFresh()
    {
        var measurements = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 0, 1_000, Now)]);

        var plan = Plan(measurements, Names("disk_a"), [On("disk_a", 1, 0.9, 10)], 10_000);

        Assert.Equal(StorageVolumeStatus.Available, Assert.Single(plan.Groups).Status);
        Assert.Single(_calls);
    }

    // --- Library scope ----------------------------------------------------------------------

    [Fact]
    public void GroupsAndVolumesTheLibraryDoesNotMap_AreOmitted()
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 0, 1_000),
            Available("disk_c", "dev:8:3", 0, 3_000),
            Withheld("disk_d", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
            Available("disk_e", "dev:8:5", 0, 5_000, Now - Freshness - TimeSpan.FromSeconds(1)),
        ]);

        var plan = Plan(measurements, Names("disk_a"), [On("disk_a", 1, 0.9, 10)], 10_000);

        var entry = Assert.Single(plan.Groups);
        Assert.Equal("disk_a", entry.GroupName);

        var call = Assert.Single(_calls);
        Assert.Equal("disk_a", call.Group.Name);
    }

    [Fact]
    public void ItemAllocatedToAMappedVolumeMissingFromTheSet_IsListedAsOnAWithheldVolume()
    {
        var measurements = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 0, 1_000)]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b"),
            [On("disk_b", 1, 0.99, 10), On("disk_a", 2, 0.5, 10)],
            10_000);

        Assert.Equal([2], SelectedIds(Assert.Single(plan.Groups)));
        Assert.Equal([(1, StorageAllocationCode.Allocated)], UnallocatedOf(plan));
    }

    // --- Unallocated and non-rankable items -------------------------------------------------

    [Theory]
    [InlineData(StorageAllocationCode.PathMissing)]
    [InlineData(StorageAllocationCode.PathInvalid)]
    [InlineData(StorageAllocationCode.Unmapped)]
    [InlineData(StorageAllocationCode.Inconsistent)]
    public void UnallocatedItem_IsNeverSelected_EvenWithTheTopScore(StorageAllocationCode code)
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 0, 1_000),
            Available("disk_b", "dev:8:2", 0, 2_000),
        ]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b"),
            [NotOn(code, 1, 1.0, 1_000_000), On("disk_a", 2, 0.1, 10), On("disk_b", 3, 0.1, 10)],
            10_000);

        Assert.All(_calls, call => Assert.DoesNotContain(call.Items, item => item.Id == 1));
        Assert.All(plan.Groups, entry => Assert.DoesNotContain(1, SelectedIds(entry)));
        Assert.Equal([(1, code)], UnallocatedOf(plan));
    }

    [Fact]
    public void NonRankableItems_AreNeverListed_OrSelected()
    {
        var ineligible = EligibilityResult.Ineligible(new EligibilityFinding
        {
            Reason = EligibilityReason.NoFile,
            Explanation = "No file.",
        });

        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 0, 1_000),
            Withheld("disk_b", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
        ]);

        Candidate[] candidates =
        [
            new(Snapshot(1, 0.99, 10, protection: Protected()), StorageAllocation.NotAllocated(
                StorageAllocationCode.Unmapped)),
            new(Snapshot(2, 0.98, 10, protection: Protected()), StorageAllocation.Allocated(Name("disk_b"))),
            new(Snapshot(3, 0.97, 10, ineligible), StorageAllocation.Allocated(Name("disk_a"))),
            On("disk_a", 4, 0.5, 10),
        ];

        var plan = Plan(measurements, Names("disk_a", "disk_b"), candidates, 10_000);

        Assert.Empty(plan.Unallocated);

        var diskA = plan.Groups.Single(entry => entry.GroupName == "disk_a");
        Assert.Equal([4], SelectedIds(diskA));
    }

    [Fact]
    public void BufferAlreadyMet_GivesEmptySets_AndCallsTheSelectorOncePerAvailableGroup()
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 600 * Gb, 1_000 * Gb),
            Available("disk_b", "dev:8:2", 500 * Gb, 2_000 * Gb),
        ]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b"),
            [On("disk_a", 1, 0.9, 10 * Gb), On("disk_b", 2, 0.9, 10 * Gb)],
            500 * Gb);

        Assert.Equal(2, plan.Groups.Count);

        Assert.All(plan.Groups, entry =>
        {
            Assert.Empty(entry.Set!.Items);
            Assert.True(entry.Set.MeetsBuffer);
        });

        Assert.Equal(2, _calls.Count);
        Assert.Empty(plan.Unallocated);
    }

    [Fact]
    public void CumulativeTotals_Saturate()
    {
        var measurements = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 0, 1_000)]);

        var plan = Plan(measurements,
            Names("disk_a"),
            [On("disk_a", 1, 0.9, long.MaxValue - 1), On("disk_a", 2, 0.8, long.MaxValue - 1)],
            long.MaxValue);

        var set = Assert.Single(plan.Groups).Set!;
        Assert.Equal([long.MaxValue - 1, long.MaxValue], set.Items.Select(item => item.CumulativeReclaimedBytes));
        Assert.Equal(long.MaxValue, set.ProjectedFreeBytes);
        Assert.True(set.MeetsBuffer);
    }

    // --- Ordering and selector calls --------------------------------------------------------

    [Fact]
    public void Entries_AreOrderedByGroupNameOrdinally()
    {
        // A space sorts before an underscore, so "disk_a + disk_c" comes before "disk_a_b".
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_b", "dev:8:2", 0, 2_000, Now - Freshness - TimeSpan.FromSeconds(1)),
            Withheld("disk_a_b", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.MeasurementFailed),
            Available("disk_c", "dev:8:1", 0, 1_000),
            Available("disk_a", "dev:8:1", 0, 1_000),
            Withheld("disk_0", StorageVolumeStatus.Unavailable, StorageVolumeFailureCategory.NotReady),
        ]);

        var plan = Plan(measurements, Names("disk_c", "disk_b", "disk_a_b", "disk_a", "disk_0"), [], 10_000);

        Assert.Equal(["disk_0", "disk_a + disk_c", "disk_a_b", "disk_b"],
            plan.Groups.Select(entry => entry.GroupName));
    }

    [Fact]
    public void Selector_IsCalledOncePerAvailableGroup_AndNeverForWithheldEntries()
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 0, 1_000),
            Available("disk_b", "dev:8:2", 0, 2_000, Now - Freshness - TimeSpan.FromSeconds(1)),
            Available("disk_c", "dev:8:3", 0, 3_000, Now.AddMinutes(1)),
            Withheld("disk_d", StorageVolumeStatus.Failed, StorageVolumeFailureCategory.TimedOut),
            Available("disk_e", "dev:8:5", 0, 5_000),
            Available("disk_f", "dev:8:5", 0, 5_000),
        ]);

        var plan = Plan(measurements,
            Names("disk_a", "disk_b", "disk_c", "disk_d", "disk_e", "disk_f"),
            [
                On("disk_a", 1, 0.9, 10), On("disk_b", 2, 0.9, 10), On("disk_c", 3, 0.9, 10),
                On("disk_d", 4, 0.9, 10), On("disk_e", 5, 0.9, 10), On("disk_f", 6, 0.9, 10),
            ],
            10_000);

        Assert.Equal(["disk_a", "disk_e + disk_f"], _calls.Select(call => call.Group.Name));

        Assert.Equal(
        [
            ("disk_a", StorageVolumeStatus.Available),
            ("disk_b", StorageVolumeStatus.Stale),
            ("disk_c", StorageVolumeStatus.Invalid),
            ("disk_d", StorageVolumeStatus.Failed),
            ("disk_e + disk_f", StorageVolumeStatus.Available),
        ],
            plan.Groups.Select(entry => (entry.GroupName, entry.Status)));

        Assert.Equal(
        [
            (2, StorageAllocationCode.Allocated),
            (3, StorageAllocationCode.Allocated),
            (4, StorageAllocationCode.Allocated),
        ],
            UnallocatedOf(plan));
    }

    [Fact]
    public void IdenticalFiguresWarning_IsCarriedFromTheGroup()
    {
        var measurements = new StorageVolumeMeasurementSet(
        [
            Available("disk_a", "dev:8:1", 100, 1_000),
            Available("disk_b", "dev:8:2", 100, 1_000),
        ]);

        var plan = Plan(measurements, Names("disk_a", "disk_b"), [], 10_000);

        Assert.All(plan.Groups, entry => Assert.True(entry.IdenticalFiguresWarning));
    }

    // --- Argument validation ----------------------------------------------------------------

    [Fact]
    public void NullAllocation_Throws()
    {
        var measurements = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 0, 1_000)]);

        var exception = Assert.Throws<ArgumentException>(() => MultiVolumeRecommendationPlanner.Plan(measurements,
            Names("disk_a"),
            [On("disk_a", 1, 0.9, 10)],
            _ => null!,
            _ => true,
            Freshness,
            Now,
            (items, group) =>
            {
                _calls.Add((items, group));

                return _selector.Select([.. items.Select(item => item.Snapshot)], group.FreeBytes, 10_000, Now);
            }));

        Assert.Equal("allocationOf", exception.ParamName);
        Assert.Empty(_calls);
    }

    [Fact]
    public void SelectorReturningNull_Throws()
    {
        var measurements = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 0, 1_000)]);

        Assert.Throws<InvalidOperationException>(() => MultiVolumeRecommendationPlanner.Plan(measurements,
            Names("disk_a"),
            [On("disk_a", 1, 0.9, 10)],
            candidate => candidate.Allocation,
            _ => true,
            Freshness,
            Now,
            (_, _) => (StorageRecommendationSet)null!));
    }

    [Fact]
    public void NullArguments_Throw()
    {
        var measurements = new StorageVolumeMeasurementSet([Available("disk_a", "dev:8:1", 0, 1_000)]);
        var volumes = Names("disk_a");
        Candidate[] candidates = [];
        Func<Candidate, StorageAllocation> allocationOf = candidate => candidate.Allocation;
        Func<Candidate, bool> isRankable = _ => true;
        Func<IReadOnlyList<Candidate>, StorageVolumeGroup, StorageRecommendationSet> select =
            (items, group) => _selector.Select([.. items.Select(item => item.Snapshot)], group.FreeBytes, 0, Now);

        Assert.Throws<ArgumentNullException>(() => PlanTyped(null!,
            volumes, candidates, allocationOf, isRankable, Freshness, Now, select));

        Assert.Throws<ArgumentNullException>(() => PlanTyped(measurements,
            null!, candidates, allocationOf, isRankable, Freshness, Now, select));

        Assert.Throws<ArgumentNullException>(() => PlanTyped(measurements,
            volumes, null!, allocationOf, isRankable, Freshness, Now, select));

        Assert.Throws<ArgumentNullException>(() => PlanTyped(measurements,
            volumes, candidates, null!, isRankable, Freshness, Now, select));

        Assert.Throws<ArgumentNullException>(() => PlanTyped(measurements,
            volumes, candidates, allocationOf, null!, Freshness, Now, select));

        Assert.Throws<ArgumentNullException>(() => PlanTyped(measurements,
            volumes, candidates, allocationOf, isRankable, Freshness, Now, null!));

        static VolumePlan<Candidate, StorageRecommendationSet> PlanTyped(
            StorageVolumeMeasurementSet measurements,
            IReadOnlyCollection<StorageVolumeName> libraryVolumes,
            IReadOnlyList<Candidate> candidates,
            Func<Candidate, StorageAllocation> allocationOf,
            Func<Candidate, bool> isRankable,
            TimeSpan freshnessThreshold,
            DateTimeOffset now,
            Func<IReadOnlyList<Candidate>, StorageVolumeGroup, StorageRecommendationSet> select) =>
            MultiVolumeRecommendationPlanner.Plan(measurements,
                libraryVolumes,
                candidates,
                allocationOf,
                isRankable,
                freshnessThreshold,
                now,
                select);
    }
}
