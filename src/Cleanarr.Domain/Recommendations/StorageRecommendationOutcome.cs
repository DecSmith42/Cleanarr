namespace Cleanarr.Domain.Recommendations;

/// <summary>Whether storage-free-space measurements were available and fresh enough to recommend from.</summary>
public enum StorageMeasurementStatus
{
    Available,
    Unavailable,
    Stale,

    /// <summary>The configured storage volume could not be measured, for example because its path is missing.</summary>
    Failed,
}

/// <summary>
///     The outcome of attempting to produce cleanup recommendations. A recommendation set is only
///     present when measurements were <see cref="StorageMeasurementStatus.Available" />; unavailable, stale,
///     or failed storage measurements must never silently produce a recommendation set.
/// </summary>
public sealed record StorageRecommendationOutcome
{
    private StorageRecommendationOutcome() { }

    public StorageMeasurementStatus MeasurementStatus { get; private init; }

    public StorageRecommendationSet? Recommendations { get; private init; }

    public static StorageRecommendationOutcome Available(StorageRecommendationSet recommendations) =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.Available,
            Recommendations = recommendations ?? throw new ArgumentNullException(nameof(recommendations)),
        };

    public static StorageRecommendationOutcome Unavailable() =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.Unavailable,
            Recommendations = null,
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
