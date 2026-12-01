namespace Cleanarr.Application.Ranking;

/// <summary>The lifecycle status of a single ranking run.</summary>
public enum RankingRunStatus
{
    Running,
    Completed,
    Failed,
}

/// <summary>
///     How much a source failure matters to the run (README cross-cutting decision X3). Automation needs zero
///     <see cref="Blocking" /> failures, not zero failures.
/// </summary>
public enum SourceFailureSeverity
{
    /// <summary>
    ///     The source's data was needed and is missing, stale, truncated or unverifiable for at least one rule or
    ///     recommendation in use. The default, so a failure that does not classify itself is never downgraded.
    /// </summary>
    Blocking = 0,

    /// <summary>
    ///     The source failed but nothing in the run's active policy depended on it, or each affected item already
    ///     carries an explicit finding for it.
    /// </summary>
    Informational = 1,
}

/// <summary>
///     An independent integration failure recorded against a ranking run, without becoming a fatal error for the
///     whole run.
/// </summary>
public sealed record RankingRunSourceFailure
{
    public required string Source
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Source must not be empty or whitespace.", nameof(Source));
    } = string.Empty;

    public required string ErrorMessage
    {
        get;

        init =>
            field = !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new ArgumentException("Error message must not be empty or whitespace.", nameof(ErrorMessage));
    } = string.Empty;

    public required DateTimeOffset OccurredUtc { get; init; }

    /// <summary>The X3 severity. <see cref="SourceFailureSeverity.Blocking" /> unless the source classifies it.</summary>
    public SourceFailureSeverity Severity { get; init; } = SourceFailureSeverity.Blocking;
}

/// <summary>
///     The persisted lifecycle record of a single ranking run: its timestamps, status, policy version,
///     storage measurement, recommendation totals, and any independent source failures. Distinct from
///     <see cref="Cleanarr.Domain.Ranking.RankingSnapshot" />, which records the per-movie result.
/// </summary>
public sealed record RankingRunRecord
{
    public required Guid RunId { get; init; }

    public required DateTimeOffset StartedUtc { get; init; }

    public DateTimeOffset? CompletedUtc { get; init; }

    public required RankingRunStatus Status { get; init; }

    public required int PolicyVersion { get; init; }

    public long? StorageFreeBytes { get; init; }

    public long? StorageTotalBytes { get; init; }

    public DateTimeOffset? StorageAsOfUtc { get; init; }

    public int? RecommendationItemCount { get; init; }

    public long? RecommendationTotalReclaimedBytes { get; init; }

    /// <summary>
    ///     The storage layout fingerprint the run ranked under, set when the run starts; null in legacy mode and for runs
    ///     made before fingerprints existed.
    /// </summary>
    public string? StorageLayoutFingerprint { get; init; }

    /// <summary>
    ///     One entry per configured volume for a run made in volume mode, ordered by volume name; empty for legacy-mode
    ///     and pre-feature runs, whose single figures are in the storage columns above.
    /// </summary>
    public IReadOnlyList<RunVolumeMeasurement> VolumeMeasurements { get; init; } = [];

    /// <summary>
    ///     TV only: the season diagnostic counts of design 06 section 14. Null for movie runs and for TV runs made with
    ///     season candidates off; an empty library with them on stores zero counts.
    /// </summary>
    public Television.TvSeasonDiagnostics? SeasonDiagnostics { get; init; }

    public required IReadOnlyList<RankingRunSourceFailure> Failures { get; init; }
}

/// <summary>
///     One configured volume as a volume-mode run saw it: its label, the group it formed, its status for the run's
///     library, its figures, and how much of that library's selection is on it. It holds no path.
/// </summary>
public sealed record RunVolumeMeasurement
{
    public required StorageVolumeName VolumeName { get; init; }

    /// <summary>The name of the volume group it formed, or null when it formed none because it was not available.</summary>
    public string? GroupName { get; init; }

    public required StorageVolumeStatus Status { get; init; }

    /// <summary>Why it was withheld; null exactly when <see cref="Status" /> is available.</summary>
    public StorageVolumeFailureCategory? FailureCategory { get; init; }

    public long? FreeBytes { get; init; }

    public long? TotalBytes { get; init; }

    public DateTimeOffset? AsOfUtc { get; init; }

    /// <summary>
    ///     How many selected items are allocated to this volume; null when its group was not selected from. Members of
    ///     one group each count their own items, so rows add up without double counting.
    /// </summary>
    public int? RecommendationItemCount { get; init; }

    /// <summary>The reclaimable bytes of the selected items allocated to this volume; null like the count.</summary>
    public long? RecommendationReclaimedBytes { get; init; }
}
