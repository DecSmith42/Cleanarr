using Cleanarr.Domain.Time;

namespace Cleanarr.Domain.Tests.Time;

public sealed class ClockTests
{
    [Fact]
    public void FrozenClock_AlwaysReturnsTheSameInstant()
    {
        var instant = new DateTimeOffset(2025, 6, 15, 12, 0, 0, TimeSpan.Zero);
        IClock clock = new FrozenClock(instant);

        Assert.Equal(instant, clock.UtcNow);
        Assert.Equal(instant, clock.UtcNow);
    }

    [Fact]
    public void SystemClock_ReturnsCurrentTime()
    {
        IClock clock = new SystemClock();

        var before = DateTimeOffset.UtcNow;
        var observed = clock.UtcNow;
        var after = DateTimeOffset.UtcNow;

        Assert.InRange(observed, before, after);
    }
}
