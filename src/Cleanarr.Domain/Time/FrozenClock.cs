namespace Cleanarr.Domain.Time;

/// <summary>
///     A clock fixed to a single instant. Used to pin an entire ranking run to one "now" so every rule
///     evaluated during the run agrees on the current time, and reused by tests to assert deterministic,
///     boundary-exact behavior.
/// </summary>
public sealed class FrozenClock(DateTimeOffset utcNow) : IClock
{
    public DateTimeOffset UtcNow { get; } = utcNow;
}
