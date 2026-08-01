namespace Cleanarr.Domain.Recommendations;

/// <summary>
///     A single ranked, unprotected movie selected as a cleanup recommendation, with its cumulative
///     contribution toward restoring the configured free-space buffer.
/// </summary>
public sealed record StorageRecommendationItem
{
    public required MovieIdentity Movie { get; init; }

    public required long ReclaimableBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(ReclaimableBytes),
                    value,
                    "Reclaimable bytes cannot be negative.");
    }

    public required long CumulativeReclaimedBytes
    {
        get;

        init =>
            field = value >= 0
                ? value
                : throw new ArgumentOutOfRangeException(nameof(CumulativeReclaimedBytes),
                    value,
                    "Cumulative reclaimed bytes cannot be negative.");
    }

    public required ScoreBreakdown Score { get; init; }
}
