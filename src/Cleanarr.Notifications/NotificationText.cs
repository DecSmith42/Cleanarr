namespace Cleanarr.Notifications;

/// <summary>
///     The fixed strings a notification is composed from (design 10 section 7.4). Every word in a message comes from
///     here, from a number or time, or from an opted-in title.
/// </summary>
public static class NotificationText
{
    /// <summary>The first line of a message that carries a latched run.</summary>
    public const string LatchedLine = "Latched: acknowledge on /automation";

    /// <summary>The text of a test send (section 11.2).</summary>
    public const string TestLine = "Cleanarr test notification";

    /// <summary>The line naming an event kind.</summary>
    public static string Heading(NotificationKind kind) =>
        kind switch
        {
            NotificationKind.RunDeleted => "Cleanarr automation deleted media",
            NotificationKind.RunNeedsAttention => "Cleanarr automation needs attention",
            NotificationKind.RunInterrupted => "Cleanarr automation run was interrupted",
            NotificationKind.AutomationPaused => "Cleanarr automation was paused",
            NotificationKind.AutomationResumed => "Cleanarr automation was resumed",
            NotificationKind.AttemptsNeedReview => "Cleanarr deletion attempts need review",
            NotificationKind.DryRunResults => "Cleanarr automation dry run results",
            NotificationKind.Test => TestLine,
            NotificationKind.Digest => "Cleanarr automation events",
            _ => "Cleanarr automation event",
        };

    /// <summary>A short noun for an event kind, used in digest lines.</summary>
    public static string KindName(NotificationKind kind) =>
        kind switch
        {
            NotificationKind.RunDeleted => "runs that deleted media",
            NotificationKind.RunNeedsAttention => "runs that need attention",
            NotificationKind.RunInterrupted => "interrupted runs",
            NotificationKind.AutomationPaused => "pauses",
            NotificationKind.AutomationResumed => "resumes",
            NotificationKind.AttemptsNeedReview => "attempts that need review",
            NotificationKind.DryRunResults => "dry run results",
            NotificationKind.Test => "test notifications",
            _ => "other events",
        };

    public static string Library(NotificationLibrary library) =>
        library switch
        {
            NotificationLibrary.Movies => "Movies",
            NotificationLibrary.Television => "TV",
            _ => "Library",
        };

    public static string Mode(AutomationMode mode) =>
        mode switch
        {
            AutomationMode.DryRun => "dry run",
            AutomationMode.Execute => "execute run",
            _ => "run",
        };

    public static string Status(NotificationRunStatus status) =>
        status switch
        {
            NotificationRunStatus.Running => "still running",
            NotificationRunStatus.Completed => "completed",
            NotificationRunStatus.Stopped => "stopped",
            NotificationRunStatus.Skipped => "skipped",
            NotificationRunStatus.Failed => "failed",
            NotificationRunStatus.Interrupted => "interrupted",
            _ => "ended",
        };

    /// <summary>Fixed text for a stop reason. A reason added later and not listed reads as a generic stop.</summary>
    public static string StopReason(AutomationStopReason reason) =>
        reason switch
        {
            AutomationStopReason.TargetReached => "the free-space target was reached",
            AutomationStopReason.TargetProjected => "the free-space target would be reached",
            AutomationStopReason.MaxItemsReached => "the item limit was reached",
            AutomationStopReason.MaxBytesReached => "the byte limit was reached",
            AutomationStopReason.PlanExhausted => "every planned item was attempted",
            AutomationStopReason.PlanIncomplete => "the plan ended at an item without a stable identity",
            AutomationStopReason.KillSwitch => "automation was paused",
            AutomationStopReason.PolicyChanged => "the automation policy changed",
            AutomationStopReason.RankingChanged => "the ranking changed",
            AutomationStopReason.MasterSwitchOff => "the master switch is off",
            AutomationStopReason.HostStopping => "Cleanarr was stopping",
            AutomationStopReason.UnresolvedAttempt => "a deletion attempt needs review",
            AutomationStopReason.ConsecutiveRefusals => "too many consecutive refusals",
            AutomationStopReason.AuditUnavailable => "an audit entry could not be saved",
            AutomationStopReason.DeleteFailed => "a delete request failed",
            AutomationStopReason.RevalidationFailed => "revalidation failed",
            AutomationStopReason.MeasurementUnavailable => "free space could not be measured",
            AutomationStopReason.SpaceNotReclaimed => "free space did not grow after a deletion",
            _ => "a stop rule ended the run",
        };

    /// <summary>The page a message without a link names instead (section 7.3).</summary>
    public static string PageName(NotificationKind kind) =>
        kind == NotificationKind.AttemptsNeedReview
            ? "Open Deletions in Cleanarr"
            : "Open Automation in Cleanarr";
}
