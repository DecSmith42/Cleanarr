namespace Cleanarr.Domain.Automation;

/// <summary>Why an automation run that started ended where it did.</summary>
public enum AutomationStopReason
{
    /// <summary>A measurement after a deletion reached the free-space target.</summary>
    TargetReached,

    /// <summary>Dry run: the projected free space reached the target.</summary>
    TargetProjected,

    MaxItemsReached,

    /// <summary>The next item would have taken the run's expected bytes over its limit.</summary>
    MaxBytesReached,

    /// <summary>Every planned item was attempted.</summary>
    PlanExhausted,

    /// <summary>The next preview item had no manager ID or stable identity, so the plan ended before it.</summary>
    PlanIncomplete,

    KillSwitch,
    PolicyChanged,
    RankingChanged,
    MasterSwitchOff,
    HostStopping,
    UnresolvedAttempt,
    ConsecutiveRefusals,

    /// <summary>A write-ahead audit entry could not be saved, so its DELETE was never sent. Latches.</summary>
    AuditUnavailable,

    /// <summary>A DELETE request was sent and failed, timed out, or was interrupted. Latches.</summary>
    DeleteFailed,

    RevalidationFailed,
    MeasurementUnavailable,

    /// <summary>Free space did not grow enough after a deletion. Latches.</summary>
    SpaceNotReclaimed,
}
