using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;

namespace Cleanarr.Application.Tests.Automation;

public sealed class AutomationPolicySettingsTests
{
    [Fact]
    public void Default_IsOffWithDefaultLimitsAndNoTarget()
    {
        var policy = AutomationPolicySettings.Default;

        Assert.Equal(AutomationMode.Off, policy.Mode);
        Assert.Equal(AutomationLimits.Default, policy.Limits);
        Assert.Null(policy.TargetFreeBytes);
        Assert.Equal(0, policy.ApprovedRankingPolicyVersion);
        policy.Validate();
    }

    [Fact]
    public void Validate_Execute_NeedsWhatDryRunNeeds()
    {
        // Whether Execute may be chosen at all is the settings service's check; the policy only checks its values.
        (DryRun() with
        {
            Mode = AutomationMode.Execute,
        }).Validate();

        Assert.Throws<ArgumentException>(() => (AutomationPolicySettings.Default with
        {
            Mode = AutomationMode.Execute,
        }).Validate());
    }

    [Fact]
    public void Validate_UndefinedMode_Throws() =>
        Assert.Throws<ArgumentException>(() => (DryRun() with
        {
            Mode = (AutomationMode)99,
        }).Validate());

    [Fact]
    public void Validate_OffWithNothingSet_IsValid() =>
        new AutomationPolicySettings
        {
            Mode = AutomationMode.Off,
        }.Validate();

    [Fact]
    public void Validate_OffWithEverythingSet_IsValid() =>
        (DryRun() with
        {
            Mode = AutomationMode.Off,
        }).Validate();

    [Fact]
    public void Validate_CompleteDryRun_IsValid() =>
        DryRun()
            .Validate();

    [Fact]
    public void Validate_DryRunWithoutTarget_Throws() =>
        Assert.Throws<ArgumentException>(() => (DryRun() with
        {
            TargetFreeBytes = null,
        }).Validate());

    [Fact]
    public void Validate_DryRunWithoutByteLimit_Throws() =>
        Assert.Throws<ArgumentException>(() => (DryRun() with
        {
            Limits = DryRun().Limits with
            {
                MaxBytesPerRun = null,
            },
        }).Validate());

    [Fact]
    public void Validate_DryRunWithoutApprovedRankingVersion_Throws() =>
        Assert.Throws<ArgumentException>(() => (DryRun() with
        {
            ApprovedRankingPolicyVersion = 0,
        }).Validate());

    [Theory]
    [InlineData(AutomationMode.Off, 0L)]
    [InlineData(AutomationMode.Off, -1L)]
    [InlineData(AutomationMode.DryRun, 0L)]
    [InlineData(AutomationMode.DryRun, long.MinValue)]
    public void Validate_NonPositiveTarget_ThrowsInAnyMode(AutomationMode mode, long target) =>
        Assert.Throws<ArgumentException>(() => (DryRun() with
        {
            Mode = mode,
            TargetFreeBytes = target,
        }).Validate());

    [Theory]
    [InlineData(AutomationMode.Off)]
    [InlineData(AutomationMode.DryRun)]
    public void Validate_NegativeApprovedRankingVersion_ThrowsInAnyMode(AutomationMode mode) =>
        Assert.Throws<ArgumentException>(() => (DryRun() with
        {
            Mode = mode,
            ApprovedRankingPolicyVersion = -1,
        }).Validate());

    [Theory]
    [InlineData(AutomationMode.Off)]
    [InlineData(AutomationMode.DryRun)]
    public void Validate_InvalidLimits_ThrowInAnyMode(AutomationMode mode) =>
        Assert.Throws<ArgumentException>(() => (DryRun() with
        {
            Mode = mode,
            Limits = DryRun().Limits with
            {
                MaxItemsPerRun = AutomationLimits.MaximumItemsPerRun + 1,
            },
        }).Validate());

    [Fact]
    public void Validate_NullLimits_Throws() =>
        Assert.Throws<ArgumentNullException>(() => (DryRun() with
        {
            Limits = null!,
        }).Validate());

    private static AutomationPolicySettings DryRun() =>
        new()
        {
            Mode = AutomationMode.DryRun,
            Limits = new()
            {
                MaxItemsPerRun = 2,
                MaxBytesPerRun = 1_000,
            },
            TargetFreeBytes = 500,
            ApprovedRankingPolicyVersion = 1,
        };
}
