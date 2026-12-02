namespace Cleanarr.Domain.Recommendations;

/// <summary>
///     A deterministically ordered set of cleanup recommendations selected to restore a configured
///     free-space buffer, starting from the current free space. Ranking (score order) is a separate
///     concern from this selection; this type only records the outcome of selecting from an already
///     ranked list.
/// </summary>
public sealed record StorageRecommendationSet
{
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    public required long CurrentFreeBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(CurrentFreeBytes),
                    value,
                    "Current free bytes cannot be negative.");
    }

    public required long FreeSpaceBufferBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(FreeSpaceBufferBytes),
                    value,
                    "Free space buffer cannot be negative.");
    }

    /// <summary>
    ///     The total bytes of the measurement <see cref="CurrentFreeBytes" /> came from, when the workflow that built
    ///     the set recorded it; null otherwise. Automation treats null as an invalid measurement.
    /// </summary>
    public long? StorageTotalBytes { get; init; }

    /// <summary>When that measurement was taken, when recorded; null otherwise.</summary>
    public DateTimeOffset? StorageAsOfUtc { get; init; }

    /// <summary>Selected items in deterministic selection order, each carrying its cumulative reclaimed bytes.</summary>
    public required IReadOnlyList<StorageRecommendationItem> Items { get; init; }

    /// <summary>
    ///     Projected free space if every selected item were removed. Saturates at <see cref="long.MaxValue" />
    ///     instead of overflowing, since <see cref="CurrentFreeBytes" /> and cumulative reclaimed bytes are
    ///     always non-negative here.
    /// </summary>
    public long ProjectedFreeBytes
    {
        get
        {
            if (Items.Count == 0)
                return CurrentFreeBytes;

            unchecked
            {
                var projected = CurrentFreeBytes + Items[^1].CumulativeReclaimedBytes;

                return projected < CurrentFreeBytes
                    ? long.MaxValue
                    : projected;
            }
        }
    }

    /// <summary>Whether the selected items are projected to restore the configured free-space buffer.</summary>
    public bool MeetsBuffer => ProjectedFreeBytes >= FreeSpaceBufferBytes;
}
