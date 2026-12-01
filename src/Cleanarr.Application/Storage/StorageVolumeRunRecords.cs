namespace Cleanarr.Application.Storage;

/// <summary>
///     Builds a volume-mode run's per-volume records and <see cref="StorageSourceNames.Storage" /> failures from one
///     measurement set and the library's plan (design 07 section 8.7). Shared by the movie and TV runs, so both record
///     volumes the same way.
///     <list type="bullet">
///         <item>Every configured volume gets one record, whether or not the library maps to it.</item>
///         <item>
///             Every volume that is not available for the library adds one failure with fixed text naming its label. It
///             is <see cref="SourceFailureSeverity.Blocking" /> when one of the library's mappings targets the volume,
///             because that volume's recommendations are withheld, and <see cref="SourceFailureSeverity.Informational" />
///             otherwise, because nothing in the library's preview depended on it. Severity is never read when selecting.
///         </item>
///     </list>
/// </summary>
internal static class StorageVolumeRunRecords
{
    /// <param name="measurements">The run's measurement set.</param>
    /// <param name="plan">The library's plan, or null when the library withheld every group before planning.</param>
    /// <param name="libraryVolumes">The volumes that the library's mappings target.</param>
    /// <param name="selectedOn">The count and bytes of a group's selection allocated to one member volume.</param>
    /// <param name="occurredUtc">When the failures occurred.</param>
    public static (IReadOnlyList<RunVolumeMeasurement> Records, IReadOnlyList<RankingRunSourceFailure> Failures)
        Build<TSet>(
            StorageVolumeMeasurementSet measurements,
            IReadOnlyList<VolumeGroupPlan<TSet>>? plan,
            IReadOnlyCollection<StorageVolumeName> libraryVolumes,
            Func<TSet, StorageVolumeName, (int Count, long Bytes)> selectedOn,
            DateTimeOffset occurredUtc)
        where TSet : class
    {
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(libraryVolumes);
        ArgumentNullException.ThrowIfNull(selectedOn);

        var records = new List<RunVolumeMeasurement>(measurements.Volumes.Count);
        var failures = new List<RankingRunSourceFailure>();

        foreach (var volume in measurements.Volumes)
        {
            var entry = plan?.FirstOrDefault(candidate => candidate.Members.Contains(volume.Name));

            var groupName = volume.Status == StorageVolumeStatus.Available
                ? measurements
                    .Groups
                    .First(group => group.Members.Contains(volume.Name))
                    .Name
                : null;

            var status = entry?.Status ?? volume.Status;
            var category = entry is null
                ? volume.FailureCategory
                : entry.FailureCategory;

            (int Count, long Bytes)? selected = entry?.Set is { } set
                ? selectedOn(set, volume.Name)
                : null;

            records.Add(new()
            {
                VolumeName = volume.Name,
                GroupName = groupName,
                Status = status,
                FailureCategory = category,
                FreeBytes = volume.FreeBytes,
                TotalBytes = volume.TotalBytes,
                AsOfUtc = volume.AsOfUtc,
                RecommendationItemCount = selected?.Count,
                RecommendationReclaimedBytes = selected?.Bytes,
            });

            if (status != StorageVolumeStatus.Available)
                failures.Add(new()
                {
                    Source = StorageSourceNames.Storage,
                    ErrorMessage = StorageVolumeFailures.VolumeMessage(volume.Name,
                        category ?? StorageVolumeFailureCategory.MeasurementFailed),
                    OccurredUtc = occurredUtc,
                    Severity = libraryVolumes.Contains(volume.Name)
                        ? SourceFailureSeverity.Blocking
                        : SourceFailureSeverity.Informational,
                });
        }

        return (records, failures);
    }

    /// <summary>Adds two non-negative byte counts, saturating at <see cref="long.MaxValue" />.</summary>
    public static long AddSaturating(long left, long right)
    {
        unchecked
        {
            var sum = left + right;

            return sum < left
                ? long.MaxValue
                : sum;
        }
    }
}
