namespace Cleanarr.Application.Ranking;

/// <summary>
///     A read model for the ranking UI: the latest run's lifecycle record (status, timestamps, policy
///     version, storage measurement, recommendation totals, and independent source failures), the latest
///     per-movie snapshots, and the current storage-recommendation outcome. Any element may be absent when
///     no run has completed yet or when storage measurements are unavailable/stale.
/// </summary>
public sealed record RankingOverview
{
    public RankingRunRecord? LatestRun { get; init; }

    public required IReadOnlyList<RankingSnapshot> Snapshots { get; init; }

    public required StorageRecommendationOutcome Recommendations { get; init; }
}
