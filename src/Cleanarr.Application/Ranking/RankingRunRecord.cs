namespace Cleanarr.Application.Ranking;

/// <summary>The lifecycle status of a single ranking run.</summary>
public enum RankingRunStatus
{
    Running,
    Completed,
    Failed,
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

    public required IReadOnlyList<RankingRunSourceFailure> Failures { get; init; }
}
