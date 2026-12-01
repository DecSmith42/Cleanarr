namespace Cleanarr.Domain.Automation;

/// <summary>Pure rules for stopping an automation run.</summary>
public static class AutomationStopRules
{
    /// <summary>
    ///     The stop reasons that latch their library: execution stays blocked until an admin acknowledges the run.
    ///     The status latches (an execute run left Interrupted, Failed, or Running) have no stop reason and are applied
    ///     by the run store's blocking-run query.
    /// </summary>
    public static IReadOnlyList<AutomationStopReason> LatchingReasons { get; } =
    [
        AutomationStopReason.SpaceNotReclaimed,
        AutomationStopReason.DeleteFailed,
        AutomationStopReason.AuditUnavailable,
    ];

    public static bool Latches(AutomationStopReason reason) =>
        LatchingReasons.Contains(reason);

    /// <summary>
    ///     Judges one free-space reading taken after a deletion. Returns <see cref="AutomationStopReason.TargetReached" />
    ///     when enough space was reclaimed and the target is met, null when enough was reclaimed and the run may go on,
    ///     and <see cref="AutomationStopReason.SpaceNotReclaimed" /> when the gain is below
    ///     <see cref="AutomationConstants.ReclaimToleranceRatio" /> of the expected bytes. Space freed by other activity
    ///     counts as a gain, and a negative gain is never enough.
    /// </summary>
    public static AutomationStopReason? AfterDeletion(
        long expectedBytes,
        long freeBefore,
        long freeAfter,
        long target)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(freeBefore);
        ArgumentOutOfRangeException.ThrowIfNegative(freeAfter);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(target);

        // Decimal keeps the comparison exact at the boundary for any long.
        var gain = (decimal)freeAfter - freeBefore;
        var required = (decimal)expectedBytes * (decimal)AutomationConstants.ReclaimToleranceRatio;

        if (gain < required)
            return AutomationStopReason.SpaceNotReclaimed;

        return freeAfter >= target
            ? AutomationStopReason.TargetReached
            : null;
    }
}
