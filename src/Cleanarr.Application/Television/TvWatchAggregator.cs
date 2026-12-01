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

                        var ids = ParseIds(metadata);
                        resolved = Resolve(series, ids, bounded, out safelyOutsideLibrary);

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
                    var historyIds = ParseIds(group.Select(r => r.Guid));
                    resolved = Resolve(series, historyIds, bounded, out safelyOutsideLibrary);
                }

                if (resolved is null && !safelyOutsideLibrary && bounded.Count == 0)
                {
                    var titles = group
                        .Select(r => NormalizeTitle(r.GrandparentTitle))
                        .Where(t => t.Length > 0)
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();

                    if (titles.Length == 1)
                        bounded.AddRange(series
                            .Where(s => NormalizeTitle(s.Title) == titles[0])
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

    private static StableIds ParseIds(TautulliShowMetadata metadata) =>
        ParseIds(metadata.Guids.Append(metadata.Guid));

    private static StableIds ParseIds(IEnumerable<string?> guids)
    {
        HashSet<int> tvdb = [], tmdb = [];
        HashSet<string> imdb = new(StringComparer.OrdinalIgnoreCase);

        foreach (var guid in guids)
        {
            if (string.IsNullOrWhiteSpace(guid))
                continue;

            var clean = guid
                .Split('?')[0]
                .Trim();

            var match = Regex.Match(clean,
                @"(?:^|\.)(tvdb|thetvdb|tmdb|themoviedb|imdb)://([^/]+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));

            if (!match.Success)
                continue;

            var source = match
                .Groups[1]
                .Value
                .ToLowerInvariant();

            var value = match.Groups[2].Value;

            if (source == "imdb" &&
                Regex.IsMatch(value, @"^tt[0-9]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                imdb.Add(value);
            }
            else if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
            {
                if (source is "tvdb" or "thetvdb")
                    tvdb.Add(id);

                if (source is "tmdb" or "themoviedb")
                    tmdb.Add(id);
            }
        }

        return new(tvdb, tmdb, imdb);
    }

    private static int? Resolve(
        IReadOnlyList<SeriesScoringInput> series,
        StableIds ids,
        List<int> bounded,
        out bool safelyOutsideLibrary)
    {
        safelyOutsideLibrary = false;

        if (!ids.HasStableIdentifier)
            return null;

        var candidates = series
            .Where(s => MatchesStable(s.Identity, ids))
            .ToArray();

        bounded.AddRange(series
            .Where(s => MatchesAny(s.Identity, ids) || !HasComparableIdentifier(s.Identity, ids))
            .Select(s => s.Identity.SonarrId));

        if (candidates.Length == 0 && bounded.Count == 0)
            safelyOutsideLibrary = true;
        else if (candidates.Length == 1 && Consistent(candidates[0].Identity, ids))
            return candidates[0].Identity.SonarrId;

        return null;
    }

    private static string NormalizeTitle(string? title) =>
        string.IsNullOrWhiteSpace(title)
            ? string.Empty
            : Regex
                .Replace(title, @"[^a-zA-Z0-9]", string.Empty, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
                .ToLowerInvariant();

    private static bool MatchesStable(SeriesIdentity identity, StableIds ids) =>
        (ids.Tvdb.Count == 1 && identity.TvdbId is { } tvdb && ids.Tvdb.Contains(tvdb)) ||
        (ids.Tmdb.Count == 1 && identity.TmdbId is { } tmdb && ids.Tmdb.Contains(tmdb)) ||
        (ids.Imdb.Count == 1 && identity.ImdbId is { } imdb && ids.Imdb.Contains(imdb));

    private static bool MatchesAny(SeriesIdentity identity, StableIds ids) =>
        (identity.TvdbId is { } tvdb && ids.Tvdb.Contains(tvdb)) ||
        (identity.TmdbId is { } tmdb && ids.Tmdb.Contains(tmdb)) ||
        (identity.ImdbId is { } imdb && ids.Imdb.Contains(imdb));

    private static bool HasComparableIdentifier(SeriesIdentity identity, StableIds ids) =>
        (ids.Tvdb.Count > 0 && identity.TvdbId is > 0) ||
        (ids.Tmdb.Count > 0 && identity.TmdbId is > 0) ||
        (ids.Imdb.Count > 0 && !string.IsNullOrWhiteSpace(identity.ImdbId));

    private static bool Consistent(SeriesIdentity identity, StableIds ids) =>
        (identity.TvdbId is null ||
         ids.Tvdb.Count == 0 ||
         (ids.Tvdb.Count == 1 && ids.Tvdb.Contains(identity.TvdbId.Value))) &&
        (identity.TmdbId is null ||
         ids.Tmdb.Count == 0 ||
         (ids.Tmdb.Count == 1 && ids.Tmdb.Contains(identity.TmdbId.Value))) &&
        (identity.ImdbId is null || ids.Imdb.Count == 0 || (ids.Imdb.Count == 1 && ids.Imdb.Contains(identity.ImdbId)));

    private sealed record StableIds(IReadOnlySet<int> Tvdb, IReadOnlySet<int> Tmdb, IReadOnlySet<string> Imdb)
    {
        public bool HasStableIdentifier => Tvdb.Count == 1 || Tmdb.Count == 1 || Imdb.Count == 1;
    }
}
