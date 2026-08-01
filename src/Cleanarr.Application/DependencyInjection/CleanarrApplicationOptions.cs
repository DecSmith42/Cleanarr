namespace Cleanarr.Application.DependencyInjection;

/// <summary>
///     Configures the Cleanarr application/orchestration layer. Defaults keep ranking safe and functional
///     before the host tunes them: a periodic schedule, no automatic run at startup, and a cache-freshness
///     window for correlated identity mappings.
/// </summary>
public sealed record CleanarrApplicationOptions
{
    public int? TvDebugItemLimit
    {
        get;

        set =>
            field = value is null or > 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(TvDebugItemLimit));
    }

    /// <summary>How often a scheduled ranking run is triggered. Must be positive.</summary>
    public TimeSpan ScheduleInterval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>Whether an initial ranking run is triggered once at startup.</summary>
    public bool RunOnStartup { get; set; }

    /// <summary>
    ///     How long a cached cross-service identity mapping is trusted before it is re-verified. Must be
    ///     positive. Defaults to 30 days.
    /// </summary>
    public TimeSpan CorrelationCacheFreshnessThreshold
    {
        get;

        set =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(CorrelationCacheFreshnessThreshold),
                    value,
                    "Cache freshness threshold must be positive.");
    } = TimeSpan.FromDays(30);

    /// <summary>
    ///     How long persisted TMDb movie credits and production-company metadata are trusted before they
    ///     are refreshed. Must be positive. Defaults to 30 days.
    /// </summary>
    public TimeSpan TmdbMetadataCacheFreshnessThreshold
    {
        get;

        set =>
            field = value > TimeSpan.Zero
                ? value
                : throw new ArgumentOutOfRangeException(nameof(TmdbMetadataCacheFreshnessThreshold),
                    value,
                    "TMDb metadata cache freshness threshold must be positive.");
    } = TimeSpan.FromDays(30);

    /// <summary>
    ///     Limits the number of Radarr movies gathered for a ranking run. This is intended for local
    ///     Development runs only; production hosts must leave it unset.
    /// </summary>
    public int? DebugItemLimit
    {
        get;

        set =>
            field = value is null or > 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(DebugItemLimit),
                    value,
                    "Debug item limit must be positive when configured.");
    }
}
