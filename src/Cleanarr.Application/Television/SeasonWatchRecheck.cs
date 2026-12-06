using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

/// <summary>
///     The targeted watch recheck before a season deletion (design 06 O5, PR 6c). It reads Tautulli's current activity
///     and then its episode history since the ranking's watch as-of time, resolves each Plex show key by the ranking's
///     own rules, and attributes the series' rows and live episode sessions to seasons through
///     <see cref="TvSeasonWatchAttribution" />, so the same numbering proof applies. A play of the season, finished or
///     still in progress, refuses; so does anything that cannot be read or proven, never read as no plays.
/// </summary>
internal sealed class SeasonWatchRecheck(ITautulliClient client)
{
    public const string WatchedReason =
        "season-watched-since-ranking: Tautulli reports plays of this season since the TV ranking; run TV ranking " +
        "again before deleting.";

    public const string UnavailableReason =
        "season-watch-recheck-unavailable: Tautulli episode history since the TV ranking, or its current activity, " +
        "could not be read completely, so new plays of this season cannot be ruled out.";

    public const string UnresolvedReason =
        "season-watch-recheck-unresolved: Episode activity since the TV ranking could not be matched safely to a " +
        "series and season, so new plays of this season cannot be ruled out.";

    /// <summary>
    ///     How far before the ranking history is read. Tautulli dates a row by when the session started and records it
    ///     when it stops, so a session that spanned the ranking was not in its history but is dated before it.
    /// </summary>
    internal static readonly TimeSpan SpanningSessionMargin = TimeSpan.FromDays(1);

