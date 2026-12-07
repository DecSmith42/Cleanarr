using System.Security.Cryptography;
using System.Text;
using Cleanarr.Domain.Television;
using Cleanarr.Plex;
using Cleanarr.Sonarr;
using Microsoft.Extensions.Options;

namespace Cleanarr.Application.Television;

public sealed record TvWatchResult(
    IReadOnlyDictionary<int, SeriesWatchAggregate> Aggregates,
    IReadOnlyDictionary<int, IReadOnlyList<SeriesFinding>> Findings,
    IReadOnlyList<RankingRunSourceFailure> Failures
)
{
    /// <summary>
    ///     Season watch activity keyed by Sonarr ID, only while season candidates are on. Its findings are season-only:
    ///     they are never added to <see cref="Findings" />, so whole-series ranking is unchanged.
    /// </summary>
    public IReadOnlyDictionary<int, TvSeasonWatch> Seasons { get; init; } = new Dictionary<int, TvSeasonWatch>();

    /// <summary>
    ///     The Plex accounts with at least one episode play of each series in the window, keyed by Sonarr ID, for exactly
    ///     the series in <see cref="Aggregates" />. User activity data for the requester watch signal (design 09 §4.5):
    ///     it stays in memory for one ranking run and is never logged or persisted.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlySet<long>> ViewerAccounts { get; init; } =
        new Dictionary<int, IReadOnlySet<long>>();

    /// <summary>
    ///     The series in <see cref="ViewerAccounts" /> with an episode play in the window by Tautulli's built-in Local user
    ///     (<c>user_id</c> 0, unauthenticated sessions), which could be anyone's, so a requested series' requester summary
    ///     is unavailable. Account 0 is never listed in <see cref="ViewerAccounts" />.
    /// </summary>
    public IReadOnlySet<int> UnattributedPlaySonarrIds { get; init; } = new HashSet<int>();
}

