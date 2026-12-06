using Cleanarr.Notifications;

namespace Cleanarr.Application.Notifications;

/// <summary>
///     Builds the <see cref="NotificationMessage" /> a channel sends, from the closed allowlist of design 10 section 7.1
///     only. Titles are added only to deleted and dry-run results runs, and only when both halves of the opt-in are on
///     (O3): <c>Notifications:AllowTitles</c> in configuration and the UI setting. Links come from the configured link
///     base and a fixed route, never from a request.
/// </summary>
public sealed class NotificationMessageComposer(NotificationConfiguration configuration)
{
    public const string AutomationRoute = "automation";
    public const string DeletionsRoute = "deletions";

    /// <summary>Whether titles may be sent: both the configuration switch and the UI setting allow them.</summary>
    public bool TitlesAllowed(NotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return configuration.AllowTitles && settings.IncludeTitles;
    }

    /// <summary>Whether a run of <paramref name="kind" /> carries titles when they are allowed (section 7.2).</summary>
    public static bool KindCarriesTitles(NotificationKind kind) =>
        kind is NotificationKind.RunDeleted or NotificationKind.DryRunResults;

    /// <summary>
    ///     The message for events of one kind that one send carries. <paramref name="titles" /> holds each run's deleted
    ///     or would-delete titles, and is read only when titles are allowed.
    /// </summary>
    public NotificationMessage Compose(
        Guid sendId,
        NotificationKind kind,
        IReadOnlyList<NotificationCandidate> candidates,
        NotificationSettings settings,
        DateTimeOffset nowUtc,
        IReadOnlyDictionary<Guid, IReadOnlyList<string>>? titles = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(settings);

        var runs = candidates
            .Where(candidate => candidate.Run is not null)
            // A latched run is named first.
            .OrderByDescending(candidate => candidate.Latched)
            .ThenBy(candidate => candidate.OccurredUtc)
            .Select(candidate => ToRunSummary(candidate, settings, titles))
            .ToList();

        var control = candidates
            .Where(candidate => candidate.Control is not null)
            .OrderBy(candidate => candidate.Control!.Sequence)
            .Select(candidate => new ControlSummary
            {
                Paused = candidate.Control!.Paused,
                ChangedUtc = candidate.Control.ChangedUtc,
            })
            .LastOrDefault();

        var attempts = candidates
            .Select(candidate => candidate.Attempt)
            .OfType<NotificationAttempt>()
            .ToList();

        return new()
        {
            SendId = sendId,
            Kind = kind,
            SentUtc = nowUtc,
            Runs = runs.Count == 0
                ? null
                : runs,
            Control = control,
            Unresolved = attempts.Count == 0
                ? null
                : Summarize(attempts, nowUtc),
            Link = Link(kind == NotificationKind.AttemptsNeedReview
                ? DeletionsRoute
                : AutomationRoute),
        };
    }

    /// <summary>
    ///     A digest of held events (design 10 section 5.4): a line per event kind with its count and earliest time, and
    ///     each latched run among them named in full, first, so the message is never silent.
    /// </summary>
    public NotificationMessage ComposeDigest(
        Guid sendId,
        IReadOnlyList<NotificationEventRecord> events,
        IReadOnlyList<NotificationCandidate> latchedRuns,
        NotificationSettings settings,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(latchedRuns);
        ArgumentNullException.ThrowIfNull(settings);

        var latchedKinds = latchedRuns
            .Select(run => run.Kind)
            .ToHashSet();

        var lines = events
            .GroupBy(notificationEvent => notificationEvent.EventKind)
            .Select(group => new DigestLine
            {
                Kind = group.Key,
                Count = group.Count(),
                EarliestUtc = group.Min(notificationEvent => notificationEvent.CreatedUtc),
            })
            .OrderByDescending(line => latchedKinds.Contains(line.Kind))
            .ThenBy(line => line.EarliestUtc)
            .ThenBy(line => line.Kind)
            .ToList();

        var runs = latchedRuns
            .Select(candidate => ToRunSummary(candidate, settings, null))
            .ToList();

        return new()
        {
            SendId = sendId,
            Kind = NotificationKind.Digest,
            SentUtc = nowUtc,
            Runs = runs.Count == 0
                ? null
                : runs,
            Digest = lines,
            Link = Link(AutomationRoute),
        };
    }

    /// <summary>The fixed test message: no run data and no link.</summary>
    public static NotificationMessage ComposeTest(Guid sendId, DateTimeOffset nowUtc) =>
        new()
        {
            SendId = sendId,
            Kind = NotificationKind.Test,
            SentUtc = nowUtc,
        };

