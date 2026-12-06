using Cleanarr.Application.Automation;
using Cleanarr.Domain.Automation;
using MudBlazor;

namespace Cleanarr.Components;

/// <summary>
///     The plain-language text and colours the automation pages show for automation's enums. Every reason has one
///     sentence here, so the overview, the run detail and the notices word them the same way. None of it names media.
/// </summary>
public static class AutomationDisplay
{
    /// <summary>Bytes per displayed gigabyte, as on the ranking settings pages: 1024³.</summary>
    public const double BytesPerGigabyte = 1024d * 1024 * 1024;

    public static string Library(AutomationLibrary library) =>
        library switch
        {
            AutomationLibrary.Movies => "Movies",
            AutomationLibrary.Television => "TV",
            _ => "Unknown library",
        };

    /// <summary>The library as it reads inside a sentence: "movies" or "TV".</summary>
    public static string LibraryInSentence(AutomationLibrary library) =>
        library switch
        {
            AutomationLibrary.Movies => "movies",
            AutomationLibrary.Television => "TV",
            _ => "an unknown library",
        };

    public static string Mode(AutomationMode mode) =>
        mode switch
        {
            AutomationMode.Off => "Off",
            AutomationMode.DryRun => "Dry run",
            AutomationMode.Execute => "Execute",
            _ => "Unknown",
        };

    public static Color ModeColor(AutomationMode mode) =>
        mode switch
        {
            AutomationMode.DryRun => Color.Info,
            AutomationMode.Execute => Color.Error,
            _ => Color.Default,
        };

    public static string Trigger(AutomationRunTrigger trigger) =>
        trigger switch
        {
            AutomationRunTrigger.Scheduled => "Scheduled",
            AutomationRunTrigger.ManualDryRun => "Manual dry-run",
            _ => "Unknown",
        };

    public static string Status(AutomationRunStatus status) =>
        status switch
        {
            AutomationRunStatus.Running => "Running",
            AutomationRunStatus.Completed => "Completed",
            AutomationRunStatus.Stopped => "Stopped",
            AutomationRunStatus.Skipped => "Skipped",
            AutomationRunStatus.Failed => "Failed",
            AutomationRunStatus.Interrupted => "Interrupted",
            _ => "Unknown",
        };

    public static Color StatusColor(AutomationRunStatus status) =>
        status switch
        {
            AutomationRunStatus.Running => Color.Info,
            AutomationRunStatus.Completed => Color.Success,
            AutomationRunStatus.Stopped => Color.Warning,
            AutomationRunStatus.Skipped => Color.Default,
            _ => Color.Error,
        };

    /// <summary>Why a run was skipped before it planned anything.</summary>
    public static string SkipReason(AutomationSkipReason reason) =>
        reason switch
        {
            AutomationSkipReason.ModeOff => "Automation is off for this library.",
            AutomationSkipReason.CoolDown => "The minimum gap since the last run has not passed yet.",
            AutomationSkipReason.KillSwitch => "All automation is paused.",
            AutomationSkipReason.MasterSwitchOff => "Automated execution is switched off in configuration.",
            AutomationSkipReason.RankingNotClean =>
                "There is no clean, recent ranking: the latest ranking did not complete, has a blocking source " +
                "failure, or is older than the data freshness threshold.",
            AutomationSkipReason.RankingPolicyNotApproved =>
                "The ranking policy changed after this automation policy was approved.",
            AutomationSkipReason.UnresolvedAttempt => "A deletion attempt needs review.",
            AutomationSkipReason.LatchedStop => "An earlier run stopped in a way that must be acknowledged first.",
            AutomationSkipReason.MeasurementUnavailable =>
                "Free space could not be measured, or the measurement was stale, future-dated or invalid.",
            AutomationSkipReason.TargetNotSet => "No free-space target is set.",
            AutomationSkipReason.TargetAlreadyMet => "Free space already meets the target.",
            AutomationSkipReason.TargetAboveBuffer =>
                "The free-space target is larger than the ranking policy's free-space buffer.",
            AutomationSkipReason.RecommendationsWithheld => "The storage preview withheld its recommendations.",
            AutomationSkipReason.NoCandidates => "There was nothing to plan.",
            AutomationSkipReason.VolumeModeConfigured =>
                "Volume mode is configured, and automation runs only in single-path storage mode.",
            AutomationSkipReason.ByteLimitNotSet => "No byte limit per run is set.",
            _ => "The run was skipped for an unknown reason.",
        };

