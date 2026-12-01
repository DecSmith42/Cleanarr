using Cleanarr.Domain.Storage;

namespace Cleanarr.Domain.Recommendations;

/// <summary>
///     One entry of a per-volume plan: either a volume group that was selected from, a group withheld as stale or
///     invalid for the library, or a single volume that formed no group because it is not available.
/// </summary>
/// <typeparam name="TSet">The library's selection result.</typeparam>
public sealed record VolumeGroupPlan<TSet>
    where TSet : class
{
    /// <summary>The group name, or the volume name for a volume that formed no group.</summary>
    public required string GroupName { get; init; }

    /// <summary>The member volumes, ordered by name.</summary>
    public required IReadOnlyList<StorageVolumeName> Members { get; init; }

    public required StorageVolumeStatus Status { get; init; }

    /// <summary>Why the entry is withheld; null exactly when <see cref="Status" /> is available.</summary>
    public StorageVolumeFailureCategory? FailureCategory { get; init; }

    public long? FreeBytes { get; init; }

    public long? TotalBytes { get; init; }

    public DateTimeOffset? AsOfUtc { get; init; }

    /// <summary>The selection over the group's own items; present only when <see cref="Status" /> is available.</summary>
    public TSet? Set { get; init; }

    public bool IdenticalFiguresWarning { get; init; }
}

/// <summary>An item that no volume group counts: unallocated, or allocated to a volume that is withheld.</summary>
/// <param name="Item">The item.</param>
/// <param name="Code">
///     The item's allocation code. <see cref="StorageAllocationCode.Allocated" /> means the item is on a volume that is
///     withheld, so it is not counted anywhere.
/// </param>
public sealed record VolumePlanUnallocated<TItem>(TItem Item, StorageAllocationCode Code);

/// <summary>The result of <see cref="MultiVolumeRecommendationPlanner.Plan{TItem,TSet}" />.</summary>
public sealed record VolumePlan<TItem, TSet>(
    IReadOnlyList<VolumeGroupPlan<TSet>> Groups,
    IReadOnlyList<VolumePlanUnallocated<TItem>> Unallocated)
    where TSet : class;

/// <summary>
///     Plans per-volume recommendations for one library from one measurement set. Pure and deterministic: every input is
///     passed in, the clock is read by the caller once, and entries are ordered by group name. It calls the library's
///     existing selector once per available group, over the items allocated to that group's members only.
///     <list type="bullet">
///         <item>
///             An item counts toward a group only when its allocation is <see cref="StorageAllocationCode.Allocated" />
///             to a member of that group. Every other rankable item is listed as unallocated and never selected.
///         </item>
///         <item>
///             A volume that the library maps to and that is not available forms no group. It is reported as its own
///             withheld entry, and its items are listed as on a withheld volume.
///         </item>
///         <item>
///             A group is selected from only when its measurement is fresh for the library and not future-dated;
///             otherwise it is withheld as stale or invalid, and its items are listed as on a withheld volume.
///         </item>
///         <item>Groups that no library mapping targets are left out; they hold no items of this library.</item>
///     </list>
/// </summary>
public static class MultiVolumeRecommendationPlanner
{
    /// <param name="measurements">One measurement set, already grouped.</param>
    /// <param name="libraryVolumes">The volumes that at least one of the library's mappings targets.</param>
    /// <param name="candidates">
    ///     The library's remaining snapshots, already filtered by every library-level rule, in a stable order.
    /// </param>
    /// <param name="allocationOf">The item's stored allocation. A missing one must be passed as unallocated.</param>
    /// <param name="isRankable">Whether the item could be selected at all, so it is worth listing when uncounted.</param>
    /// <param name="freshnessThreshold">The library's storage measurement freshness threshold.</param>
    /// <param name="now">The single clock reading for this plan.</param>
    /// <param name="select">The library's selector, called once per available group with that group's items.</param>
    public static VolumePlan<TItem, TSet> Plan<TItem, TSet>(
        StorageVolumeMeasurementSet measurements,
        IReadOnlyCollection<StorageVolumeName> libraryVolumes,
        IReadOnlyList<TItem> candidates,
        Func<TItem, StorageAllocation> allocationOf,
        Func<TItem, bool> isRankable,
        TimeSpan freshnessThreshold,
        DateTimeOffset now,
        Func<IReadOnlyList<TItem>, StorageVolumeGroup, TSet> select)
        where TSet : class
    {
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(libraryVolumes);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(allocationOf);
        ArgumentNullException.ThrowIfNull(isRankable);
        ArgumentNullException.ThrowIfNull(select);

        var mapped = libraryVolumes.ToHashSet();
        var allocations = candidates
            .Select(allocationOf)
            .ToArray();

        if (allocations.Any(allocation => allocation is null))
            throw new ArgumentException("Every candidate needs an allocation.", nameof(allocationOf));

        var entries = new List<VolumeGroupPlan<TSet>>();
        var countedVolumes = new HashSet<StorageVolumeName>();

        foreach (var volume in measurements.Volumes.Where(volume => mapped.Contains(volume.Name) &&
                                                                    volume.Status != StorageVolumeStatus.Available))
            entries.Add(new()
            {
                GroupName = volume.Name.Value,
                Members = [volume.Name],
                Status = volume.Status,
                FailureCategory = volume.FailureCategory,
                FreeBytes = volume.FreeBytes,
                TotalBytes = volume.TotalBytes,
                AsOfUtc = volume.AsOfUtc,
            });

        foreach (var group in measurements.Groups.Where(group => group.Members.Any(mapped.Contains)))
        {
            var withheld = group.AsOfUtc > now
                ? StorageVolumeFailureCategory.Invalid
                : now - group.AsOfUtc > freshnessThreshold
                    ? StorageVolumeFailureCategory.Stale
                    : (StorageVolumeFailureCategory?)null;

            TSet? set = null;

            if (withheld is null)
            {
                var members = group.Members.ToHashSet();

                var items = candidates
                    .Where((_, index) => allocations[index] is
                                         {
                                             Code: StorageAllocationCode.Allocated,
                                             Volume: { } volume,
                                         } &&
                                         members.Contains(volume))
                    .ToList();

                set = select(items, group) ??
                      throw new InvalidOperationException("The selector returned no recommendation set.");

                countedVolumes.UnionWith(group.Members);
            }

            entries.Add(new()
            {
                GroupName = group.Name,
                Members = group.Members,
                Status = withheld switch
                {
                    null => StorageVolumeStatus.Available,
                    StorageVolumeFailureCategory.Invalid => StorageVolumeStatus.Invalid,
                    _ => StorageVolumeStatus.Stale,
                },
                FailureCategory = withheld,
                FreeBytes = group.FreeBytes,
                TotalBytes = group.TotalBytes,
                AsOfUtc = group.AsOfUtc,
                Set = set,
                IdenticalFiguresWarning = group.IdenticalFiguresWarning,
            });
        }

        var unallocated = candidates
            .Select((item, index) => (Item: item, Allocation: allocations[index]))
            .Where(pair => isRankable(pair.Item) &&
                           (pair.Allocation.Code != StorageAllocationCode.Allocated ||
                            !countedVolumes.Contains(pair.Allocation.Volume!)))
            .Select(pair => new VolumePlanUnallocated<TItem>(pair.Item, pair.Allocation.Code))
            .ToList();

        return new(
        [
            .. entries.OrderBy(entry => entry.GroupName, StringComparer.Ordinal),
        ],
            unallocated);
    }
}
