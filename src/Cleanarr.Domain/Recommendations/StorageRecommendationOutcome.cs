using Cleanarr.Domain.Storage;

namespace Cleanarr.Domain.Recommendations;

/// <summary>Whether storage measurements and the latest ranking were current enough to recommend from.</summary>
public enum StorageMeasurementStatus
{
    Available,
    Unavailable,
    Stale,

    /// <summary>The configured storage volume could not be measured, for example because its path is missing.</summary>
    Failed,

    /// <summary>Storage was measured, but the latest ranking no longer reflects current data, policy, or rules.</summary>
    RankingOutdated,

    /// <summary>
    ///     Storage volumes are configured, so recommendations are per volume group: see
    ///     <see cref="StorageRecommendationOutcome.Volumes" />. There is no single recommendation set, so anything that
    ///     needs <see cref="Available" /> refuses.
    /// </summary>
    PerVolume,
}

/// <summary>
///     One volume group's movie recommendations, or one withheld group or volume, in a
///     <see cref="StorageMeasurementStatus.PerVolume" /> outcome.
/// </summary>
public sealed record VolumeGroupRecommendation
{
    /// <summary>The group name, or the volume name for a volume that formed no group.</summary>
    public required string GroupName { get; init; }

    /// <summary>The member volumes, ordered by name.</summary>
    public required IReadOnlyList<StorageVolumeName> Members { get; init; }

    public required StorageVolumeStatus Status { get; init; }

    /// <summary>Why the group is withheld; null exactly when <see cref="Status" /> is available.</summary>
    public StorageVolumeFailureCategory? FailureCategory { get; init; }

    public long? FreeBytes { get; init; }

    public long? TotalBytes { get; init; }

    public DateTimeOffset? AsOfUtc { get; init; }

    /// <summary>The group's own recommendation set; present only when <see cref="Status" /> is available.</summary>
    public StorageRecommendationSet? Set { get; init; }

    /// <summary>True when another group reports exactly the same free and total bytes.</summary>
    public bool IdenticalFiguresWarning { get; init; }

    /// <summary>
    ///     How many of <see cref="StorageRecommendationOutcome.ExcludedChangedTmdbIds" /> are allocated to one of the
    ///     group's member volumes.
    /// </summary>
    public int ExcludedChangedCount { get; init; }

    /// <summary>
    ///     How many of <see cref="StorageRecommendationOutcome.ExcludedPendingTmdbIds" /> are allocated to one of the
    ///     group's member volumes.
    /// </summary>
    public int ExcludedPendingCount { get; init; }
}

/// <summary>A rankable movie that no volume group counts.</summary>
/// <param name="TmdbId">The movie's TMDb ID.</param>
/// <param name="Code">
///     Its allocation code. <see cref="StorageAllocationCode.Allocated" /> means it is on a volume that is withheld.
/// </param>
public sealed record UnallocatedItem(int TmdbId, StorageAllocationCode Code);

/// <summary>
///     The outcome of attempting to produce cleanup recommendations. A recommendation set is only
///     present when measurements were <see cref="StorageMeasurementStatus.Available" />; unavailable, stale,
///     or failed storage measurements and an outdated ranking must never silently produce a recommendation set.
/// </summary>
public sealed record StorageRecommendationOutcome
{
    private StorageRecommendationOutcome() { }

    public StorageMeasurementStatus MeasurementStatus { get; private init; }

    public StorageRecommendationSet? Recommendations { get; private init; }

    /// <summary>
    ///     Why recommendations were withheld: always set for an outdated ranking, set for
    ///     <see cref="StorageMeasurementStatus.Unavailable" /> only when a reason was given, and null for every other
    ///     status.
    /// </summary>
    public string? WithheldReason { get; private init; }

    /// <summary>
    ///     The per-volume entries of a <see cref="StorageMeasurementStatus.PerVolume" /> outcome, ordered by group name;
    ///     empty for every other status.
    /// </summary>
    public IReadOnlyList<VolumeGroupRecommendation> Volumes { get; private init; } = [];

