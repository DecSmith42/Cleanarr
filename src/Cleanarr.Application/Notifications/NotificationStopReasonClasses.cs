namespace Cleanarr.Application.Notifications;

/// <summary>How a stop reason bears on notifications (design 10 section 5.2).</summary>
public enum NotificationStopReasonClass
{
    /// <summary>A normal end: announced only through a run's deleted or dry-run results.</summary>
    Normal,

    /// <summary>An admin's own action ended the run: announced only through results; a pause is its own event.</summary>
    AdminAction,

    /// <summary>The run needs a look: a run-needs-attention event.</summary>
    Attention,

    /// <summary>The run latched its library: a run-needs-attention event that cannot be turned off (O1).</summary>
    Latching,
}

/// <summary>
///     The single table that classes every <see cref="AutomationStopReason" /> (design 10 section 5.2). A test enumerates
///     every value, so a new reason cannot be left out; one that is left out anyway counts as
///     <see cref="NotificationStopReasonClass.Attention" />.
/// </summary>
public static class NotificationStopReasonClasses
{
    public static IReadOnlyDictionary<AutomationStopReason, NotificationStopReasonClass> Table { get; } =
        new Dictionary<AutomationStopReason, NotificationStopReasonClass>
        {
            [AutomationStopReason.SpaceNotReclaimed] = NotificationStopReasonClass.Latching,
            [AutomationStopReason.DeleteFailed] = NotificationStopReasonClass.Latching,
            [AutomationStopReason.AuditUnavailable] = NotificationStopReasonClass.Latching,
            [AutomationStopReason.ConsecutiveRefusals] = NotificationStopReasonClass.Attention,
            [AutomationStopReason.RevalidationFailed] = NotificationStopReasonClass.Attention,
            [AutomationStopReason.MeasurementUnavailable] = NotificationStopReasonClass.Attention,
            [AutomationStopReason.UnresolvedAttempt] = NotificationStopReasonClass.Attention,
            [AutomationStopReason.MasterSwitchOff] = NotificationStopReasonClass.Attention,
            [AutomationStopReason.PlanIncomplete] = NotificationStopReasonClass.Attention,
            [AutomationStopReason.TargetReached] = NotificationStopReasonClass.Normal,
            [AutomationStopReason.TargetProjected] = NotificationStopReasonClass.Normal,
            [AutomationStopReason.MaxItemsReached] = NotificationStopReasonClass.Normal,
            [AutomationStopReason.MaxBytesReached] = NotificationStopReasonClass.Normal,
            [AutomationStopReason.PlanExhausted] = NotificationStopReasonClass.Normal,
            [AutomationStopReason.KillSwitch] = NotificationStopReasonClass.AdminAction,
            [AutomationStopReason.PolicyChanged] = NotificationStopReasonClass.AdminAction,
            [AutomationStopReason.RankingChanged] = NotificationStopReasonClass.AdminAction,
            [AutomationStopReason.HostStopping] = NotificationStopReasonClass.AdminAction,
        };

    /// <summary>The class of <paramref name="reason" />; Attention for a reason the table does not list.</summary>
    public static NotificationStopReasonClass Classify(AutomationStopReason reason) =>
        Table.TryGetValue(reason, out var value)
            ? value
            : NotificationStopReasonClass.Attention;
}
