namespace Cleanarr.Persistence.Entities;

/// <summary>
///     EF Core entity for a single immutable, versioned scoring policy row. A new row is inserted for
///     every saved policy change rather than mutating an existing row, so historical ranking runs and
///     snapshots remain traceable to the exact policy version that produced them.
/// </summary>
public sealed class ScoringPolicyEntity
{
    /// <summary>Database-assigned, monotonically increasing policy version.</summary>
    public int Version { get; set; }

    public long PostReleaseGracePeriodTicks { get; set; }

    public long WatchLookbackWindowTicks { get; set; }

    public long DataFreshnessThresholdTicks { get; set; }

    public long RecentlyAddedGracePeriodTicks { get; set; }

    public long FreeSpaceBufferBytes { get; set; }

    public bool ProtectRadarrListMovies { get; set; } = true;

    public bool ProtectRecentlyRequestedMovies { get; set; }

    public long RecentlyRequestedGracePeriodTicks { get; set; } = TimeSpan.FromDays(90)
        .Ticks;

    public DateTimeOffset CreatedUtc { get; set; }

    public List<ScoringRuleWeightEntity> RuleWeights { get; set; } = [];
}
