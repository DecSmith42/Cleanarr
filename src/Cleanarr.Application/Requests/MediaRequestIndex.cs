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
)
{
    /// <summary>
    ///     The requesters of the requests in <see cref="Summary" />, with each one's earliest and latest request (design 09
    ///     §4.1); empty when there are none or the series is unverifiable. User activity data: never log it.
    /// </summary>
    public IReadOnlyList<RequesterRequests> Requesters { get; init; } = [];

    /// <summary>
    ///     Whether any counted request of any age, not only one inside the request window, conflicts for this series or
    ///     leaves it unverifiable. Request protection keeps judging only the window (<see cref="Conflict" />,
    ///     <see cref="Unverifiable" />), but the requester watch signal reads the full history (design 09 §4.1), so it
    ///     treats this series' requesters as unknown, never as a shorter list. Never set when no request could be
    ///     involved.
    /// </summary>
    public bool RequestersUnverifiable { get; init; }
}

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
        {
            if (!movies.TryGetValue(request.TmdbId, out var group))
                movies[request.TmdbId] = group = new();

            group.Add(request);
        }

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
    ///     The requesters of the movie's counted requests, with each one's earliest and latest request; empty when it has
    ///     none. User activity data: never log it.
    /// </summary>
    public IReadOnlyList<RequesterRequests> MovieRequesters(int tmdbMovieId) =>
        _movies.TryGetValue(tmdbMovieId, out var group)
            ? group.Requesters()
            : [];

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
        var anyConflicts = new HashSet<int>();
        var inWindowWithoutTvdb = false;
        var inWindowUnmatched = false;
        var anyWithoutTvdb = false;
        var anyUnmatched = false;

        foreach (var request in _tvRequests)
        {
            var inWindow = request.RequestedUtc >= _windowStartUtc;

            if (request.TvdbId is not > 0)
            {
                anyWithoutTvdb = true;

                if (inWindow)
                    inWindowWithoutTvdb = true;
            }

            var (named, owner) = ClassifyTvRequest(request, byTmdb, byTvdb);

            if (named.Count == 0)
            {
                anyUnmatched = true;

                if (inWindow)
                    inWindowUnmatched = true;

                continue;
            }

            if (owner is null)
            {
                anyConflicts.UnionWith(named.Select(s => s.SonarrId));

                if (inWindow)
                    conflicts.UnionWith(named.Select(s => s.SonarrId));

                continue;
            }

            if (!groups.TryGetValue(owner.SonarrId, out var group))
                groups[owner.SonarrId] = group = new();

            group.Add(request);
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
                    : group?.Requester)
            {
                Requesters = unverifiable
                    ? []
                    : group?.Requesters() ?? [],
                RequestersUnverifiable = anyConflicts.Contains(series.SonarrId) ||
                                         (series.TmdbId is not > 0 &&
                                          (anyWithoutTvdb || (series.TvdbId is not > 0 && anyUnmatched))),
            };
        }

        return result;
    }

    /// <summary>
    ///     Every request in <paramref name="requests" /> for the movie with TMDb movie ID <paramref name="tmdbMovieId" />,
    ///     whatever its state: no <see cref="RequestCountingOptions" /> apply. Clearing a Seerr record after a deletion
    ///     (design 09 section 9.2) reads it, because Seerr's delete removes every request on the record, declined ones
    ///     included.
    /// </summary>
    public static IReadOnlyList<SeerrMediaRequest> RequestsForMovie(
        IEnumerable<SeerrMediaRequest> requests,
        int tmdbMovieId)
    {
        ArgumentNullException.ThrowIfNull(requests);

        return requests
            .Where(request => request.Kind == SeerrMediaKind.Movie && request.TmdbId == tmdbMovieId)
            .ToArray();
    }

    /// <summary>
    ///     Every request in <paramref name="requests" /> that belongs to <paramref name="series" /> under the same rules as
    ///     <see cref="MatchSeries" />, judged against <paramref name="catalog" />, whatever its state or age: no
    ///     <see cref="RequestCountingOptions" /> and no window apply. <c>Ambiguous</c> is true when a request of any age
    ///     conflicts for the series or could belong to it without being matched, exactly when <see cref="MatchSeries" />
    ///     would set <see cref="TvRequestMatch.RequestersUnverifiable" />. Clearing a Seerr record after a deletion
    ///     (design 09 section 9.2) reads it and sends nothing when it is ambiguous.
    /// </summary>
    /// <param name="requests">One complete Seerr history read.</param>
    /// <param name="series">The series, as it is in <paramref name="catalog" />.</param>
    /// <param name="catalog">Every series identity known when the series was revalidated; it must contain the series.</param>
    public static (IReadOnlyList<SeerrMediaRequest> Requests, bool Ambiguous) RequestsForSeries(
        IEnumerable<SeerrMediaRequest> requests,
        SeriesIdentity series,
        IReadOnlyList<SeriesIdentity> catalog)
    {
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(catalog);

        if (!catalog.Any(other => other.SonarrId == series.SonarrId))
            throw new ArgumentException("The catalog must contain the series being matched.", nameof(catalog));

        var byTmdb = Lookup(catalog, s => s.TmdbId);
        var byTvdb = Lookup(catalog, s => s.TvdbId);
        var matched = new List<SeerrMediaRequest>();
        var conflict = false;
        var anyWithoutTvdb = false;
        var anyUnmatched = false;

        foreach (var request in requests.Where(request => request.Kind == SeerrMediaKind.Tv))
        {
            if (request.TvdbId is not > 0)
                anyWithoutTvdb = true;

            var (named, owner) = ClassifyTvRequest(request, byTmdb, byTvdb);

            if (named.Count == 0)
                anyUnmatched = true;
            else if (owner is null)
                conflict |= named.Any(other => other.SonarrId == series.SonarrId);
            else if (owner.SonarrId == series.SonarrId)
                matched.Add(request);
        }

        var unverifiable = series.TmdbId is not > 0 &&
                           (anyWithoutTvdb || (series.TvdbId is not > 0 && anyUnmatched));

        return (matched.ToArray(), conflict || unverifiable);
    }

    /// <summary>
    ///     The one statement of the TV request rule. A is the set of series with the request's TMDb TV ID and B the set with
    ///     its TVDb ID. <c>Named</c> is A ∪ B. <c>Owner</c> is the one series the request belongs to, or null when it names
    ///     none or conflicts: more than one series, or one series whose other known ID differs from the request's.
    /// </summary>
    private static (IReadOnlyList<SeriesIdentity> Named, SeriesIdentity? Owner) ClassifyTvRequest(
        SeerrMediaRequest request,
        Dictionary<int, List<SeriesIdentity>> byTmdb,
        Dictionary<int, List<SeriesIdentity>> byTvdb)
    {
        var a = byTmdb.GetValueOrDefault(request.TmdbId) ?? [];

        var b = request.TvdbId is > 0
            ? byTvdb.GetValueOrDefault(request.TvdbId.Value) ?? []
            : [];

        var named = a
            .Concat(b)
            .DistinctBy(s => s.SonarrId)
            .ToList();

        if (named.Count == 0)
            return (named, null);

        var series = named[0];

        var conflict = named.Count > 1 ||
                       (a.Count == 0 && series.TmdbId is > 0 && series.TmdbId != request.TmdbId) ||
                       (b.Count == 0 &&
                        request.TvdbId is > 0 &&
                        series.TvdbId is > 0 &&
                        series.TvdbId != request.TvdbId);

        return (named, conflict
            ? null
            : series);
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

    /// <summary>
    ///     The counted requests of one item: how many, the latest one (the highest ID wins a tie), and every request, for
    ///     the per-requester dates. Built once and never changed after the index is built.
    /// </summary>
    private sealed class Group
    {
        private readonly List<SeerrMediaRequest> _requests = [];

        private SeerrMediaRequest? _latest;

        public SeerrRequester Requester => new(Latest.RequesterId, Latest.RequesterDisplayName);

        private SeerrMediaRequest Latest => _latest ?? throw new InvalidOperationException("A group has a request.");

        public void Add(SeerrMediaRequest request)
        {
            _requests.Add(request);

            if (_latest is null ||
                request.RequestedUtc > _latest.RequestedUtc ||
                (request.RequestedUtc == _latest.RequestedUtc && request.RequestId > _latest.RequestId))
                _latest = request;
        }

        public RequestHistorySummary ToSummary(DateTimeOffset asOfUtc) =>
            new(_requests.Count, Latest.RequestedUtc, asOfUtc);

        /// <summary>
        ///     One entry per distinct requester ID, with its earliest and latest request, in ascending ID order. A request
        ///     with no requester ID is its own entry (design 09 §4.1): nothing says two such requests share a requester.
        /// </summary>
        public IReadOnlyList<RequesterRequests> Requesters()
        {
            var identified = _requests
                .Where(r => r.RequesterId is not null)
                .GroupBy(r => r.RequesterId!.Value)
                .OrderBy(g => g.Key)
                .Select(g => new RequesterRequests(g.Key, g.Min(r => r.RequestedUtc), g.Max(r => r.RequestedUtc)));

            var anonymous = _requests
                .Where(r => r.RequesterId is null)
                .OrderBy(r => r.RequestId)
                .Select(r => new RequesterRequests(null, r.RequestedUtc, r.RequestedUtc));

            return identified
                .Concat(anonymous)
                .ToArray();
        }
    }
}
