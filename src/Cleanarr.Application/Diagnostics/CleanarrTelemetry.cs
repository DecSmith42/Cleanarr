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

    public static readonly Histogram<long> RankingCandidateCount =
        Meter.CreateHistogram<long>("cleanarr.ranking.candidates", "movie", "Candidates processed by ranking runs.");
}
