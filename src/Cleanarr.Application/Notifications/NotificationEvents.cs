using Cleanarr.Notifications;

namespace Cleanarr.Application.Notifications;

/// <summary>
///     An unresolved deletion attempt as the dispatcher keeps it: the library, the outcome and the attempt time only. No
///     title, ID of the media or refusal reason is ever read into it (design 10 section 7.1).
/// </summary>
public sealed record NotificationAttempt(
    Guid AuditId,
    NotificationLibrary Library,
    DeletionAuditOutcome Outcome,
    DateTimeOffset AttemptedUtc)
{
    /// <summary>Projects an unresolved audit entry, dropping everything the payload may not carry.</summary>
    public static NotificationAttempt From(DeletionAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return new(entry.Id,
            entry.MediaKind == DeletionMediaKind.Movie
                ? NotificationLibrary.Movies
                : NotificationLibrary.Television,
            entry.Outcome,
            entry.AttemptedUtc);
    }
}

/// <summary>
///     One detected event, before it is recorded: its stable key, the kind that names its message, when it happened,
///     and the facts its payload is built from. Exactly one of <see cref="Run" />, <see cref="Control" /> and
///     <see cref="Attempt" /> is set.
/// </summary>
public sealed record NotificationCandidate
{
    public required string Key { get; init; }

    public required NotificationKind Kind { get; init; }

    /// <summary>A run's completion, a kill-switch change, or an attempt's start.</summary>
    public required DateTimeOffset OccurredUtc { get; init; }

    /// <summary>Whether the run latched its library (design 08 D17).</summary>
    public bool Latched { get; init; }

    public AutomationFinishedRun? Run { get; init; }

    /// <summary>For a run, every kind it matches, in precedence order; the first is <see cref="Kind" />.</summary>
    public IReadOnlyList<NotificationKind> MatchingKinds { get; init; } = [];

    public AutomationControlEvent? Control { get; init; }

    public NotificationAttempt? Attempt { get; init; }

    public Guid? RunId =>
        Run?.Run.Id;

    /// <summary>Whether the backlog limits apply: unresolved attempts have no age limit (design 10 section 5.3).</summary>
    public bool HasAgeLimit =>
        Attempt is null;
}

/// <summary>
///     Turns persisted rows into events (design 10 sections 5.1 and 5.2) and decides which the settings allow. Pure:
///     it reads nothing and writes nothing.
/// </summary>
public static class NotificationEventClassifier
{
    /// <summary>
    ///     The run's event, or null when it produces none: a manual dry run, a run that is Running or Skipped, or a run
    ///     that matches no kind. One run produces at most one event, named by the first kind it matches in the order
    ///     interrupted, needs attention, deleted, dry-run results.
    /// </summary>
    public static NotificationCandidate? ClassifyRun(AutomationFinishedRun finished)
    {
        ArgumentNullException.ThrowIfNull(finished);

        var run = finished.Run;

        // Manual dry runs never notify: the admin started them and is looking at the result. Skipped runs never notify.
        if (run.Trigger != AutomationRunTrigger.Scheduled ||
            run.Status is AutomationRunStatus.Running or AutomationRunStatus.Skipped ||
            run.CompletedUtc is not { } completedUtc)
            return null;

        var execute = run.Mode == AutomationMode.Execute;
        var reasonClass = run.StopReason is { } reason
            ? NotificationStopReasonClasses.Classify(reason)
            : (NotificationStopReasonClass?)null;

        var matching = new List<NotificationKind>();

        if (run.Status == AutomationRunStatus.Interrupted)
            matching.Add(NotificationKind.RunInterrupted);

        if (run.Status == AutomationRunStatus.Failed ||
            (run.Status == AutomationRunStatus.Stopped &&
             reasonClass is NotificationStopReasonClass.Attention or NotificationStopReasonClass.Latching))
            matching.Add(NotificationKind.RunNeedsAttention);

        if (execute &&
            run.Status is AutomationRunStatus.Completed or AutomationRunStatus.Stopped or AutomationRunStatus.Failed &&
            finished.Count(AutomationItemOutcome.Deleted) > 0)
            matching.Add(NotificationKind.RunDeleted);

        if (!execute &&
            run.Status is AutomationRunStatus.Completed or AutomationRunStatus.Stopped &&
            finished.Count(AutomationItemOutcome.WouldDelete) > 0)
            matching.Add(NotificationKind.DryRunResults);

        if (matching.Count == 0)
            return null;

        var latched = execute &&
                      (run.Status is AutomationRunStatus.Interrupted or AutomationRunStatus.Failed ||
                       (run.Status == AutomationRunStatus.Stopped &&
                        reasonClass == NotificationStopReasonClass.Latching));

        return new()
        {
            Key = NotificationEventKeys.Run(run.Id),
            Kind = matching[0],
            OccurredUtc = completedUtc,
            Latched = latched,
            Run = finished,
            MatchingKinds = matching,
        };
    }

    /// <summary>The event of a kill-switch row, or null when the row repeats the state before it.</summary>
    public static NotificationCandidate? ClassifyControl(AutomationControlEvent controlEvent)
    {
        ArgumentNullException.ThrowIfNull(controlEvent);

        if (!controlEvent.IsChange)
            return null;

        return new()
        {
            Key = NotificationEventKeys.Control(controlEvent.Sequence),
            Kind = controlEvent.Paused
                ? NotificationKind.AutomationPaused
                : NotificationKind.AutomationResumed,
            OccurredUtc = controlEvent.ChangedUtc,
            Control = controlEvent,
        };
    }

    /// <summary>The event of a newly confirmed unresolved attempt.</summary>
    public static NotificationCandidate ClassifyAttempt(NotificationAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);

        return new()
        {
            Key = NotificationEventKeys.Unresolved(attempt.AuditId),
            Kind = NotificationKind.AttemptsNeedReview,
            OccurredUtc = attempt.AttemptedUtc,
            Attempt = attempt,
        };
    }

    /// <summary>
    ///     Whether the settings allow the event. A latched run is always allowed while its channel is enabled (O1); a run
    ///     is otherwise allowed when any kind it matches is on, using the dry-run variants for a dry run.
    /// </summary>
    public static bool IsEnabled(NotificationCandidate candidate, NotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(settings);

        if (candidate.Latched)
            return true;

        if (candidate.Run is { } finished)
        {
            var execute = finished.Run.Mode == AutomationMode.Execute;

            return candidate.MatchingKinds.Any(kind => kind switch
            {
                NotificationKind.RunInterrupted => execute
                    ? settings.RunInterrupted
                    : settings.RunInterruptedDryRun,
                NotificationKind.RunNeedsAttention => execute
                    ? settings.RunNeedsAttention
                    : settings.RunNeedsAttentionDryRun,
                NotificationKind.RunDeleted => settings.RunDeleted,
                NotificationKind.DryRunResults => settings.DryRunResults,
                _ => false,
            });
        }

        return candidate.Kind switch
        {
            NotificationKind.AutomationPaused => settings.AutomationPaused,
            NotificationKind.AutomationResumed => settings.AutomationResumed,
            NotificationKind.AttemptsNeedReview => settings.AttemptsNeedReview,
            _ => false,
        };
    }

    /// <summary>Counts a run's items per outcome, for a run read with its items.</summary>
    public static AutomationFinishedRun ToFinishedRun(AutomationRunDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        return new(detail.Run,
            detail
                .Items
                .GroupBy(item => item.Outcome)
                .ToDictionary(group => group.Key, group => group.Count()));
    }
}
