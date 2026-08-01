namespace Cleanarr.Domain.Scoring.Rules;

/// <summary>
///     The stable, well-known identifiers for every built-in <see cref="IScoringRule" />. Used to
///     correlate persisted rule weights/enablement (<c>ScoringRuleSetting</c> in the application layer)
///     and persisted contributions with the concrete rule that produced them.
/// </summary>
public static class ScoringRuleIds
{
    public const string CriticRating = "critic-rating";
    public const string AudienceRating = "audience-rating";
    public const string TimeSinceLastWatched = "time-since-last-watched";
    public const string TotalPlays = "total-plays";
    public const string DistinctViewers = "distinct-viewers";
    public const string TimeSinceAdded = "time-since-added";
    public const string StorageImpact = "storage-impact";
}
