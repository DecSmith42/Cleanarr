namespace Cleanarr.Application.Storage;

/// <summary>
///     Orchestrates producing a <see cref="StorageRecommendationOutcome" /> from the latest ranking
///     snapshots and current storage measurement. Selection logic (which movies to pick and where to
///     stop) is implemented separately from this contract.
/// </summary>
public interface IStorageRecommendationWorkflow
{
    Task<StorageRecommendationOutcome> RecommendAsync(CancellationToken cancellationToken = default);

    Task<StorageRecommendationOutcome> RecommendAsync(
        IReadOnlyList<RankingSnapshot> snapshots,
        CancellationToken cancellationToken = default);
}