    /// <summary>The titles one run may carry, in plan order: its Deleted items for execute, WouldDelete for a dry run.</summary>
    public static IReadOnlyList<string> TitlesOf(AutomationRunDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        var outcome = detail.Run.Mode == AutomationMode.Execute
            ? AutomationItemOutcome.Deleted
            : AutomationItemOutcome.WouldDelete;

        return detail
            .Items
            .Where(item => item.Outcome == outcome && !string.IsNullOrWhiteSpace(item.Title))
            .OrderBy(item => item.Position)
            .Select(item => item.Title!)
            .ToList();
    }

    private RunSummary ToRunSummary(
        NotificationCandidate candidate,
        NotificationSettings settings,
        IReadOnlyDictionary<Guid, IReadOnlyList<string>>? titles)
    {
        var finished = candidate.Run!;
        var run = finished.Run;

        var runTitles = TitlesAllowed(settings) &&
                        KindCarriesTitles(candidate.Kind) &&
                        titles is not null &&
                        titles.TryGetValue(run.Id, out var found) &&
                        found.Count > 0
            ? found
            : null;

        return new()
        {
            Kind = candidate.Kind,
            Library = run.Library == AutomationLibrary.Movies
                ? NotificationLibrary.Movies
                : NotificationLibrary.Television,
            Mode = run.Mode,
            RunId = run.Id,
            Status = ToStatus(run.Status),
            StopReason = run.StopReason,
            Latched = candidate.Latched,
            Counts = new()
            {
                Planned = run.ItemsPlanned,
                Deleted = finished.Count(AutomationItemOutcome.Deleted),
                WouldDelete = finished.Count(AutomationItemOutcome.WouldDelete),
                Refused = finished.Count(AutomationItemOutcome.Refused),
                WouldRefuse = finished.Count(AutomationItemOutcome.WouldRefuse),
                IdentityChanged = finished.Count(AutomationItemOutcome.IdentityChanged),
                WouldBeIdentityChanged = finished.Count(AutomationItemOutcome.WouldBeIdentityChanged),
                Failed = finished.Count(AutomationItemOutcome.Failed),
                Busy = finished.Count(AutomationItemOutcome.Busy),
                ExcludedAntiChurn = finished.Count(AutomationItemOutcome.ExcludedAntiChurn),
                NotAttempted = finished.Count(AutomationItemOutcome.NotAttempted),
            },
            ExpectedBytes = run.ItemsDeleted > 0
                ? run.ExpectedBytesDeleted
                : null,
            StartFreeBytes = run.StartFreeBytes,
            EndFreeBytes = run.EndFreeBytes,
            TargetFreeBytes = run.TargetFreeBytes,
            Link = Link(string.Create(CultureInfo.InvariantCulture, $"automation/runs/{run.Id:D}")),
            Titles = runTitles,
        };
    }

    private static NotificationRunStatus ToStatus(AutomationRunStatus status) =>
        status switch
        {
            AutomationRunStatus.Running => NotificationRunStatus.Running,
            AutomationRunStatus.Completed => NotificationRunStatus.Completed,
            AutomationRunStatus.Stopped => NotificationRunStatus.Stopped,
            AutomationRunStatus.Skipped => NotificationRunStatus.Skipped,
            AutomationRunStatus.Failed => NotificationRunStatus.Failed,
            AutomationRunStatus.Interrupted => NotificationRunStatus.Interrupted,
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown run status."),
        };

    private static List<UnresolvedSummary> Summarize(IReadOnlyList<NotificationAttempt> attempts, DateTimeOffset nowUtc) =>
        attempts
            .GroupBy(attempt => attempt.Library)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var oldest = group.Min(attempt => attempt.AttemptedUtc);

                return new UnresolvedSummary
                {
                    Library = group.Key,
                    Pending = group.Count(attempt => attempt.Outcome == DeletionAuditOutcome.Pending),
                    Incomplete = group.Count(attempt => attempt.Outcome == DeletionAuditOutcome.Incomplete),
                    FailedAfterSending = group.Count(attempt => attempt.Outcome == DeletionAuditOutcome.Failed),
                    OldestAge = oldest < nowUtc
                        ? nowUtc - oldest
                        : TimeSpan.Zero,
                };
            })
            .ToList();

    private Uri? Link(string route) =>
        configuration.LinkBaseUrl is { } linkBase
            ? new Uri(linkBase, route)
            : null;
}
