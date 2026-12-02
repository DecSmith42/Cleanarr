using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

/// <summary>The season rows of one TV run and their diagnostic counts.</summary>
public sealed record TvSeasonRankingResult(IReadOnlyList<TvSeasonRankingItem> Items, TvSeasonDiagnostics Diagnostics);

/// <summary>
///     Evaluates every season of every ranked series against that series' finished evaluation (design 06 section 8.1).
///     It adds no source and reads nothing: the inputs come from the series inputs and the run's season watch activity.
/// </summary>
public static class TvSeasonRanking
{
    public static TvSeasonRankingResult Evaluate(
        IReadOnlyList<SeriesEvaluation> series,
        IReadOnlyDictionary<int, TvSeasonWatch> seasonWatch,
        SeriesPolicy policy,
        IReadOnlyList<SeriesProtectionRule> rules,
        DateTimeOffset now,
        Action<int, int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(seasonWatch);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(rules);

        var evaluator = new SeasonEvaluator();
        List<(SeasonEvaluation Evaluation, int PlayedEpisodes)> evaluations = [];

        for (var index = 0; index < series.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Invoke(index + 1, series.Count);

            var seriesEvaluation = series[index];
            var input = seriesEvaluation.Input;
            var watch = seasonWatch.GetValueOrDefault(input.Identity.SonarrId) ?? TvSeasonWatch.Unavailable;

            foreach (var season in SeasonScoringInput.FromSeries(input, watch.Aggregates, watch.Findings))
            {
                // A season of a series whose activity is available, with no rows, has zero plays in the complete window.
                var seasonInput = watch.Aggregates is null || season.Watch is not null
                    ? season
                    : season with
                    {
                        Watch = ZeroPlays(input.Watch, now, policy),
                    };

                evaluations.Add((evaluator.Evaluate(seasonInput, seriesEvaluation, policy, rules, now),
                    watch.PlayedEpisodeCounts.GetValueOrDefault(season.Key.SeasonNumber)));
            }
        }

        var items = evaluations
            .Select(e => TvSeasonMapping.ToItem(e.Evaluation))
            .OrderBy(i => i.SonarrId)
            .ThenBy(i => i.SeasonNumber)
            .ToArray();

        return new(items, Diagnostics(series, evaluations));
    }

    /// <summary>
    ///     A zero aggregate over the series window. The series aggregate is available whenever season activity is, so
    ///     its window is used; the fallback is the policy window ending now.
    /// </summary>
    private static SeasonWatchAggregate ZeroPlays(
        SeriesWatchAggregate? seriesWatch,
        DateTimeOffset now,
        SeriesPolicy policy) =>
        seriesWatch is { } watch
            ? new(0, 0, null, watch.WindowStartUtc, watch.AsOfUtc)
            : new(0, 0, null, now - policy.WatchLookbackWindow, now);

    private static TvSeasonDiagnostics Diagnostics(
        IReadOnlyList<SeriesEvaluation> series,
        IReadOnlyList<(SeasonEvaluation Evaluation, int PlayedEpisodes)> evaluations)
    {
        var numberingOnly = evaluations.Count(e => OnlyBlockers(e.Evaluation,
            SeasonFindingCodes.WatchSeasonNumberingUnverified,
            SeasonFindingCodes.WatchUnavailable));

        var sharedOnly = evaluations.Count(e => OnlyBlockers(e.Evaluation, SeasonFindingCodes.FileSpansSeasons));

        var bytes = series
            .Select(s => s.Input)
            .Where(s => s.InventoryComplete &&
                        (string.Equals(s.SeriesType?.Trim(), "daily", StringComparison.OrdinalIgnoreCase) ||
                         s
                             .Episodes
                             .Select(e => e.SeasonNumber)
                             .Where(n => n > 0)
                             .Distinct()
                             .Count() <=
                         1))
            .Aggregate(0L,
                (total, s) => s.StoredBytes > long.MaxValue - total
                    ? long.MaxValue
                    : total + Math.Max(0, s.StoredBytes));

        var playsInOneEpisode = evaluations.Count(e => e.Evaluation.CanRecommend &&
                                                       e.Evaluation.Input.Watch is { EpisodePlays: > 0 } &&
                                                       e.PlayedEpisodes == 1);

        return new(numberingOnly, sharedOnly, bytes, playsInOneEpisode);
    }

    /// <summary>
    ///     Whether the season's eligibility blockers include the first code and nothing outside the given codes.
    /// </summary>
    private static bool OnlyBlockers(SeasonEvaluation evaluation, string required, params string[] alsoAllowed)
    {
        var codes = evaluation
            .EligibilityFindings
            .Select(f => f.Code)
            .ToHashSet(StringComparer.Ordinal);

        return codes.Contains(required) && codes.All(c => c == required || alsoAllowed.Contains(c));
    }
}

internal static class TvSeasonGrouping
{
    /// <summary>Groups season rows by series, in season-number order, keeping only series still shown.</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<TvSeasonRankingItem>> BySeries(
        IReadOnlyList<TvSeasonRankingItem> seasons,
        IReadOnlyList<TvRankingItem> shown)
    {
        var ids = shown
            .Select(s => s.SonarrId)
            .ToHashSet();

        return seasons
            .Where(s => ids.Contains(s.SonarrId))
            .GroupBy(s => s.SonarrId)
            .ToDictionary(g => g.Key,
                IReadOnlyList<TvSeasonRankingItem> (g) => g
                    .OrderBy(s => s.SeasonNumber)
                    .ToArray());
    }
}
