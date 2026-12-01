namespace Cleanarr.Domain.Automation;

/// <summary>
///     The hard limits of one library's automation runs. The free-space target is not a limit: it lives on the
///     policy, because it has no default and must not exceed the ranking policy's free-space buffer.
/// </summary>
public sealed record AutomationLimits
{
    public const int MinimumItemsPerRun = 1;

    public const int MaximumItemsPerRun = 20;

    public const int DefaultMaxItemsPerRun = 1;

    /// <summary>The largest allowed <see cref="MaxBytesPerRun" />: 50 TiB.</summary>
    public const long MaximumBytesPerRun = 50L * 1024 * 1024 * 1024 * 1024;

    public static readonly TimeSpan MinimumGap = TimeSpan.FromHours(6);

    public static readonly TimeSpan MaximumGap = TimeSpan.FromDays(30);

    public static readonly TimeSpan DefaultGap = TimeSpan.FromHours(24);

    /// <summary>The limits of a policy no admin has saved yet: one item, no byte cap, and a 24-hour gap.</summary>
    public static AutomationLimits Default { get; } = new();

    /// <summary>The most plan items one run may act on, from 1 to 20.</summary>
    public int MaxItemsPerRun { get; init; } = DefaultMaxItemsPerRun;

    /// <summary>
    ///     The most expected bytes one run may act on, counted from the ranking, above zero and at most 50 TiB. It has
    ///     no default: it is null only on a policy whose mode is <see cref="AutomationMode.Off" />, and every other
    ///     mode requires it.
    /// </summary>
    public long? MaxBytesPerRun { get; init; }

    /// <summary>The shortest time between the starts of two runs of one mode, from 6 hours to 30 days.</summary>
    public TimeSpan MinimumGapBetweenRuns { get; init; } = DefaultGap;

    /// <summary>Throws <see cref="ArgumentException" /> when any limit is out of range.</summary>
    public void Validate()
    {
        if (MaxItemsPerRun is < MinimumItemsPerRun or > MaximumItemsPerRun)
            throw new ArgumentException(
                $"Automation may act on {MinimumItemsPerRun} to {MaximumItemsPerRun} items per run.");

        if (MaxBytesPerRun is <= 0 or > MaximumBytesPerRun)
            throw new ArgumentException("Automation's bytes per run must be above zero and at most 50 TiB.");

        if (MinimumGapBetweenRuns < MinimumGap || MinimumGapBetweenRuns > MaximumGap)
            throw new ArgumentException("Automation's minimum gap between runs must be from 6 hours to 30 days.");
    }
}
