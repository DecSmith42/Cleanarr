namespace Cleanarr.Domain.Time;

/// <summary>
///     An injectable source of the current instant, used everywhere a scoring rule or workflow needs
///     "now" so runs remain deterministic and testable instead of reading <see cref="DateTimeOffset.UtcNow" />
///     directly.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
