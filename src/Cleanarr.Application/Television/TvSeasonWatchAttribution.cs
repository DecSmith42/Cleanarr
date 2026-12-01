using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

/// <summary>
///     The second pass of TV watch aggregation (design 06 section 7): attributes the rows already resolved to a series
///     to its seasons, by Plex season and episode numbers, but only after proving that Plex numbers the show the way
///     Sonarr does. Anything that cannot be proven leaves every season of the series unavailable, never zero plays.
/// </summary>
internal sealed class TvSeasonWatchAttribution(ITautulliClient client)
{
    /// <summary>
    ///     Builds each series' season activity. <paramref name="unavailable" /> holds the series whose series-level
    ///     activity is unavailable (their own findings explain why); <paramref name="rows" /> holds the in-window rows
    ///     resolved to each series, deduplicated by row ID; <paramref name="showKeys" /> the Plex show keys resolved
    ///     to each series.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, TvSeasonWatch>> AttributeAsync(
        IReadOnlyList<SeriesScoringInput> series,
        IReadOnlySet<int> unavailable,
        IReadOnlyDictionary<int, List<TautulliEpisodeHistoryRecord>> rows,
        IReadOnlyDictionary<int, HashSet<int>> showKeys,
        DateTimeOffset since,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Dictionary<int, TvSeasonWatch> result = [];

        foreach (var input in series)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = input.Identity.SonarrId;

            if (unavailable.Contains(id) || !rows.TryGetValue(id, out var seriesRows))
            {
                result[id] = TvSeasonWatch.Unavailable;

                continue;
            }

            // A series with no resolved rows needs no numbering check: every season has zero plays.
            if (seriesRows.Count == 0)
            {
                result[id] = new(new Dictionary<int, SeasonWatchAggregate>(), []);

                continue;
            }

            var sonarrEpisodes = input
                .Episodes
                .Select(e => (e.SeasonNumber, e.EpisodeNumber))
                .ToHashSet();

            if (seriesRows.Any(r => r.ParentMediaIndex is not >= 0 ||
                                    r.MediaIndex is not >= 0 ||
                                    !sonarrEpisodes.Contains((r.ParentMediaIndex.Value, r.MediaIndex.Value))))
            {
                result[id] = new(null,
                [
                    new(SeasonFindingCodes.WatchSeasonUnresolved,
                        "Some episode activity has no Plex season or episode number, or names an episode Sonarr does " +
                        "not have; season watch activity is unavailable for this series."),
                ]);

                continue;
            }

            if (!CouldHaveCandidate(input))
            {
                result[id] = new(null,
                [
                    new(SeasonFindingCodes.WatchSeasonNumberingUnverified,
                        "Season numbering was not checked, because no season of this series can be a candidate; " +
                        "season watch activity is unavailable for this series."),
                ]);

                continue;
            }

            if (!await NumberingAgreesAsync(input, showKeys.GetValueOrDefault(id) ?? [], cancellationToken)
                    .ConfigureAwait(false))
            {
                result[id] = new(null,
                [
                    new(SeasonFindingCodes.WatchSeasonNumberingUnverified,
                        "Plex and Sonarr season numbering could not be matched; season watch activity is unavailable " +
                        "for this series."),
                ]);

                continue;
            }

            var bySeason = seriesRows
                .GroupBy(r => r.ParentMediaIndex!.Value)
                .ToArray();

            result[id] = new(bySeason.ToDictionary(g => g.Key,
                g => new SeasonWatchAggregate(g.Count(),
                    g
                        .Select(r => r.UserId)
                        .Distinct()
                        .Count(),
                    g.Max(r => DateTimeOffset.FromUnixTimeSeconds(r.Date)),
                    since,
                    now)),
                [])
            {
                PlayedEpisodeCounts = bySeason.ToDictionary(g => g.Key,
                    g => g
                        .Select(r => r.MediaIndex!.Value)
                        .Distinct()
                        .Count()),
            };
        }

        return result;
    }

    /// <summary>
    ///     Whether any season of the series could still be a candidate, so children calls are made only where they can
    ///     matter. Seasons of the other series already carry a blocking identity, type or inventory finding.
    /// </summary>
    private static bool CouldHaveCandidate(SeriesScoringInput input) =>
        input.InventoryComplete &&
        input.Identity.TvdbId is > 0 &&
        input.SeriesType?.Trim() is { } type &&
        SeasonEligibilityEvaluator.SupportedSeriesTypes.Contains(type, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     Agreement requires every Plex episode of every resolved show key to exist in Sonarr under the same numbers,
    ///     and every Sonarr episode with a file to be in Plex under the same numbers (design 06 section 7.2). Any failed,
    ///     truncated or inconsistent read is "unverified", never "agreed".
    /// </summary>
    private async Task<bool> NumberingAgreesAsync(
        SeriesScoringInput input,
        IReadOnlySet<int> keys,
        CancellationToken cancellationToken)
    {
        if (keys.Count == 0)
            return false;

        var all = input
            .Episodes
            .Select(e => (e.SeasonNumber, e.EpisodeNumber))
            .ToHashSet();

        var stored = input
            .Episodes
            .Where(e => e.FileId is > 0)
            .Select(e => (e.SeasonNumber, e.EpisodeNumber))
            .ToHashSet();

        HashSet<(int Season, int Episode)> plex = [];

        try
        {
            foreach (var key in keys.Order())
            {
                var seasons = await client
                    .GetChildrenMetadataAsync(key, TautulliChildrenParent.Show, cancellationToken)
                    .ConfigureAwait(false);

                if (seasons.Any(s => s.ParentRatingKey != key) ||
                    seasons
                        .Select(s => s.MediaIndex)
                        .Distinct()
                        .Count() !=
                    seasons.Count)
                    return false;

                foreach (var season in seasons)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var episodes = await client
                        .GetChildrenMetadataAsync(season.RatingKey, TautulliChildrenParent.Season, cancellationToken)
                        .ConfigureAwait(false);

                    if (episodes.Any(e => e.ParentRatingKey != season.RatingKey ||
                                          e.ParentMediaIndex != season.MediaIndex))
                        return false;

                    foreach (var episode in episodes)
                    {
                        var pair = (season.MediaIndex, episode.MediaIndex);

                        if (!all.Contains(pair))
                            return false;

                        plex.Add(pair);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            // Untrusted exception text may contain a credential-bearing Tautulli URI; the finding explains it.
            return false;
        }

        return stored.IsSubsetOf(plex);
    }
}
