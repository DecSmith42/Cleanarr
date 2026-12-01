namespace Cleanarr.Domain.Automation;

/// <summary>
///     Builds an automation run's frozen plan. Pure and deterministic: the same candidates, limits, target and free
///     bytes always give the same plan. The plan is the longest prefix of the candidates such that the item count is
///     within <see cref="AutomationLimits.MaxItemsPerRun" />, the cumulative expected bytes are within
///     <see cref="AutomationLimits.MaxBytesPerRun" />, and no item is included once the measured free bytes plus the
///     expected bytes before it already reach the target. The first item that has an incomplete key or would exceed
///     the byte limit ends the plan; the planner never skips ahead to a later, smaller item.
/// </summary>
public static class AutomationPlanner
{
    /// <param name="candidates">
    ///     The preview items in preview order, with anti-churned identities already removed by the caller.
    /// </param>
    /// <param name="limits">The run's limits. <see cref="AutomationLimits.MaxBytesPerRun" /> must be set.</param>
    /// <param name="targetFreeBytes">The free-space target, above zero.</param>
    /// <param name="measuredFreeBytes">The free bytes measured at the start of the run, not negative.</param>
    public static AutomationPlan<TKey> Plan<TKey>(
        IReadOnlyList<AutomationPlanCandidate<TKey>> candidates,
        AutomationLimits limits,
        long targetFreeBytes,
        long measuredFreeBytes) where TKey : IAutomationPlanKey
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();

        if (limits.MaxBytesPerRun is not { } maxBytes)
            throw new ArgumentException("A plan needs a byte limit.", nameof(limits));

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(targetFreeBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(measuredFreeBytes);

        var items = new List<AutomationPlanItem<TKey>>();
        long cumulative = 0;

        foreach (var candidate in candidates)
        {
            if (SaturatingAdd(measuredFreeBytes, cumulative) >= targetFreeBytes)
                return new(items, AutomationStopReason.TargetProjected);

            if (items.Count >= limits.MaxItemsPerRun)
                return new(items, AutomationStopReason.MaxItemsReached);

            if (candidate is null || candidate.Key is null || !candidate.Key.IsComplete || candidate.ExpectedBytes < 0)
                return new(items, AutomationStopReason.PlanIncomplete);

            var next = SaturatingAdd(cumulative, candidate.ExpectedBytes);

            if (next > maxBytes)
                return new(items, AutomationStopReason.MaxBytesReached);

            cumulative = next;
            items.Add(new(items.Count, candidate.Key, candidate.ExpectedBytes, cumulative, candidate.Score));
        }

        return new(items,
            SaturatingAdd(measuredFreeBytes, cumulative) >= targetFreeBytes
                ?AutomationStopReason.TargetProjected
                : AutomationStopReason.PlanExhausted);
    }

    private static long SaturatingAdd(long left, long right)
    {
        var sum = unchecked(left + right);

        // Both operands are never negative here, so overflow can only wrap below zero.
        return sum < 0
            ? long.MaxValue
            : sum;
    }
}
