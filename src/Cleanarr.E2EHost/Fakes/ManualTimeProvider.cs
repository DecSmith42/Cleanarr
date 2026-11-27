namespace Cleanarr.E2EHost.Fakes;

/// <summary>A clock a test moves by hand. Timers keep running on real time; only the reported time changes.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private long _offsetTicks;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() =>
        System
            .GetUtcNow()
            .AddTicks(Interlocked.Read(ref _offsetTicks));

    /// <summary>Moves the reported time forward by <paramref name="amount" />.</summary>
    public void Advance(TimeSpan amount) =>
        Interlocked.Add(ref _offsetTicks, amount.Ticks);
}
