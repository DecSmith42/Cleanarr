using Cleanarr.Domain.Automation;

namespace Cleanarr.Domain.Tests.Automation;

public sealed class AutomationLimitsTests
{
    private const long FiftyTiB = 50L * 1024 * 1024 * 1024 * 1024;

    [Fact]
    public void Default_IsOneItemNoByteCapAndTwentyFourHourGap()
    {
        var limits = AutomationLimits.Default;

        Assert.Equal(1, limits.MaxItemsPerRun);
        Assert.Null(limits.MaxBytesPerRun);
        Assert.Equal(TimeSpan.FromHours(24), limits.MinimumGapBetweenRuns);
        limits.Validate();
    }

    [Fact]
    public void Constants_HaveTheDocumentedValues()
    {
        Assert.Equal(1, AutomationLimits.MinimumItemsPerRun);
        Assert.Equal(20, AutomationLimits.MaximumItemsPerRun);
        Assert.Equal(1, AutomationLimits.DefaultMaxItemsPerRun);
        Assert.Equal(FiftyTiB, AutomationLimits.MaximumBytesPerRun);
        Assert.Equal(TimeSpan.FromHours(6), AutomationLimits.MinimumGap);
        Assert.Equal(TimeSpan.FromDays(30), AutomationLimits.MaximumGap);
        Assert.Equal(TimeSpan.FromHours(24), AutomationLimits.DefaultGap);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(20)]
    public void Validate_ItemsInRange_Passes(int items) =>
        new AutomationLimits { MaxItemsPerRun = items }.Validate();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(21)]
    [InlineData(int.MaxValue)]
    public void Validate_ItemsOutOfRange_Throws(int items) =>
        Assert.Throws<ArgumentException>(new AutomationLimits { MaxItemsPerRun = items }.Validate);

    [Theory]
    [InlineData(null)]
    [InlineData(1L)]
    [InlineData(1024L)]
    [InlineData(FiftyTiB)]
    public void Validate_BytesInRangeOrNull_Passes(long? bytes) =>
        new AutomationLimits { MaxBytesPerRun = bytes }.Validate();

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(FiftyTiB + 1)]
    [InlineData(long.MaxValue)]
    public void Validate_BytesOutOfRange_Throws(long bytes) =>
        Assert.Throws<ArgumentException>(new AutomationLimits { MaxBytesPerRun = bytes }.Validate);

    [Fact]
    public void Validate_GapAtBounds_Passes()
    {
        new AutomationLimits { MinimumGapBetweenRuns = TimeSpan.FromHours(6) }.Validate();
        new AutomationLimits { MinimumGapBetweenRuns = TimeSpan.FromHours(6) + TimeSpan.FromTicks(1) }.Validate();
        new AutomationLimits { MinimumGapBetweenRuns = TimeSpan.FromDays(30) }.Validate();
        new AutomationLimits { MinimumGapBetweenRuns = TimeSpan.FromDays(30) - TimeSpan.FromTicks(1) }.Validate();
    }

    [Fact]
    public void Validate_GapJustBelowMinimum_Throws() =>
        Assert.Throws<ArgumentException>(
            new AutomationLimits { MinimumGapBetweenRuns = TimeSpan.FromHours(6) - TimeSpan.FromTicks(1) }.Validate);

    [Fact]
    public void Validate_GapJustAboveMaximum_Throws() =>
        Assert.Throws<ArgumentException>(
            new AutomationLimits { MinimumGapBetweenRuns = TimeSpan.FromDays(30) + TimeSpan.FromTicks(1) }.Validate);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_NonPositiveGap_Throws(int hours) =>
        Assert.Throws<ArgumentException>(
            new AutomationLimits { MinimumGapBetweenRuns = TimeSpan.FromHours(hours) }.Validate);
}
