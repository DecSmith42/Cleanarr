namespace Cleanarr.Domain.Time;

/// <summary>The production <see cref="IClock" />, backed by the real wall clock.</summary>
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
