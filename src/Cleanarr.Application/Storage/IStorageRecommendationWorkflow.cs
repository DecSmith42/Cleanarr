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

    /// <summary>
    ///     Recommends from <paramref name="snapshots" /> against a measurement set the caller already took, so one set can
    ///     serve both libraries without measuring again. Only volume mode reads the set; the legacy layout measures its
    ///     single path as the other overloads do.
    /// </summary>
    Task<StorageRecommendationOutcome> RecommendAsync(
        IReadOnlyList<RankingSnapshot> snapshots,
        StorageVolumeMeasurementSet measurements,
        CancellationToken cancellationToken = default);
}
