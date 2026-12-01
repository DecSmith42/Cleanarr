using Cleanarr.Domain.Automation;

namespace Cleanarr.Domain.Tests.Automation;

public sealed class AutomationPlannerTests
{
    private const long FiftyTiB = AutomationLimits.MaximumBytesPerRun;

    // A target no test's cumulative bytes reach unless it says so.
    private const long FarTarget = 1_000_000;

    private static AutomationLimits Limits(int items = 20, long? bytes = 1_000_000) =>
        new() { MaxItemsPerRun = items, MaxBytesPerRun = bytes };

    private static AutomationPlanCandidate<MoviePlanKey> Movie(int id, long bytes, double score = 0) =>
        new(new(id, id + 1000), bytes, score);

    private static AutomationPlanCandidate<MoviePlanKey>[] Movies(params long[] bytes) =>
        bytes.Select((b, i) => Movie(i + 1, b, 100 - i)).ToArray();

    private static AutomationPlan<MoviePlanKey> Plan(
        IReadOnlyList<AutomationPlanCandidate<MoviePlanKey>> candidates,
        AutomationLimits limits,
        long target = FarTarget,
        long measured = 0) =>
        AutomationPlanner.Plan(candidates, limits, target, measured);

    [Fact]
    public void Plan_KeepsPreviewOrderWithPositionsAndCumulativeBytes()
    {
        var candidates = Movies(10, 20, 30);

        var plan = Plan(candidates, Limits());

        Assert.Equal(AutomationStopReason.PlanExhausted, plan.EndReason);
        Assert.Equal([0, 1, 2], plan.Items.Select(i => i.Position));
        Assert.Equal(candidates.Select(c => c.Key), plan.Items.Select(i => i.Key));
        Assert.Equal([10L, 20L, 30L], plan.Items.Select(i => i.ExpectedBytes));
        Assert.Equal([10L, 30L, 60L], plan.Items.Select(i => i.CumulativeExpectedBytes));
        Assert.Equal([100d, 99d, 98d], plan.Items.Select(i => i.Score));
    }

    [Fact]
    public void Plan_ReturnsAStrictPrefixOfTheCandidates()
    {
        var candidates = Movies(10, 20, 30, 40, 50);

        var plan = Plan(candidates, Limits(items: 3));

        Assert.Equal(candidates.Take(3).Select(c => c.Key), plan.Items.Select(i => i.Key));
    }

    [Fact]
    public void Plan_MoreCandidatesThanMaxItems_StopsWithMaxItemsReached()
    {
        var plan = Plan(Movies(10, 10, 10), Limits(items: 2));

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(AutomationStopReason.MaxItemsReached, plan.EndReason);
    }

    [Fact]
    public void Plan_ExactlyMaxItemsCandidates_IsExhaustedNotMaxItemsReached()
    {
        var plan = Plan(Movies(10, 10), Limits(items: 2));

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(AutomationStopReason.PlanExhausted, plan.EndReason);
    }

    [Fact]
    public void Plan_DefaultLimitsStyleSingleItem_TakesOnlyTheFirst()
    {
        var plan = Plan(Movies(10, 10, 10), Limits(items: 1));

        Assert.Equal([0], plan.Items.Select(i => i.Position));
        Assert.Equal(AutomationStopReason.MaxItemsReached, plan.EndReason);
    }

    [Fact]
    public void Plan_StopsAtFirstItemOverTheByteCap_NeverSkippingToALaterSmallerItem()
    {
        var plan = Plan(Movies(40, 70, 10), Limits(bytes: 100));

        Assert.Equal([1], plan.Items.Select(i => i.Key.RadarrId));
        Assert.Equal(AutomationStopReason.MaxBytesReached, plan.EndReason);
    }

    [Fact]
    public void Plan_FirstItemOverTheByteCap_GivesAnEmptyPlan()
    {
        var plan = Plan(Movies(101, 1), Limits(bytes: 100));

        Assert.Empty(plan.Items);
        Assert.Equal(AutomationStopReason.MaxBytesReached, plan.EndReason);
    }

