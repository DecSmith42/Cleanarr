namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     The E2E host's <see cref="IClock" />. It reports the scenario's fixed instant until a test moves it forward, so
///     every scenario stays deterministic. A test that runs movie ranking a second time advances it first: movie runs
///     are ordered by their start time alone, so two runs started at the same frozen instant tie, and either may read as
///     the latest.
/// </summary>
public sealed class ScenarioClock(DateTimeOffset utcNow) : IClock
{
    private long _offsetTicks;

    public DateTimeOffset UtcNow =>
        utcNow.AddTicks(Interlocked.Read(ref _offsetTicks));

    /// <summary>Moves the reported time forward by <paramref name="amount" />, which must be positive.</summary>
    public void Advance(TimeSpan amount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(amount, TimeSpan.Zero);
        Interlocked.Add(ref _offsetTicks, amount.Ticks);
    }
}
