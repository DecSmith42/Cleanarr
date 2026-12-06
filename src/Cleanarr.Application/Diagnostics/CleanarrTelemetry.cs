namespace Cleanarr.Application.Diagnostics;

public static class CleanarrTelemetry
{
    public const string ActivitySourceName = "Cleanarr.Application";
    public const string MeterName = "Cleanarr.Application";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
    public static readonly Meter Meter = new(MeterName);

    public static readonly Counter<long> RankingRunsStarted =
        Meter.CreateCounter<long>("cleanarr.ranking.runs.started", "run", "Ranking runs started.");

    public static readonly Counter<long> RankingRunsCompleted =
        Meter.CreateCounter<long>("cleanarr.ranking.runs.completed", "run", "Ranking runs completed.");

    public static readonly Counter<long> RankingRunsFailed =
        Meter.CreateCounter<long>("cleanarr.ranking.runs.failed", "run", "Ranking runs failed.");

    public static readonly Counter<long> RankingRunsCancelled =
        Meter.CreateCounter<long>("cleanarr.ranking.runs.cancelled", "run", "Ranking runs cancelled.");

    public static readonly Counter<long> RankingRunsSkipped = Meter.CreateCounter<long>("cleanarr.ranking.runs.skipped",
        "run",
        "Scheduled ranking runs skipped due to overlap.");

    public static readonly UpDownCounter<long> ActiveRankingRuns =
        Meter.CreateUpDownCounter<long>("cleanarr.ranking.runs.active", "run", "Ranking runs currently in progress.");

    public static readonly Histogram<double> RankingRunDuration =
        Meter.CreateHistogram<double>("cleanarr.ranking.run.duration", "s", "Ranking run duration.");

    // Automation metrics carry the library, mode, trigger, outcome and reason only: never titles or IDs.
    public static readonly Counter<long> AutomationRunsStarted =
        Meter.CreateCounter<long>("cleanarr.automation.runs.started", "run", "Automation runs started.");

    public static readonly Counter<long> AutomationRunsCompleted =
        Meter.CreateCounter<long>("cleanarr.automation.runs.completed", "run", "Automation runs completed.");

    public static readonly Counter<long> AutomationRunsStopped =
        Meter.CreateCounter<long>("cleanarr.automation.runs.stopped", "run", "Automation runs stopped early.");

    public static readonly Counter<long> AutomationRunsSkipped =
        Meter.CreateCounter<long>("cleanarr.automation.runs.skipped", "run", "Automation runs skipped and recorded.");

    public static readonly Counter<long> AutomationRunsFailed =
        Meter.CreateCounter<long>("cleanarr.automation.runs.failed", "run", "Automation runs failed.");

    public static readonly Counter<long> AutomationItems =
        Meter.CreateCounter<long>("cleanarr.automation.items", "item", "Automation run items recorded.");

    public static readonly Histogram<long> AutomationExpectedBytes =
        Meter.CreateHistogram<long>("cleanarr.automation.bytes.expected",
            "By",
            "Expected bytes of each started automation run's plan.");

    public static readonly Gauge<long> AutomationBlocked =
        Meter.CreateGauge<long>("cleanarr.automation.blocked",
            "attempt",
            "Unresolved deletion attempts per library, when last read.");

    public static readonly Histogram<long> RankingCandidateCount =
        Meter.CreateHistogram<long>("cleanarr.ranking.candidates", "movie", "Candidates processed by ranking runs.");

    // Notification metrics carry the channel kind, event kind and category only: never a URL, title or ID.
    public const string NotificationTickActivityName = "cleanarr.notifications.tick";

    public static readonly Counter<long> NotificationsSent =
        Meter.CreateCounter<long>("cleanarr.notifications.sent", "send", "Notification sends a receiver accepted.");

    public static readonly Counter<long> NotificationsFailed =
        Meter.CreateCounter<long>("cleanarr.notifications.failed", "send", "Notification send attempts that failed.");

    public static readonly Counter<long> NotificationsSuppressed =
        Meter.CreateCounter<long>("cleanarr.notifications.suppressed",
            "event",
            "Notification events not sent on their own: expired, held for a digest, or disabled.");
}
