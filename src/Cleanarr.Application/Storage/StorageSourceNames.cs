namespace Cleanarr.Application.Storage;

/// <summary>
///     The run source-failure names for storage, each defined once. No snapshot carries a source timestamp under
///     either name.
/// </summary>
public static class StorageSourceNames
{
    /// <summary>A storage measurement failure.</summary>
    public const string Storage = "Storage";

    /// <summary>
    ///     Items that could not be assigned to a storage volume in volume mode. Always
    ///     <see cref="SourceFailureSeverity.Informational" />, because each such item carries its own allocation finding,
    ///     persisted per snapshot, and is never counted on any volume.
    /// </summary>
    public const string StorageAllocation = "StorageAllocation";

    /// <summary>
    ///     The <see cref="StorageAllocation" /> failure for <paramref name="count" /> unallocated items, or null when
    ///     every item was allocated. The message is fixed text with a count: no path, title, or volume.
    /// </summary>
    internal static RankingRunSourceFailure? AllocationFailure(
        int count,
        string singular,
        string plural,
        DateTimeOffset occurredUtc) =>
        count <= 0
            ? null
            : new()
            {
                Source = StorageAllocation,
                ErrorMessage = count == 1
                    ? $"1 {singular} could not be assigned to a storage volume."
                    : $"{count.ToString(CultureInfo.InvariantCulture)} {plural} could not be assigned to a storage volume.",
                OccurredUtc = occurredUtc,
                Severity = SourceFailureSeverity.Informational,
            };
}
