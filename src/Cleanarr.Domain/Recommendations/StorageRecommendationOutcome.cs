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
}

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

    public static StorageRecommendationOutcome RankingOutdated(string reason) =>
        new()
        {
            MeasurementStatus = StorageMeasurementStatus.RankingOutdated,
            Recommendations = null,
            WithheldReason = !string.IsNullOrWhiteSpace(reason)
                ? reason
                : throw new ArgumentException("A reason is required to withhold recommendations.", nameof(reason)),
        };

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
