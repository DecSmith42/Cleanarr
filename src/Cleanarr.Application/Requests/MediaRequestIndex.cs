using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Requests;

/// <summary>
///     The request data of one series.
/// </summary>
/// <param name="Summary">
///     The series' counted requests, or null when the series is unverifiable. Null is unavailable data, never zero
///     requests.
/// </param>
/// <param name="Conflict">
///     Whether an in-window request's TVDb and TMDb TV identities point at different series, or at more than one, with
///     this series among them.
/// </param>
/// <param name="Unverifiable">
///     Whether an in-window request could belong to this series but cannot be matched to it, because the series has no
///     TMDb TV ID and the request has no TVDb ID.
/// </param>
/// <param name="LatestRequester">The requester of the latest request in <paramref name="Summary" />, if any.</param>
public sealed record TvRequestMatch(
    RequestHistorySummary? Summary,
    bool Conflict,
    bool Unverifiable,
    SeerrRequester? LatestRequester
);

/// <summary>
///     Correlates one Seerr request history with library items by (media type, stable ID). Movie requests match only TMDb
///     movie IDs. TV requests match TMDb TV and TVDb IDs, which never meet movie IDs. Only counted requests
///     (<see cref="RequestCountingOptions" />) take part. Counts and latest dates use every counted request in the
///     history; only requests at or after the window start can raise a TV conflict or leave a series unverifiable, so
///     ranking (full history) and deletion revalidation (only the window) judge those on the same requests.
/// </summary>
public sealed class MediaRequestIndex
{
    private readonly DateTimeOffset _asOfUtc;
    private readonly IReadOnlyDictionary<int, Group> _movies;
    private readonly IReadOnlyList<SeerrMediaRequest> _tvRequests;
    private readonly DateTimeOffset _windowStartUtc;

    private MediaRequestIndex(
        IReadOnlyDictionary<int, Group> movies,
        IReadOnlyList<SeerrMediaRequest> tvRequests,
        DateTimeOffset windowStartUtc,
        DateTimeOffset asOfUtc)
    {
        _movies = movies;
        _tvRequests = tvRequests;
        _windowStartUtc = windowStartUtc;
        _asOfUtc = asOfUtc;
    }

    /// <summary>Builds the index.</summary>
    /// <param name="history">One complete Seerr history read.</param>
    /// <param name="options">Which requests count.</param>
    /// <param name="windowStartUtc">
    ///     The library's request-window start: <c>asOf - RecentlyRequestedGracePeriod</c>, the same instant deletion
    ///     passes as <c>since</c>. A request at this instant is in the window.
    /// </param>
    /// <param name="asOfUtc">
    ///     The instant every summary is stamped with: the run's pinned instant, or the revalidation instant. Never the
    ///     fetch's own time, which is later than a run's pinned instant and would read as future-dated.
    /// </param>
    public static MediaRequestIndex Build(
        SeerrRequestHistory history,
        RequestCountingOptions options,
        DateTimeOffset windowStartUtc,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(options);

        var counted = history
            .Requests
            .Where(options.Counts)
            .ToList();

        var movies = new Dictionary<int, Group>();

        foreach (var request in counted.Where(r => r.Kind == SeerrMediaKind.Movie))
            movies[request.TmdbId] = movies.TryGetValue(request.TmdbId, out var group)
                ? group.Add(request)
                : Group.Of(request);

        return new(movies,
            counted
                .Where(r => r.Kind == SeerrMediaKind.Tv)
                .ToList(),
            windowStartUtc,
            asOfUtc);
    }

    /// <summary>The movie's counted requests; a count of 0 when there are none.</summary>
    public RequestHistorySummary ForMovie(int tmdbMovieId) =>
        _movies.TryGetValue(tmdbMovieId, out var group)
            ? group.ToSummary(_asOfUtc)
            : new(0, null, _asOfUtc);

    /// <summary>The requester of the movie's latest counted request, or null when it has none.</summary>
    public SeerrRequester? MovieLatestRequester(int tmdbMovieId) =>
        _movies.TryGetValue(tmdbMovieId, out var group)
            ? group.Requester
            : null;

    /// <summary>
    ///     The request data of <paramref name="identity" /> judged against <paramref name="catalog" />, every series
    ///     identity in this gather or revalidation. The catalog must contain <paramref name="identity" />.
    /// </summary>
    public TvRequestMatch ForSeries(SeriesIdentity identity, IReadOnlyList<SeriesIdentity> catalog)
    {
        ArgumentNullException.ThrowIfNull(identity);

        return MatchSeries(catalog)
            .TryGetValue(identity.SonarrId, out var match)
            ? match
            : throw new ArgumentException("The catalog must contain the series being matched.", nameof(catalog));
    }