    [Fact]
    public void Plan_ItemExactlyReachingTheByteCap_IsIncluded()
    {
        var plan = Plan(Movies(40, 60), Limits(bytes: 100));

        Assert.Equal([40L, 100L], plan.Items.Select(i => i.CumulativeExpectedBytes));
        Assert.Equal(AutomationStopReason.PlanExhausted, plan.EndReason);
    }

    [Fact]
    public void Plan_ItemExactlyReachingTheByteCapFollowedByAnother_StopsWithMaxBytesReached()
    {
        var plan = Plan(Movies(40, 60, 1), Limits(bytes: 100));

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(AutomationStopReason.MaxBytesReached, plan.EndReason);
    }

    [Fact]
    public void Plan_ZeroByteItems_AreAllowed()
    {
        var plan = Plan(Movies(0, 0), Limits(bytes: 100));

        Assert.Equal([0L, 0L], plan.Items.Select(i => i.CumulativeExpectedBytes));
        Assert.Equal(AutomationStopReason.PlanExhausted, plan.EndReason);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 0)]
    [InlineData(0, 0)]
    [InlineData(-1, 5)]
    [InlineData(5, -1)]
    public void Plan_IncompleteMovieKey_EndsThePlanBeforeIt(int radarrId, int tmdbId)
    {
        AutomationPlanCandidate<MoviePlanKey>[] candidates =
        [
            Movie(1, 10),
            new(new(radarrId, tmdbId), 10, 0),
            Movie(3, 10),
        ];

        var plan = Plan(candidates, Limits());

        Assert.Equal([1], plan.Items.Select(i => i.Key.RadarrId));
        Assert.Equal(AutomationStopReason.PlanIncomplete, plan.EndReason);
    }

    [Fact]
    public void Plan_IncompleteFirstItem_GivesAnEmptyPlan()
    {
        AutomationPlanCandidate<MoviePlanKey>[] candidates = [new(new(0, 5), 10, 0), Movie(2, 10)];

        var plan = Plan(candidates, Limits());

        Assert.Empty(plan.Items);
        Assert.Equal(AutomationStopReason.PlanIncomplete, plan.EndReason);
    }

    [Theory]
    [InlineData(0, 10, 20)]
    [InlineData(0, null, 20)]
    [InlineData(5, null, null)]
    [InlineData(5, 0, 0)]
    [InlineData(5, 0, null)]
    [InlineData(5, null, 0)]
    [InlineData(5, -1, -1)]
    public void Plan_IncompleteSeriesKey_EndsThePlanBeforeIt(int sonarrId, int? tvdbId, int? tmdbId)
    {
        AutomationPlanCandidate<SeriesPlanKey>[] candidates =
        [
            new(new(1, 10, 20), 10, 0),
            new(new(sonarrId, tvdbId, tmdbId), 10, 0),
            new(new(3, 10, 20), 10, 0),
        ];

        var plan = AutomationPlanner.Plan(candidates, Limits(), FarTarget, 0);

        Assert.Equal([1], plan.Items.Select(i => i.Key.SonarrId));
        Assert.Equal(AutomationStopReason.PlanIncomplete, plan.EndReason);
    }

    [Theory]
    [InlineData(10, null)]
    [InlineData(null, 20)]
    [InlineData(10, 20)]
    [InlineData(10, 0)]
    [InlineData(0, 20)]
    public void Plan_CompleteSeriesKey_IsIncluded(int? tvdbId, int? tmdbId)
    {
        AutomationPlanCandidate<SeriesPlanKey>[] candidates = [new(new(7, tvdbId, tmdbId), 10, 0)];

        var plan = AutomationPlanner.Plan(candidates, Limits(), FarTarget, 0);

        Assert.Equal([7], plan.Items.Select(i => i.Key.SonarrId));
        Assert.Equal(AutomationStopReason.PlanExhausted, plan.EndReason);
    }

    [Fact]
    public void Plan_NegativeExpectedBytes_EndsThePlanAsIncomplete()
    {
        var plan = Plan(Movies(10, -1, 10), Limits());

        Assert.Single(plan.Items);
        Assert.Equal(AutomationStopReason.PlanIncomplete, plan.EndReason);
    }

    [Fact]
    public void Plan_ExcludesItemsOnceTheProjectedTargetIsMet()
    {
        // 50 free + 30 + 30 = 110 before the third item, which is past the 100 target.
        var plan = Plan(Movies(30, 30, 30), Limits(), target: 100, measured: 50);

        Assert.Equal([30L, 60L], plan.Items.Select(i => i.CumulativeExpectedBytes));
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_TargetMetExactlyBeforeTheNextItem_EndsWithTargetProjected()
    {
        var plan = Plan(Movies(30, 20, 30), Limits(), target: 100, measured: 50);

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_TargetOneByteShort_KeepsGoing()
    {
        // 50 + 30 + 19 = 99 is one byte short, so the third item is still planned and then meets the target.
        var plan = Plan(Movies(30, 19, 30), Limits(), target: 100, measured: 50);

        Assert.Equal(3, plan.Items.Count);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);

        var short2 = Plan(Movies(30, 19), Limits(), target: 100, measured: 50);

        Assert.Equal(2, short2.Items.Count);
        Assert.Equal(AutomationStopReason.PlanExhausted, short2.EndReason);
    }

    [Fact]
    public void Plan_LastItemBringsTheProjectionToTheTarget_EndsWithTargetProjected()
    {
        var plan = Plan(Movies(30, 20), Limits(), target: 100, measured: 50);

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_LastItemFillsTheItemLimitAndReachesTheTarget_EndsWithTargetProjected()
    {
        var plan = Plan(Movies(50, 50), Limits(items: 1), target: 100, measured: 50);

        Assert.Single(plan.Items);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_MeasuredFreeAlreadyAtTarget_GivesAnEmptyTargetProjectedPlan()
    {
        var plan = Plan(Movies(10, 10), Limits(), target: 100, measured: 100);

        Assert.Empty(plan.Items);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_MeasuredFreeAboveTargetWithNoCandidates_GivesAnEmptyTargetProjectedPlan()
    {
        var plan = Plan([], Limits(), target: 100, measured: 500);

        Assert.Empty(plan.Items);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_TargetAlreadyMetBeatsAnIncompleteFirstItem()
    {
        AutomationPlanCandidate<MoviePlanKey>[] candidates = [new(new(0, 0), 10, 0)];

        var plan = Plan(candidates, Limits(), target: 100, measured: 100);

        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_NoCandidatesAndTargetNotMet_IsEmptyAndExhausted()
    {
        var plan = Plan([], Limits(), target: 100, measured: 10);

        Assert.Empty(plan.Items);
        Assert.Equal(AutomationStopReason.PlanExhausted, plan.EndReason);
    }

    [Fact]
    public void Plan_AllCandidatesFitAndTargetNotMet_IsExhausted()
    {
        var plan = Plan(Movies(10, 10), Limits(), target: 100, measured: 10);

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal(AutomationStopReason.PlanExhausted, plan.EndReason);
    }

    [Fact]
    public void Plan_MeasuredFreeNearMaxValue_SaturatesInsteadOfOverflowing()
    {
        // Without saturation the sum wraps negative and the target looks unmet.
        var plan = Plan(Movies(1000), Limits(), target: long.MaxValue, measured: long.MaxValue - 10);

        Assert.Single(plan.Items);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_MeasuredFreeAtMaxValueWithMoreCandidates_EndsBeforeTheNextItem()
    {
        var plan = Plan(Movies(1000, 1000), Limits(), target: long.MaxValue, measured: long.MaxValue);

        Assert.Empty(plan.Items);
        Assert.Equal(AutomationStopReason.TargetProjected, plan.EndReason);
    }

    [Fact]
    public void Plan_ExpectedBytesNearMaxValue_IsOverTheCapRatherThanOverflowing()
    {
        var plan = Plan(Movies(long.MaxValue), Limits(bytes: FiftyTiB), measured: long.MaxValue - 1, target: long.MaxValue);

        Assert.Empty(plan.Items);
        Assert.Equal(AutomationStopReason.MaxBytesReached, plan.EndReason);
    }

    [Fact]
    public void Plan_CumulativeBytesThatWouldWrapNegative_AreStillOverTheCap()
    {
        // 1 + long.MaxValue wraps negative without saturation, which would slip under the cap.
        var plan = Plan(Movies(1, long.MaxValue), Limits(bytes: FiftyTiB), target: long.MaxValue, measured: 0);

        Assert.Single(plan.Items);
        Assert.Equal(AutomationStopReason.MaxBytesReached, plan.EndReason);
    }

    [Fact]
    public void Plan_IsDeterministic()
    {
        var candidates = Movies(10, 20, 30, 40);
        var limits = Limits(items: 3, bytes: 80);

        var first = Plan(candidates, limits, target: 200, measured: 5);
        var second = Plan(candidates, limits, target: 200, measured: 5);

        Assert.Equal(first.Items, second.Items);
        Assert.Equal(first.EndReason, second.EndReason);
    }

    [Fact]
    public void Plan_DoesNotMutateItsInputs()
    {
        var candidates = Movies(10, 20);
        var snapshot = candidates.ToArray();

        Plan(candidates, Limits());

        Assert.Equal(snapshot, candidates);
    }

    [Fact]
    public void Plan_MissingByteLimit_Throws() =>
        Assert.Throws<ArgumentException>(() => Plan(Movies(10), Limits(bytes: null)));

    [Fact]
    public void Plan_DefaultLimits_ThrowBecauseTheyHaveNoByteLimit() =>
        Assert.Throws<ArgumentException>(() => Plan(Movies(10), AutomationLimits.Default));

    [Fact]
    public void Plan_InvalidLimits_Throw() =>
        Assert.Throws<ArgumentException>(() => Plan(Movies(10), Limits(items: 21)));

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Plan_NonPositiveTarget_Throws(long target) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Plan(Movies(10), Limits(), target));

    [Fact]
    public void Plan_NegativeMeasuredBytes_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Plan(Movies(10), Limits(), measured: -1));

    [Fact]
    public void Plan_NullCandidates_Throws() =>
        Assert.Throws<ArgumentNullException>(() => Plan(null!, Limits()));

    [Fact]
    public void Plan_NullLimits_Throws() =>
        Assert.Throws<ArgumentNullException>(() => Plan(Movies(10), null!));

    [Fact]
    public void MoviePlanKey_IsCompleteOnlyWithBothIdsAboveZero()
    {
        Assert.True(new MoviePlanKey(1, 1).IsComplete);
        Assert.False(new MoviePlanKey(0, 1).IsComplete);
        Assert.False(new MoviePlanKey(1, 0).IsComplete);
        Assert.False(new MoviePlanKey(-1, -1).IsComplete);
    }

    [Fact]
    public void SeriesPlanKey_IsCompleteWithASonarrIdAndAtLeastOneIdentity()
    {
        Assert.True(new SeriesPlanKey(1, 5, null).IsComplete);
        Assert.True(new SeriesPlanKey(1, null, 5).IsComplete);
        Assert.True(new SeriesPlanKey(1, 5, 5).IsComplete);
        Assert.False(new SeriesPlanKey(1, null, null).IsComplete);
        Assert.False(new SeriesPlanKey(1, 0, 0).IsComplete);
        Assert.False(new SeriesPlanKey(0, 5, 5).IsComplete);
    }
}
