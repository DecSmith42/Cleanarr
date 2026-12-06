using System.Security.Cryptography;
using System.Text;
using Cleanarr.Domain.Television;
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

public sealed class TvWatchAggregator(
    ITautulliClient client,
    ITvIdentityMappingCache cache,
    IOptions<TautulliOptions> tautulliOptions,
    IOptions<SonarrOptions> sonarrOptions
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

            foreach (var group in inWindow.GroupBy(r => r.GrandparentRatingKey!.Value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                int? resolved = null;
                var bounded = new List<int>();
                var safelyOutsideLibrary = false;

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
                            resolved = cached.SonarrId;
                    }

                    if (resolved is null)
                    {
                        var metadata = await client
                            .GetShowMetadataAsync(group.Key, cancellationToken)
                            .ConfigureAwait(false);

                        if (metadata.RatingKey != group.Key || metadata.MediaType != "show")
                            throw new InvalidOperationException("Show ancestry identity mismatch.");

                        var ids = TvShowAncestry.ParseIds(metadata);
                        resolved = TvShowAncestry.Resolve(series, ids, bounded, out safelyOutsideLibrary);

                        if (resolved is { } id &&
                            instance is not null &&
                            series.Single(s => s.Identity.SonarrId == id)
                                .Identity is { TmdbId: { } tmdbId } identity)
                            await cache
                                .SaveAsync(new(instance, sourceKey, id, identity.TvdbId, tmdbId, now),
                                    cancellationToken)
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

                if (resolved is null && !safelyOutsideLibrary && bounded.Count == 0)
                {
                    var historyIds = TvShowAncestry.ParseIds(group.Select(r => r.Guid));
                    resolved = TvShowAncestry.Resolve(series, historyIds, bounded, out safelyOutsideLibrary);
                }

                if (resolved is null && !safelyOutsideLibrary && bounded.Count == 0)
                {
                    var titles = group
                        .Select(r => TvShowAncestry.NormalizeTitle(r.GrandparentTitle))
                        .Where(t => t.Length > 0)
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();

                    if (titles.Length == 1)
                        bounded.AddRange(series
                            .Where(s => TvShowAncestry.NormalizeTitle(s.Title) == titles[0])
                            .Select(s => s.Identity.SonarrId));
                }

                if (resolved is { } resolvedId)
                {
                    rows[resolvedId]
                        .AddRange(group);

                    showKeys[resolvedId]
                        .Add(group.Key);
                }
                else if (!safelyOutsideLibrary)
                {
                    hasUnresolvedHistory = true;

                    foreach (var id in bounded.Distinct())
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

    private static RankingRunSourceFailure Failure(DateTimeOffset now, string message) =>
        new()
        {
            Source = "Tautulli",
            ErrorMessage = message,
            OccurredUtc = now,
        };
}