public interface ITvWatchAggregator
{
    Task<TvWatchResult> GatherAsync(
        IReadOnlyList<SeriesScoringInput> series,
        SeriesPolicy policy,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Correlates Tautulli episode history with Sonarr series by each show's stable identifiers. When Tautulli can no
///     longer describe a show key and the history GUIDs name no identifier, the show is looked up in Plex through its
///     episodes' <c>plex://episode/</c> GUIDs (see <see cref="TvPlexShowLookup" />); without a Plex client that step is
///     skipped.
/// </summary>
public sealed class TvWatchAggregator(
    ITautulliClient client,
    ITvIdentityMappingCache cache,
    IOptions<TautulliOptions> tautulliOptions,
    IOptions<SonarrOptions> sonarrOptions,
    IPlexClient? plex = null,
    ILogger<TvWatchAggregator>? logger = null
) : ITvWatchAggregator
{
    public async Task<TvWatchResult> GatherAsync(
        IReadOnlyList<SeriesScoringInput> series,
        SeriesPolicy policy,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var since = now - policy.WatchLookbackWindow;
        var rows = series.ToDictionary(s => s.Identity.SonarrId, _ => new List<TautulliEpisodeHistoryRecord>());
        var showKeys = series.ToDictionary(s => s.Identity.SonarrId, _ => new HashSet<int>());
        Dictionary<int, IReadOnlyList<SeriesFinding>> findings = [];
        List<RankingRunSourceFailure> failures = [];
        var instance = SourceInstance();
        var hasUnresolvedHistory = false;

        try
        {
            var history = await client
                .GetEpisodeHistoryAsync(since, cancellationToken)
                .ConfigureAwait(false);

            if (history
                .GroupBy(r => r.RowId)
                .Any(g => g
                              .Distinct()
                              .Count() >
                          1))
                throw new InvalidOperationException("Conflicting history rows.");

            var valid = history
                .DistinctBy(r => r.RowId)
                .ToArray();

            if (valid.Any(r =>
                    r.RowId <= 0 ||
                    r.UserId is not >= 0 ||
                    r.GrandparentRatingKey is not > 0 ||
                    !string.Equals(r.MediaType, "episode", StringComparison.OrdinalIgnoreCase) ||
                    r.Date <= 0))
                throw new InvalidOperationException("Incomplete episode ancestry or activity identity.");

            var inWindow = valid
                .Where(r => ActivityUtc(r) >= since && ActivityUtc(r) <= now)
                .ToArray();

            List<ShowGroup> groups = [];

            foreach (var group in inWindow.GroupBy(r => r.GrandparentRatingKey!.Value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = new ShowGroup(group);
                groups.Add(state);

                try
                {
                    var sourceKey = group.Key.ToString(CultureInfo.InvariantCulture);

                    var cached = instance is null
                        ? null
                        : await cache
                            .GetAsync(instance, sourceKey, cancellationToken)
                            .ConfigureAwait(false);

                    if (cached is not null &&
                        cached.ValidatedUtc <= now &&
                        now - cached.ValidatedUtc <= policy.DataFreshnessThreshold)
                    {
                        var matches = series
                            .Where(s => s.Identity.TmdbId == cached.TmdbId &&
                                        (cached.TvdbId is null || s.Identity.TvdbId == cached.TvdbId))
                            .ToArray();

                        if (matches.Length == 1 && matches[0].Identity.SonarrId == cached.SonarrId)
                            state.Resolved = cached.SonarrId;
                    }

                    if (state.Resolved is null)
                    {
                        var metadata = await client
                            .GetShowMetadataAsync(group.Key, cancellationToken)
                            .ConfigureAwait(false);

                        if (metadata.RatingKey != group.Key || metadata.MediaType != "show")
                            throw new InvalidOperationException("Show ancestry identity mismatch.");

                        var ids = TvShowAncestry.ParseIds(metadata);
                        state.Resolved = TvShowAncestry.Resolve(series, ids, state.Bounded, out var outside);
                        state.SafelyOutsideLibrary = outside;

                        if (state.Resolved is { } id)
                            await SaveMappingAsync(instance, sourceKey, id, series, now, cancellationToken)
                                .ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
                {
                    // Untrusted exception text may contain a credential-bearing Tautulli URI.
                }

                if (state.NeedsFallback)
                {
                    var historyIds = TvShowAncestry.ParseIds(group.Select(r => r.Guid));
                    state.Resolved = TvShowAncestry.Resolve(series, historyIds, state.Bounded, out var outside);
                    state.SafelyOutsideLibrary = outside;
                }
            }

            await ResolveThroughPlexAsync(groups, series, instance, now, cancellationToken)
                .ConfigureAwait(false);

            foreach (var state in groups)
            {
                var group = state.Rows;

                if (state.NeedsFallback)
                    state.Bounded.AddRange(TitleBounds(group, series));

                if (state.Resolved is { } resolvedId)
                {
                    rows[resolvedId]
                        .AddRange(group);

                    // A show resolved through Plex is checked for season numbering under its current key: Plex no
                    // longer knows the history's key.
                    showKeys[resolvedId]
                        .Add(state.CurrentShowKey ?? group.Key);
                }
                else if (!state.SafelyOutsideLibrary)
                {
                    hasUnresolvedHistory = true;

                    foreach (var id in state.Bounded.Distinct())
                        findings[id] =
                        [
                            new("watch-identity-unresolved",
                                "Episode history could not be correlated safely; no-plays cannot be inferred."),
                        ];
                }
            }

            if (hasUnresolvedHistory)
                failures.Add(Failure(now, "Some episode activity has unresolved or ambiguous series ancestry."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            foreach (var id in rows.Keys)
                findings[id] = [new("watch-history-unavailable", "Complete TV episode history is unavailable.")];

            failures.Add(Failure(now, "TV episode history is unavailable or incomplete."));
        }

        // Season attribution runs only while season candidates are on, so no children call is made otherwise.
        var seasons = policy.Season.EnableSeasonCandidates
            ? await new TvSeasonWatchAttribution(client)
                .AttributeAsync(series,
                    findings.Keys.ToHashSet(),
                    rows,
                    showKeys,
                    since,
                    now,
                    cancellationToken)
                .ConfigureAwait(false)
            : new Dictionary<int, TvSeasonWatch>();

        return new(rows
                .Where(p => !findings.ContainsKey(p.Key))
                .ToDictionary(p => p.Key,
                    p => new SeriesWatchAggregate(p.Value.Count,
                        p
                            .Value
                            .Select(r => r.UserId)
                            .Distinct()
                            .Count(),
                        p.Value.Count == 0
                            ? null
                            : p.Value.Max(ActivityUtc),
                        since,
                        now)),
            findings,
            failures)
        {
            Seasons = seasons,
            ViewerAccounts = rows
                .Where(p => !findings.ContainsKey(p.Key))
                .ToDictionary(p => p.Key,
                    IReadOnlySet<long> (p) => p
                        .Value
                        .Where(r => r.UserId is > 0)
                        .Select(r => (long)r.UserId!.Value)
                        .ToHashSet()),
            UnattributedPlaySonarrIds = rows
                .Where(p => !findings.ContainsKey(p.Key) && p.Value.Any(r => r.UserId == 0))
                .Select(p => p.Key)
                .ToHashSet(),
        };
    }

    /// <summary>
    ///     Looks up in Plex every show that would otherwise fall to the title step, and resolves the GUIDs Plex holds for
    ///     its current show by the usual strict rules. A resolution is cached under the history's show key, so later runs
    ///     resolve it from the cache. Logs one information line of outcome counts, with no key, title or GUID.
    /// </summary>
    private async Task ResolveThroughPlexAsync(
        IReadOnlyList<ShowGroup> groups,
        IReadOnlyList<SeriesScoringInput> series,
        string? instance,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (plex is null)
            return;

        var pending = groups
            .Where(g => g.NeedsFallback)
            .Select(g => (Group: g, Guids: TvPlexShowLookup.EpisodeGuids(g.Rows)))
            .Where(p => p.Guids.Count > 0)
            .ToArray();

        if (pending.Length == 0)
            return;

        var results = await new TvPlexShowLookup(plex)
            .LookupAsync(pending.ToDictionary(p => p.Group.Rows.Key, p => p.Guids), cancellationToken)
            .ConfigureAwait(false);

        int resolved = 0, notFound = 0, unexpected = 0, noIdentifiers = 0, ambiguous = 0, outsideLibrary = 0, failed = 0;

        foreach (var (group, _) in pending)
        {
            var result = results.GetValueOrDefault(group.Rows.Key) ?? TvPlexLookupResult.Of(TvPlexLookupOutcome.Failed);

            switch (result.Outcome)
            {
                case TvPlexLookupOutcome.NotFound:
                    notFound++;

                    continue;
                case TvPlexLookupOutcome.Unexpected:
                    unexpected++;

                    continue;
                case TvPlexLookupOutcome.Failed:
                    failed++;

                    continue;
            }

            var ids = TvShowAncestry.ParseIds(result.Guids);

            if (ids.HasAnyIdentifier && !ids.HasStableIdentifier)
            {
                // Conflicting identifiers (two of one kind) resolve nothing, but every series they could name, and every
                // series the title names, may own this history: all of them stay unresolved, none gets zero plays.
                group.Bounded.AddRange(TvShowAncestry.PossiblyNamedBy(series, ids));
                group.Bounded.AddRange(TitleBounds(group.Rows, series));
                ambiguous++;

                continue;
            }

            if (!ids.HasStableIdentifier)
            {
                // No external GUID at all: Resolve could not decide, and the title step still bounds it.
                noIdentifiers++;

                continue;
            }

            group.Resolved = TvShowAncestry.Resolve(series, ids, group.Bounded, out var outside);
            group.SafelyOutsideLibrary = outside;

            if (group.Resolved is not { } id)
            {
                if (outside)
                    outsideLibrary++;
                else
                    ambiguous++;

                continue;
            }

            resolved++;
            group.CurrentShowKey = result.ShowKey;

            try
            {
                await SaveMappingAsync(instance,
                        group.Rows.Key.ToString(CultureInfo.InvariantCulture),
                        id,
                        series,
                        now,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
            {
                // The resolution stands for this run; the next run looks the show up again.
            }
        }

        logger?.LogInformation(
            "Plex show lookup for stale TV history: {Resolved} resolved, {NotFound} not found, {Unexpected} unexpected " +
            "results, {NoIdentifiers} without a usable identifier, {Ambiguous} ambiguous, {OutsideLibrary} outside the " +
            "library, {Failed} failed.",
            resolved,
            notFound,
            unexpected,
            noIdentifiers,
            ambiguous,
            outsideLibrary,
            failed);
    }

    /// <summary>The series whose title matches the history's one show title; titles only bound, never resolve.</summary>
    private static IEnumerable<int> TitleBounds(
        IEnumerable<TautulliEpisodeHistoryRecord> group,
        IReadOnlyList<SeriesScoringInput> series)
    {
        var titles = group
            .Select(r => TvShowAncestry.NormalizeTitle(r.GrandparentTitle))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return titles.Length == 1
            ? series
                .Where(s => TvShowAncestry.NormalizeTitle(s.Title) == titles[0])
                .Select(s => s.Identity.SonarrId)
            : [];
    }

    private async Task SaveMappingAsync(
        string? instance,
        string sourceKey,
        int sonarrId,
        IReadOnlyList<SeriesScoringInput> series,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (instance is not null &&
            series.Single(s => s.Identity.SonarrId == sonarrId)
                .Identity is { TmdbId: { } tmdbId } identity)
            await cache
                .SaveAsync(new(instance, sourceKey, sonarrId, identity.TvdbId, tmdbId, now), cancellationToken)
                .ConfigureAwait(false);
    }

    private static DateTimeOffset ActivityUtc(TautulliEpisodeHistoryRecord row) =>
        DateTimeOffset.FromUnixTimeSeconds(row.Date);

    private string? SourceInstance()
    {
        if (!Uri.TryCreate(tautulliOptions.Value.BaseUrl, UriKind.Absolute, out var tautulli) ||
            !Uri.TryCreate(sonarrOptions.Value.BaseUrl, UriKind.Absolute, out var sonarr))
            return null;

        var input = $"tautulli-show:{tautulli.GetLeftPart(UriPartial.Path).TrimEnd('/')}\n" +
                    $"sonarr-series:{sonarr.GetLeftPart(UriPartial.Path).TrimEnd('/')}";

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>One show key's in-window history rows and how far they have been resolved.</summary>
    private sealed class ShowGroup(IGrouping<int, TautulliEpisodeHistoryRecord> rows)
    {
        public IGrouping<int, TautulliEpisodeHistoryRecord> Rows { get; } = rows;

        public int? Resolved { get; set; }

        /// <summary>Every series the show could still be.</summary>
        public List<int> Bounded { get; } = [];

        public bool SafelyOutsideLibrary { get; set; }

        /// <summary>The show's current Plex key, when it was resolved through Plex.</summary>
        public int? CurrentShowKey { get; set; }

        /// <summary>Nothing has resolved, bounded or excluded the show yet.</summary>
        public bool NeedsFallback => Resolved is null && !SafelyOutsideLibrary && Bounded.Count == 0;
    }

    private static RankingRunSourceFailure Failure(DateTimeOffset now, string message) =>
        new()
        {
            Source = "Tautulli",
            ErrorMessage = message,
            OccurredUtc = now,
        };
}