    /// <summary>Why a run that started ended where it did.</summary>
    public static string StopReason(AutomationStopReason reason) =>
        reason switch
        {
            AutomationStopReason.TargetReached => "Free space reached the target.",
            AutomationStopReason.TargetProjected => "Projected free space reached the target.",
            AutomationStopReason.MaxItemsReached => "The limit of items per run was reached.",
            AutomationStopReason.MaxBytesReached => "The next item would have gone over the byte limit per run.",
            AutomationStopReason.PlanExhausted => "Every planned item was checked.",
            AutomationStopReason.PlanIncomplete =>
                "The next recommended item had no manager ID or stable identity, so the plan ended before it.",
            AutomationStopReason.KillSwitch => "All automation was paused.",
            AutomationStopReason.PolicyChanged => "The automation policy changed during the run.",
            AutomationStopReason.RankingChanged => "The ranking or its policy changed during the run.",
            AutomationStopReason.MasterSwitchOff => "Automated execution was switched off.",
            AutomationStopReason.HostStopping => "Cleanarr was shutting down.",
            AutomationStopReason.UnresolvedAttempt => "A deletion attempt needed review.",
            AutomationStopReason.ConsecutiveRefusals => "Too many items in a row were refused.",
            AutomationStopReason.AuditUnavailable =>
                "An audit record could not be saved, so its deletion was never sent.",
            AutomationStopReason.DeleteFailed => "A deletion request failed, timed out or was interrupted.",
            AutomationStopReason.RevalidationFailed => "Revalidation failed unexpectedly.",
            AutomationStopReason.MeasurementUnavailable => "Free space could not be measured.",
            AutomationStopReason.SpaceNotReclaimed => "Free space did not grow enough after a deletion.",
            _ => "The run stopped for an unknown reason.",
        };

    /// <summary>The reason a run shows in history: its stop reason, else its skip reason, else nothing.</summary>
    public static string? RunReason(AutomationRunRecord run) =>
        run.StopReason is { } stop
            ? StopReason(stop)
            : run.SkipReason is { } skip
                ? SkipReason(skip)
                : null;

    public static string Outcome(AutomationItemOutcome outcome) =>
        outcome switch
        {
            AutomationItemOutcome.WouldDelete => "Would delete",
            AutomationItemOutcome.WouldRefuse => "Would refuse",
            AutomationItemOutcome.WouldBeIdentityChanged => "Identity changed",
            AutomationItemOutcome.Deleted => "Deleted",
            AutomationItemOutcome.Refused => "Refused",
            AutomationItemOutcome.IdentityChanged => "Identity changed",
            AutomationItemOutcome.Failed => "Failed",
            AutomationItemOutcome.Busy => "Busy",
            AutomationItemOutcome.ExcludedAntiChurn => "Deleted before",
            AutomationItemOutcome.NotAttempted => "Not attempted",
            _ => "Unknown",
        };

    public static Color OutcomeColor(AutomationItemOutcome outcome) =>
        outcome switch
        {
            AutomationItemOutcome.WouldDelete or AutomationItemOutcome.Deleted => Color.Success,
            AutomationItemOutcome.WouldRefuse or AutomationItemOutcome.Refused or
                AutomationItemOutcome.WouldBeIdentityChanged or AutomationItemOutcome.IdentityChanged or
                AutomationItemOutcome.Busy => Color.Warning,
            AutomationItemOutcome.Failed => Color.Error,
            _ => Color.Default,
        };

    /// <summary>
    ///     One sentence on how an execute run that blocks its library ended: stopped with a latching reason,
    ///     interrupted, failed, or left Running.
    /// </summary>
    public static string LatchedSummary(AutomationRunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var started = $"The execute run of {Time(run.StartedUtc)}";

        return run.Status switch
        {
            AutomationRunStatus.Stopped when run.StopReason is { } reason => $"{started} stopped: {StopReason(reason)}",
            AutomationRunStatus.Interrupted => $"{started} was interrupted: Cleanarr stopped while it was in progress.",
            AutomationRunStatus.Failed => $"{started} failed with an unexpected error.",
            AutomationRunStatus.Running => $"{started} is still recorded as running, but no run is in progress.",
            _ => $"{started} ended {Status(run.Status).ToLowerInvariant()}.",
        };
    }

