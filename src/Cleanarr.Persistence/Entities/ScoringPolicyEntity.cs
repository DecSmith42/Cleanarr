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

    /// <summary>The requester rule's minimum request age (design 09). Rows stored before it existed read 30 days.</summary>
    public long RequesterWatchMinimumRequestAgeTicks { get; set; } = TimeSpan.FromDays(30)
        .Ticks;

    /// <summary>Whether a confirmed deletion clears the Seerr media record (design 09). Rows stored before it read false.</summary>
    public bool ClearSeerrRecordAfterDeletion { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public List<ScoringRuleWeightEntity> RuleWeights { get; set; } = [];
}