    /// <summary>
    ///     The request data of every series in <paramref name="catalog" />, keyed by Sonarr ID. For each counted TV
    ///     request, A is the set of series with its TMDb TV ID and B the set with its TVDb ID:
    ///     <list type="bullet">
    ///         <item>more than one series in A ∪ B, or one series whose other known ID differs from the request's, is a
    ///         conflict, and the request belongs to no series;</item>
    ///         <item>otherwise the request belongs to the one series in A ∪ B, if any.</item>
    ///     </list>
    ///     A conflicting request in the window is a conflict for every series it names; one older than the window raises
    ///     nothing. A series with no TMDb TV ID is unverifiable when an in-window request has no TVDb ID, and so is a series
    ///     with no stable ID at all when any in-window request remains unmatched.
    /// </summary>
    public IReadOnlyDictionary<int, TvRequestMatch> MatchSeries(IReadOnlyList<SeriesIdentity> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var byTmdb = Lookup(catalog, s => s.TmdbId);
        var byTvdb = Lookup(catalog, s => s.TvdbId);
        var groups = new Dictionary<int, Group>();
        var conflicts = new HashSet<int>();
        var inWindowWithoutTvdb = false;
        var inWindowUnmatched = false;

        foreach (var request in _tvRequests)
        {
            var inWindow = request.RequestedUtc >= _windowStartUtc;

            if (inWindow && request.TvdbId is not > 0)
                inWindowWithoutTvdb = true;

            var a = byTmdb.GetValueOrDefault(request.TmdbId) ?? [];

            var b = request.TvdbId is > 0
                ? byTvdb.GetValueOrDefault(request.TvdbId.Value) ?? []
                : [];

            var named = a
                .Concat(b)
                .DistinctBy(s => s.SonarrId)
                .ToList();

            if (named.Count == 0)
            {
                if (inWindow)
                    inWindowUnmatched = true;

                continue;
            }

            var series = named[0];

            var conflict = named.Count > 1 ||
                           (a.Count == 0 && series.TmdbId is > 0 && series.TmdbId != request.TmdbId) ||
                           (b.Count == 0 &&
                            request.TvdbId is > 0 &&
                            series.TvdbId is > 0 &&
                            series.TvdbId != request.TvdbId);

            if (conflict)
            {
                if (inWindow)
                    conflicts.UnionWith(named.Select(s => s.SonarrId));

                continue;
            }

            groups[series.SonarrId] = groups.TryGetValue(series.SonarrId, out var group)
                ? group.Add(request)
                : Group.Of(request);
        }

        var result = new Dictionary<int, TvRequestMatch>();

        foreach (var series in catalog)
        {
            var unverifiable = series.TmdbId is not > 0 &&
                               (inWindowWithoutTvdb || (series.TvdbId is not > 0 && inWindowUnmatched));

            var group = groups.GetValueOrDefault(series.SonarrId);

            result[series.SonarrId] = new(unverifiable
                    ? null
                    : group?.ToSummary(_asOfUtc) ?? new RequestHistorySummary(0, null, _asOfUtc),
                conflicts.Contains(series.SonarrId),
                unverifiable,
                unverifiable
                    ? null
                    : group?.Requester);
        }

        return result;
    }

    private static Dictionary<int, List<SeriesIdentity>> Lookup(
        IReadOnlyList<SeriesIdentity> catalog,
        Func<SeriesIdentity, int?> key)
    {
        var lookup = new Dictionary<int, List<SeriesIdentity>>();

        foreach (var series in catalog)
            if (key(series) is > 0 and var id)
            {
                if (!lookup.TryGetValue(id, out var list))
                    lookup[id] = list = [];

                list.Add(series);
            }

        return lookup;
    }

    /// <summary>The counted requests of one item: how many, and the latest one (the highest ID wins a tie).</summary>
    private sealed record Group(int Count, SeerrMediaRequest Latest)
    {
        public SeerrRequester Requester => new(Latest.RequesterId, Latest.RequesterDisplayName);

        public static Group Of(SeerrMediaRequest request) => new(1, request);

        public Group Add(SeerrMediaRequest request) =>
            new(Count + 1,
                request.RequestedUtc > Latest.RequestedUtc ||
                (request.RequestedUtc == Latest.RequestedUtc && request.RequestId > Latest.RequestId)
                    ? request
                    : Latest);

        public RequestHistorySummary ToSummary(DateTimeOffset asOfUtc) =>
            new(Count, Latest.RequestedUtc, asOfUtc);
    }
}