    /// <summary>Allowance for the Tautulli host's clock running behind Cleanarr's when comparing stop times.</summary>
    internal static readonly TimeSpan ClockSkewAllowance = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     The refusal reasons for deleting <paramref name="seasonNumber" /> of <paramref name="series" /> (the current,
    ///     revalidated input), given the ranked watch as-of time. Empty when no play of the season since the ranking is
    ///     found and every newer row is proven to belong to another show or another season.
    /// </summary>
    public async Task<IReadOnlyList<string>> CheckAsync(
        SeriesScoringInput series,
        int seasonNumber,
        DateTimeOffset rankedAsOfUtc,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var asOf = rankedAsOfUtc.ToUniversalTime();
        var readFrom = asOf - SpanningSessionMargin;
        IReadOnlyList<TautulliActivitySession> activity;
        IReadOnlyList<TautulliEpisodeHistoryRecord> history;

        try
        {
            // Activity first: a session that stops between the two reads is then in the history read, not in neither.
            activity = await client
                .GetActivityAsync(cancellationToken)
                .ConfigureAwait(false);

            history = await client
                .GetEpisodeHistoryAsync(readFrom, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            // Untrusted exception text may contain a credential-bearing Tautulli URI; the reason is fixed text.
            return [UnavailableReason];
        }

        var readFromUnix = readFrom.ToUnixTimeSeconds();
        var asOfUnix = asOf.ToUnixTimeSeconds();
        var stoppedCutoffUnix = (asOf - ClockSkewAllowance).ToUnixTimeSeconds();

        // A row is new when it started at or after the ranking, or stopped (or has no stop time) after it.
        var fresh = history
            .Where(row => row is not null &&
                          row.Date >= readFromUnix &&
                          (row.Date >= asOfUnix || row.Stopped is not { } stopped || stopped >= stoppedCutoffUnix))
            .ToArray();

        if (fresh
                .GroupBy(row => row.RowId)
                .Any(group => group
                                  .Distinct()
                                  .Count() >
                              1))
            return [UnavailableReason];

        // A live session is a play in progress: Tautulli adds it to history only when it stops. Only episodes count;
        // a movie or track playing says nothing about the season.
        var live = activity
            .Where(session => string.Equals(session.MediaType, "episode", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (fresh.Length == 0 && live.Length == 0)
            return [];

        if (live.Any(session => session.GrandparentRatingKey is not > 0))
            return [UnresolvedReason];

        fresh = fresh
            .DistinctBy(row => row.RowId)
            .ToArray();

        if (fresh.Any(row => row.RowId <= 0 ||
                             row.GrandparentRatingKey is not > 0 ||
                             !string.Equals(row.MediaType, "episode", StringComparison.OrdinalIgnoreCase)))
            return [UnresolvedReason];

        var nowUnix = now
            .ToUniversalTime()
            .ToUnixTimeSeconds();

        // Live sessions join the rows dated now, still running. Attribution reads their indexes, user and date only.
        var rows = fresh
            .Concat(live.Select(session => new TautulliEpisodeHistoryRecord
            {
                Date = nowUnix,
                Started = nowUnix,
                UserId = session.UserId,
                RatingKey = session.RatingKey,
                GrandparentRatingKey = session.GrandparentRatingKey,
                ParentMediaIndex = session.ParentMediaIndex,
                MediaIndex = session.MediaIndex,
                GrandparentTitle = session.GrandparentTitle,
                Guid = session.Guid,
                MediaType = session.MediaType,
            }))
            .ToArray();

        var sonarrId = series.Identity.SonarrId;
        List<TautulliEpisodeHistoryRecord> seriesRows = [];
        HashSet<int> showKeys = [];

        foreach (var group in rows.GroupBy(row => row.GrandparentRatingKey!.Value))
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (await ClassifyShowAsync(series, group.Key, group.ToArray(), cancellationToken)
                        .ConfigureAwait(false))
            {
                case ShowMatch.ThisSeries:
                    seriesRows.AddRange(group);
                    showKeys.Add(group.Key);

                    break;

                case ShowMatch.AnotherShow:
                    break;

                default:
                    return [UnresolvedReason];
            }
        }

        if (seriesRows.Count == 0)
            return [];

        var attribution = await new TvSeasonWatchAttribution(client)
            .AttributeAsync([series],
                new HashSet<int>(),
                new Dictionary<int, List<TautulliEpisodeHistoryRecord>>
                {
                    [sonarrId] = seriesRows,
                },
                new Dictionary<int, HashSet<int>>
                {
                    [sonarrId] = showKeys,
                },
                asOf,
                now,
                cancellationToken)
            .ConfigureAwait(false);

        if (!attribution.TryGetValue(sonarrId, out var watch) || watch.Aggregates is not { } seasons)
            return [UnresolvedReason];

        return seasons.ContainsKey(seasonNumber)
            ? [WatchedReason]
            : [];
    }

    /// <summary>
    ///     Resolves one Plex show key against the series alone, by its show metadata and then, only when that cannot be
    ///     read or names no identifier at all, by the rows' own GUIDs. Only identifiers resolve a show to the series.
    ///     When neither names any identifier, the rows' title bounds it as in watch aggregation: one shared title that
    ///     differs from the series' title is another show; no title, several titles, or the series' own title stays
    ///     unresolved. Identifiers that conflict (two of one kind) never fall through to a weaker source.
    /// </summary>
    private async Task<ShowMatch> ClassifyShowAsync(
        SeriesScoringInput series,
        int showKey,
        IReadOnlyCollection<TautulliEpisodeHistoryRecord> rows,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<SeriesScoringInput> candidates = [series];
        List<int> bounded = [];
        int? resolved = null;
        var outside = false;

        try
        {
            var metadata = await client
                .GetShowMetadataAsync(showKey, cancellationToken)
                .ConfigureAwait(false);

            if (metadata.RatingKey == showKey &&
                string.Equals(metadata.MediaType, "show", StringComparison.OrdinalIgnoreCase))
            {
                var ids = TvShowAncestry.ParseIds(metadata);

                if (ids.HasAnyIdentifier && !ids.HasStableIdentifier)
                    return ShowMatch.Unresolved;

                resolved = TvShowAncestry.Resolve(candidates, ids, bounded, out outside);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            // Falls back to the rows' GUIDs below; untrusted exception text is never kept.
        }

        if (resolved is null && !outside && bounded.Count == 0)
        {
            var ids = TvShowAncestry.ParseIds(rows.Select(row => row.Guid));

            if (ids.HasAnyIdentifier && !ids.HasStableIdentifier)
                return ShowMatch.Unresolved;

            resolved = TvShowAncestry.Resolve(candidates, ids, bounded, out outside);
        }

        if (resolved == series.Identity.SonarrId)
            return ShowMatch.ThisSeries;

        if (outside)
            return ShowMatch.AnotherShow;

        if (bounded.Count > 0)
            return ShowMatch.Unresolved;

        var titles = rows
            .Select(row => TvShowAncestry.NormalizeTitle(row.GrandparentTitle))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return titles is [{ Length: > 0 } title] &&
               !string.Equals(title, TvShowAncestry.NormalizeTitle(series.Title), StringComparison.Ordinal)
            ? ShowMatch.AnotherShow
            : ShowMatch.Unresolved;
    }

    private enum ShowMatch
    {
        Unresolved,
        ThisSeries,
        AnotherShow,
    }
}
