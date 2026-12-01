namespace Cleanarr.Domain.Automation;

/// <summary>
///     A library-specific plan key. Movie and series keys are separate types, so a series key can never be passed
///     where a movie key is expected.
/// </summary>
public interface IAutomationPlanKey
{
    /// <summary>True when the key has a manager ID and a stable identity, so the item can be attempted.</summary>
    bool IsComplete { get; }
}

/// <summary>A movie's plan key: its Radarr movie ID and TMDb movie ID.</summary>
public sealed record MoviePlanKey(int RadarrId, int TmdbId) : IAutomationPlanKey
{
    public bool IsComplete => RadarrId > 0 && TmdbId > 0;
}

/// <summary>A whole series' plan key: its Sonarr series ID and at least one stable identity.</summary>
public sealed record SeriesPlanKey(int SonarrId, int? TvdbId, int? TmdbId) : IAutomationPlanKey
{
    public bool IsComplete => SonarrId > 0 && (TvdbId is > 0 || TmdbId is > 0);
}

/// <summary>One preview item offered to <see cref="AutomationPlanner" />, in preview order.</summary>
public sealed record AutomationPlanCandidate<TKey>(TKey Key, long ExpectedBytes, double Score)
    where TKey : IAutomationPlanKey;

/// <summary>One item of a frozen automation plan. Positions start at zero and follow the preview order.</summary>
public sealed record AutomationPlanItem<TKey>(
    int Position,
    TKey Key,
    long ExpectedBytes,
    long CumulativeExpectedBytes,
    double Score
) where TKey : IAutomationPlanKey;

/// <summary>
///     A frozen, ordered plan: a strict prefix of the preview. <see cref="EndReason" /> says why the plan ends where it
///     does: <see cref="AutomationStopReason.TargetProjected" /> when the target would already be met before the next
///     item (an empty plan with this reason means the target is already met),
///     <see cref="AutomationStopReason.MaxItemsReached" />, <see cref="AutomationStopReason.MaxBytesReached" />,
///     <see cref="AutomationStopReason.PlanIncomplete" />, or <see cref="AutomationStopReason.PlanExhausted" /> when
///     every candidate fits.
/// </summary>
public sealed record AutomationPlan<TKey>(IReadOnlyList<AutomationPlanItem<TKey>> Items, AutomationStopReason EndReason)
    where TKey : IAutomationPlanKey;
