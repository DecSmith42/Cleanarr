namespace Cleanarr.Application.Ranking;

/// <summary>
///     Configures the scheduled ranking loop run by <see cref="RankingScheduler" />. Values are validated
///     so a misconfigured schedule fails fast rather than silently disabling ranking.
/// </summary>
public sealed record RankingSchedulerOptions
{
    /// <summary>How often a scheduled ranking run is triggered. Must be positive. Defaults to 6 hours.</summary>
    public TimeSpan Interval
    {
        get;

        init =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(Interval), value, "Schedule interval must be positive.");
    } = TimeSpan.FromHours(6);

    /// <summary>Whether an initial ranking run is triggered once at startup before the first interval elapses.</summary>
    public bool RunOnStartup { get; init; }
}