    /// <summary>
    ///     What the Acknowledge confirmation says for an execute run that blocks its library (design 08 section 11.3,
    ///     step 4): why it stopped, what to check first, and that acknowledging retries nothing.
    /// </summary>
    public static string AcknowledgeGuidance(AutomationRunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var manager = run.Library == AutomationLibrary.Television
            ? "Sonarr"
            : "Radarr";

        var pathKey = run.Library == AutomationLibrary.Television
            ? "Storage:TvPath"
            : "Storage:Path";

        var check = run.Status switch
        {
            AutomationRunStatus.Stopped => run.StopReason switch
            {
                AutomationStopReason.SpaceNotReclaimed =>
                    $"Free space did not increase after a deletion. Check {manager}'s recycle bin, whether the files " +
                    "were hardlinks (for example, still seeding in a download client), and that " +
                    $"{pathKey} is on the media volume.",
                AutomationStopReason.DeleteFailed =>
                    "A deletion request failed, timed out or was interrupted after it was sent, so it may have been " +
                    $"applied. Check in {manager} whether the item is still there, and record what you found in the " +
                    "Needs review section of Deletion history.",
                AutomationStopReason.AuditUnavailable =>
                    "An audit record could not be saved, so its deletion was never sent. Check that Cleanarr's " +
                    "database is writable and its disk has free space, and look for database errors in Cleanarr's log.",
                { } other => $"{StopReason(other)} Check the run's items and Deletion history.",
                null => "Check the run's items and Deletion history.",
            },
            AutomationRunStatus.Interrupted =>
                "Cleanarr stopped while this run was in progress, so a deletion may have been sent without its result " +
                "being recorded. Check Deletion history for attempts that need review, and check the run's items in " +
                $"{manager}.",
            AutomationRunStatus.Failed =>
                "The run ended with an unexpected error. Check Cleanarr's log for the error type, Deletion history for " +
                $"attempts that need review, and the run's items in {manager}.",
            AutomationRunStatus.Running =>
                "This run is still recorded as running, but no run is in progress, so its result was never saved. " +
                $"Check Deletion history for attempts that need review, and the run's items in {manager}. A restart " +
                "marks it interrupted.",
            _ => "Check the run's items and Deletion history.",
        };

        return $"{check} Acknowledging records that you checked. It retries nothing, and the next scheduled run " +
               "starts from a fresh ranking.";
    }

    /// <summary>The sentence for a run's warnings, or null when it has none.</summary>
    public static string? Warnings(AutomationRunWarnings warnings) =>
        warnings.HasFlag(AutomationRunWarnings.RankingPolicyNotApproved)
            ? "The ranking policy had changed since this automation policy was approved."
            : null;

    public static string Bytes(long bytes) =>
        $"{bytes / BytesPerGigabyte:N1} GB";

    public static string Bytes(long? bytes) =>
        bytes is { } value
            ? Bytes(value)
            : "—";

    public static string Time(DateTimeOffset value) =>
        value
            .ToLocalTime()
            .ToString("g", CultureInfo.CurrentCulture);

    public static string Time(DateTimeOffset? value) =>
        value is { } time
            ? Time(time)
            : "—";

    /// <summary>A gap in whole days when it is one, otherwise in hours.</summary>
    public static string Gap(TimeSpan gap) =>
        gap.TotalHours % 24 == 0
            ? Plural((int)gap.TotalDays, "day")
            : Plural((int)Math.Round(gap.TotalHours), "hour");

    public static string Limits(AutomationLimits limits) =>
        limits.MaxBytesPerRun is { } bytes
            ? $"Up to {Plural(limits.MaxItemsPerRun, "item")} and {Bytes(bytes)} per run"
            : $"Up to {Plural(limits.MaxItemsPerRun, "item")} per run, with no byte limit";

    public static string Plural(int count, string unit) =>
        count == 1
            ? $"1 {unit}"
            : $"{count} {unit}s";

    /// <summary>The run detail route for <paramref name="runId" />.</summary>
    public static string RunHref(Guid runId) =>
        $"/automation/runs/{runId.ToString("D", CultureInfo.InvariantCulture)}";

    /// <summary>The settings tab for <paramref name="library" />.</summary>
    public static string SettingsHref(AutomationLibrary library) =>
        SettingsRoutes.Automation(library);
}
