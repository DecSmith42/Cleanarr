using Cleanarr.Domain.Automation;

namespace Cleanarr.Domain.Tests.Automation;

public sealed class AutomationStopRulesTests
{
    private const long Huge = long.MaxValue;

    [Fact]
    public void Constants_HaveTheDocumentedValues()
    {
        Assert.Equal(3, AutomationConstants.MaxConsecutiveRefusals);
        Assert.Equal(0.5, AutomationConstants.ReclaimToleranceRatio);
        Assert.Equal(1024L * 1024 * 1024, AutomationConstants.MeasurementAgreementBytes);
        Assert.Equal(
            [TimeSpan.Zero, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60)],
            AutomationConstants.ReclaimSettleDelays);
    }

    [Fact]
    public void LatchingReasons_AreExactlyTheThreeLatchingOnes() =>
        Assert.Equivalent(
            new[]
            {
                AutomationStopReason.SpaceNotReclaimed,
                AutomationStopReason.DeleteFailed,
                AutomationStopReason.AuditUnavailable,
            },
            AutomationStopRules.LatchingReasons);

    [Fact]
    public void Latches_IsTrueExactlyForSpaceNotReclaimedDeleteFailedAndAuditUnavailable()
    {
        AutomationStopReason[] latching =
        [
            AutomationStopReason.SpaceNotReclaimed,
            AutomationStopReason.DeleteFailed,
            AutomationStopReason.AuditUnavailable,
        ];

        foreach (var reason in Enum.GetValues<AutomationStopReason>())
            Assert.Equal(latching.Contains(reason), AutomationStopRules.Latches(reason));
    }

    [Fact]
    public void Latches_UndefinedValue_IsFalse() =>
        Assert.False(AutomationStopRules.Latches((AutomationStopReason)9999));

    [Fact]
    public void AfterDeletion_GainExactlyAtTolerance_IsNotSpaceNotReclaimed() =>
        Assert.Null(AutomationStopRules.AfterDeletion(100, 1000, 1050, 100_000));

    [Fact]
    public void AfterDeletion_GainJustBelowTolerance_IsSpaceNotReclaimed() =>
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(100, 1000, 1049, 100_000));

    [Fact]
    public void AfterDeletion_OddExpectedBytes_RoundsTheRequirementUpExactly()
    {
        // 101 expected bytes require a gain of 50.5.
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(101, 1000, 1050, 100_000));
        Assert.Null(AutomationStopRules.AfterDeletion(101, 1000, 1051, 100_000));
    }

    [Fact]
    public void AfterDeletion_TargetReached_ReturnsTargetReached() =>
        Assert.Equal(AutomationStopReason.TargetReached, AutomationStopRules.AfterDeletion(100, 1000, 1100, 1100));

    [Fact]
    public void AfterDeletion_FreeAfterAboveTarget_ReturnsTargetReached() =>
        Assert.Equal(AutomationStopReason.TargetReached, AutomationStopRules.AfterDeletion(100, 1000, 1100, 500));

    [Fact]
    public void AfterDeletion_EnoughGainBelowTarget_ReturnsNull() =>
        Assert.Null(AutomationStopRules.AfterDeletion(100, 1000, 1100, 1101));

    [Fact]
    public void AfterDeletion_NoGain_IsSpaceNotReclaimed() =>
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(100, 1000, 1000, 100_000));

    [Fact]
    public void AfterDeletion_NoGainWithTargetAlreadyMet_IsStillSpaceNotReclaimed() =>
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(100, 1000, 1000, 500));

    [Fact]
    public void AfterDeletion_NegativeGain_IsSpaceNotReclaimed() =>
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(100, 1000, 900, 100_000));

    [Fact]
    public void AfterDeletion_NegativeGainEvenWhenFreeAfterIsStillAboveTarget_IsSpaceNotReclaimed() =>
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(100, 500, 400, 100));

    [Fact]
    public void AfterDeletion_ZeroExpectedBytes_NeedsOnlyANonNegativeGain()
    {
        Assert.Null(AutomationStopRules.AfterDeletion(0, 1000, 1000, 100_000));
        Assert.Equal(AutomationStopReason.TargetReached, AutomationStopRules.AfterDeletion(0, 1000, 1000, 1000));
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(0, 1000, 999, 100));
    }

    [Fact]
    public void AfterDeletion_ExtremeValues_DoNotOverflow()
    {
        Assert.Equal(AutomationStopReason.TargetReached, AutomationStopRules.AfterDeletion(Huge, 0, Huge, Huge));
        Assert.Equal(AutomationStopReason.SpaceNotReclaimed, AutomationStopRules.AfterDeletion(Huge, Huge, 0, 1));
        Assert.Equal(
            AutomationStopReason.SpaceNotReclaimed,
            AutomationStopRules.AfterDeletion(Huge, 0, Huge / 2, Huge));
    }

    [Fact]
    public void AfterDeletion_NegativeExpectedBytes_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AutomationStopRules.AfterDeletion(-1, 1000, 1000, 100));

    [Fact]
    public void AfterDeletion_NegativeFreeBefore_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AutomationStopRules.AfterDeletion(100, -1, 1000, 100));

    [Fact]
    public void AfterDeletion_NegativeFreeAfter_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AutomationStopRules.AfterDeletion(100, 1000, -1, 100));

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void AfterDeletion_NonPositiveTarget_Throws(long target) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AutomationStopRules.AfterDeletion(100, 1000, 1100, target));
}