    /// <summary>
    ///     The rankable movies that no group counts in a <see cref="StorageMeasurementStatus.PerVolume" /> outcome; empty
    ///     for every other status.
    /// </summary>
    public IReadOnlyList<UnallocatedItem> Unallocated { get; private init; } = [];

    /// <summary>
    ///     The TMDb IDs of rankable movies left out of an <see cref="StorageMeasurementStatus.Available" /> or
    ///     <see cref="StorageMeasurementStatus.PerVolume" /> outcome because a completed deletion attempt that sent a
    ///     DELETE (or a reviewed attempt with no recorded outcome) may have changed them since the ranking's run
    ///     started. Empty for every other status. They are never selected, and never listed as unallocated.
    /// </summary>
    public IReadOnlySet<int> ExcludedChangedTmdbIds { get; private init; } = new HashSet<int>();

    /// <summary>
    ///     The TMDb IDs of rankable movies left out because a deletion attempt on them has no recorded outcome and no
    ///     review, whatever its age. Disjoint from <see cref="ExcludedChangedTmdbIds" />; empty for every other status.
    /// </summary>
    public IReadOnlySet<int> ExcludedPendingTmdbIds { get; private init; } = new HashSet<int>();

    /// <summary>
    ///     Per-volume recommendations. Library-level withholding is never expressed here: it uses
    ///     <see cref="RankingOutdated" /> or <see cref="Unavailable(string)" />, which apply to every group.
    /// </summary>
    public static StorageRecommendationOutcome PerVolume(
        IReadOnlyList<VolumeGroupRecommendation> volumes,
        IReadOnlyList<UnallocatedItem> unallocated,
        IReadOnlySet<int>? excludedChangedTmdbIds = null,
        IReadOnlySet<int>? excludedPendingTmdbIds = null)
    {
        ArgumentNullException.ThrowIfNull(volumes);
        ArgumentNullException.ThrowIfNull(unallocated);

        if (volumes.Any(volume => volume is null ||
                                  (volume.Set is not null) != (volume.Status == StorageVolumeStatus.Available)))
            throw new ArgumentException("Only an available volume group carries a recommendation set.",
                nameof(volumes));

        return new()
        {
            MeasurementStatus = StorageMeasurementStatus.PerVolume,
            Recommendations = null,
            Volumes = [.. volumes],
            Unallocated = [.. unallocated],
            ExcludedChangedTmdbIds = Copy(excludedChangedTmdbIds),
            ExcludedPendingTmdbIds = Copy(excludedPendingTmdbIds),
        };
    }

    public static StorageRecommendationOutcome RankingOutdated(string reason) =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.RankingOutdated,
            Recommendations = null,
            WithheldReason = !string.IsNullOrWhiteSpace(reason)
                ? reason
                : throw new ArgumentException("A reason is required to withhold recommendations.", nameof(reason)),
        };

    public static StorageRecommendationOutcome Available(
        StorageRecommendationSet recommendations,
        IReadOnlySet<int>? excludedChangedTmdbIds = null,
        IReadOnlySet<int>? excludedPendingTmdbIds = null) =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.Available,
            Recommendations = recommendations ?? throw new ArgumentNullException(nameof(recommendations)),
            ExcludedChangedTmdbIds = Copy(excludedChangedTmdbIds),
            ExcludedPendingTmdbIds = Copy(excludedPendingTmdbIds),
        };

    private static HashSet<int> Copy(IReadOnlySet<int>? ids) =>
        ids is null
            ? []
            : [.. ids];

    public static StorageRecommendationOutcome Unavailable() =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.Unavailable,
            Recommendations = null,
        };

    /// <summary>Unavailable for a stated reason, such as a storage layout this version cannot recommend from.</summary>
    public static StorageRecommendationOutcome Unavailable(string reason) =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.Unavailable,
            Recommendations = null,
            WithheldReason = !string.IsNullOrWhiteSpace(reason)
                ? reason
                : throw new ArgumentException("A reason is required to withhold recommendations.", nameof(reason)),
        };

    public static StorageRecommendationOutcome Stale() =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.Stale,
            Recommendations = null,
        };

    public static StorageRecommendationOutcome Failed() =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.Failed,
            Recommendations = null,
        };
}
