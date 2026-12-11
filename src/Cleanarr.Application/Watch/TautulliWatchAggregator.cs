using Cleanarr.Plex;

namespace Cleanarr.Application.Watch;

/// <summary>
///     Fetches bounded Tautulli watch history for the configured lookback window and aggregates it into
///     per-movie <see cref="MovieWatchAggregate" /> values keyed by stable TMDb ID. History records carry
///     only a Plex rating key, so each distinct rating key is correlated to a stable identity through
///     <see cref="IMovieIdentityCorrelator" /> (which is called at most once per distinct key). Aggregation
///     records total plays, distinct viewers (by numeric Plex user ID, never a username), and
///     the most recent watch instant. Records without a rating key, or whose rating key cannot be
///     correlated, are never guessed at or dropped: they are reported as
///     <see cref="MovieWatchAggregation.UnresolvedHistory" /> so the movies they could belong to are treated
///     as having unavailable watch data rather than zero plays.
/// </summary>
public interface ITautulliWatchAggregator
{
    Task<MovieWatchAggregation> AggregateAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Tautulli movie watch history for one lookback window: aggregates for every correlated movie, plus the
///     history that could not be correlated. A movie absent from <see cref="Aggregates" /> had no plays in the
///     window only when no <see cref="UnresolvedHistory" /> entry could belong to it.
/// </summary>
public sealed record MovieWatchAggregation
{
    public required IReadOnlyDictionary<int, MovieWatchAggregate> Aggregates { get; init; }

    /// <summary>Distinct descriptions of the uncorrelated history; empty when every record was correlated.</summary>
    public required IReadOnlyList<UnresolvedMovieWatchHistory> UnresolvedHistory { get; init; }

    /// <summary>
    ///     The Plex accounts with at least one play of each correlated movie inside <c>[asOf - lookback, asOf]</c>, keyed
    ///     by TMDb ID; a movie absent here had no plays. Account 0 is never listed. User activity data for the requester watch signal (design 09 §4.5): it stays in
    ///     memory for one ranking run and is never logged or persisted.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlySet<long>> ViewerAccounts { get; init; } =
        new Dictionary<int, IReadOnlySet<long>>();

    /// <summary>
    ///     The TMDb IDs of movies with a play in the window that carries no Plex account: no <c>user_id</c>, or Tautulli's
    ///     built-in Local user (0). Whether a requester played such a movie cannot be known, so a requested movie's
    ///     requester summary is unavailable.
    /// </summary>
    public IReadOnlySet<int> UnattributedPlayTmdbIds { get; init; } = new HashSet<int>();
}

/// <summary>
///     Default <see cref="ITautulliWatchAggregator" /> backed by Tautulli history and the identity correlator. A rating
///     key the correlator leaves unresolved, whose rows carry a <c>plex://movie/</c> GUID, is looked up in Plex by that
///     GUID (see <see cref="MoviePlexLookup" />): Plex can give movies new rating keys while Tautulli history keeps the
///     old ones, whose metadata then fails. Without a Plex client that step is skipped.
/// </summary>
public sealed partial class TautulliWatchAggregator(
    ITautulliClient client,
    IMovieIdentityCorrelator correlator,
    IMovieIdentityMappingCache? mappingCache = null,
    IClock? clock = null,
    IPlexClient? plex = null,
    ILogger<TautulliWatchAggregator>? logger = null)
    : ITautulliWatchAggregator
{
    public async Task<MovieWatchAggregation> AggregateAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var windowStartUtc = asOfUtc - policy.WatchLookbackWindow;

        var after = DateOnly.FromDateTime(windowStartUtc.UtcDateTime);
        // Query one day past "now" so events recorded earlier today are always included, regardless of
        // the local/UTC date boundary Tautulli applies to its inclusive range.
        var before = DateOnly.FromDateTime(asOfUtc.UtcDateTime.AddDays(1));

        var history = await client
            .GetMovieHistoryAsync(after, before, cancellationToken)
            .ConfigureAwait(false);

        var movieRecords = history
            .Where(IsMovie)
            .ToList();

        var references = movieRecords
            .Where(r => r.RatingKey is > 0)
            .Select(r => Reference(r.RatingKey!.Value))
            .Distinct()
            .ToList();

        var correlations = references.Count == 0
            ? new Dictionary<SourceMovieReference, MovieIdentityCorrelation>()
            : (await correlator
                .ResolveManyAsync(references, cancellationToken)
                .ConfigureAwait(false)).ToDictionary();

        Dictionary<int, ConflictingIds> conflicts = [];

        await ResolveThroughPlexAsync(movieRecords, correlations, conflicts, asOfUtc, cancellationToken)
            .ConfigureAwait(false);

        var accumulators = new Dictionary<int, WatchAccumulator>();
        var unresolved = new List<UnresolvedMovieWatchHistory>();

        foreach (var record in movieRecords)
        {
            if (record.RatingKey is not > 0 ||
                !correlations.TryGetValue(Reference(record.RatingKey.Value), out var correlation) ||
                correlation.Confidence == CorrelationConfidence.Unresolved ||
                correlation.Identity is null)
            {
                var described = DescribeUnresolved(record);
                unresolved.Add(described);

                // Every movie the conflicting Plex IDs name may own these plays, whatever its title.
                if (record.RatingKey is { } key && conflicts.TryGetValue(key, out var ids))
                {
                    unresolved.AddRange(ids.TmdbIds.Select(id => described with
                    {
                        TmdbId = id,
                        ImdbId = null,
                    }));

                    unresolved.AddRange(ids.ImdbIds.Select(id => described with
                    {
                        TmdbId = null,
                        ImdbId = id,
                    }));
                }

                continue;
            }

            var tmdbId = correlation.Identity.TmdbId;

            if (!accumulators.TryGetValue(tmdbId, out var accumulator))
            {
                accumulator = new(windowStartUtc, asOfUtc);
                accumulators[tmdbId] = accumulator;
            }

            accumulator.Add(record);
        }

        return new()
        {
            Aggregates = accumulators.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Build(windowStartUtc, asOfUtc)),
            UnresolvedHistory = [.. unresolved.Distinct()],
            ViewerAccounts = accumulators.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ViewerAccounts),
            UnattributedPlayTmdbIds = accumulators
                .Where(kvp => kvp.Value.HasUnattributedPlay)
                .Select(kvp => kvp.Key)
                .ToHashSet(),
        };
    }

    /// <summary>
    ///     Looks up in Plex, by the <c>plex://movie/</c> GUID every one of its rows carries, each rating key the
    ///     correlator left unresolved,
    ///     and adds each movie Plex identifies strictly to <paramref name="correlations" />. A movie is trusted only when
    ///     exactly one item in all movie sections matches and Plex gives it exactly one TMDb ID and at most one IMDb ID.
    ///     A resolution is cached under the history's rating key, so later runs resolve it from the cache while it is
    ///     fresh. Any failure leaves the key unresolved; only the run's cancellation is rethrown. Logs one information
    ///     line of outcome counts, with no key, title or GUID.
    /// </summary>
    private async Task ResolveThroughPlexAsync(
        IReadOnlyList<TautulliHistoryRecord> movieRecords,
        Dictionary<SourceMovieReference, MovieIdentityCorrelation> correlations,
        Dictionary<int, ConflictingIds> conflicts,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken)
    {
        if (plex is null)
            return;

        // Each unresolved key whose rows all carry the same movie GUID. A row with another GUID (a legacy agent's TMDb
        // or IMDb ID, say) or none may name another movie, so its key is left for the title step, which only bounds.
        var pending = movieRecords
            .Where(r => r.RatingKey is > 0 && !IsResolved(correlations, Reference(r.RatingKey!.Value)))
            .GroupBy(r => r.RatingKey!.Value)
            .Select(g => (Key: g.Key, Guids: g
                .Select(r => MoviePlexLookup.MovieGuid(r.Guid))
                .Distinct(StringComparer.Ordinal)
                .ToArray()))
            .Where(p => p.Guids is [not null])
            .Select(p => (p.Key, Guid: p.Guids[0]!))
            .ToArray();

        if (pending.Length == 0)
            return;

        int resolved = 0, notFound = 0, unexpected = 0, noTmdbId = 0, ambiguous = 0, failed = 0;

        IReadOnlyDictionary<string, MoviePlexLookupResult> results;

        try
        {
            results = await new MoviePlexLookup(plex)
                .LookupAsync(pending
                        .Select(p => p.Guid)
                        .Distinct(StringComparer.Ordinal)
                        .ToArray(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The lookup handles expected failures itself; anything else must not sink the whole aggregation.
            results = new Dictionary<string, MoviePlexLookupResult>();
        }

        var verifiedUtc = clock?.UtcNow ?? asOfUtc;

        foreach (var (key, guid) in pending)
        {
            var result = results.GetValueOrDefault(guid) ?? MoviePlexLookupResult.Of(MoviePlexLookupOutcome.Failed);

            switch (result.Outcome)
            {
                case MoviePlexLookupOutcome.NotFound:
                    notFound++;

                    continue;
                case MoviePlexLookupOutcome.Unexpected:
                    unexpected++;

                    continue;
                case MoviePlexLookupOutcome.Ambiguous:
                    ambiguous++;

                    continue;
                case MoviePlexLookupOutcome.Failed:
                    failed++;

                    continue;
            }

            var (tmdbIds, imdbIds) = ParsePlexGuids(result.Guids);

            if (tmdbIds.Count > 1 || imdbIds.Count > 1)
            {
                // Conflicting identifiers name more than one movie: none of them is trusted, and each of them keeps
                // unknown watch activity rather than zero plays.
                conflicts[key] = new(tmdbIds, imdbIds);
                ambiguous++;

                continue;
            }

            if (tmdbIds.Count == 0)
            {
                noTmdbId++;

                continue;
            }

            var reference = Reference(key);

            var identity = new MovieIdentity
            {
                TmdbId = tmdbIds[0],
                ImdbId = imdbIds.Count == 1
                    ? imdbIds[0]
                    : null,
                PlexRatingKey = reference.SourceId,
            };

            correlations[reference] =
                MovieIdentityCorrelation.Resolved(reference, identity, CorrelationConfidence.Confirmed, verifiedUtc);

            resolved++;

            if (mappingCache is null)
                continue;

            try
            {
                await mappingCache
                    .SaveAsync(new()
                        {
                            Source = reference,
                            Identity = identity,
                            Confidence = CorrelationConfidence.Confirmed,
                            LastVerifiedUtc = verifiedUtc,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // The resolution stands for this run; the next run looks the movie up again.
            }
        }

        logger?.LogInformation(
            "Plex movie lookup for stale movie history: {Resolved} resolved, {NotFound} not found, {Unexpected} " +
            "unexpected results, {NoTmdbId} without a TMDb ID, {Ambiguous} ambiguous, {Failed} failed.",
            resolved,
            notFound,
            unexpected,
            noTmdbId,
            ambiguous,
            failed);
    }

    /// <summary>The TMDb and IMDb IDs Plex gave a movie whose IDs conflict.</summary>
    private sealed record ConflictingIds(IReadOnlyList<int> TmdbIds, IReadOnlyList<string> ImdbIds);

    private static bool IsResolved(
        IReadOnlyDictionary<SourceMovieReference, MovieIdentityCorrelation> correlations,
        SourceMovieReference reference) =>
        correlations.TryGetValue(reference, out var correlation) &&
        correlation.Confidence != CorrelationConfidence.Unresolved &&
        correlation.Identity is not null;

    /// <summary>The distinct TMDb and IMDb IDs among the GUIDs Plex holds for a movie.</summary>
    private static (IReadOnlyList<int> TmdbIds, IReadOnlyList<string> ImdbIds) ParsePlexGuids(
        IEnumerable<string> guids)
    {
        HashSet<int> tmdbIds = [];
        HashSet<string> imdbIds = new(StringComparer.OrdinalIgnoreCase);

        foreach (var guid in guids)
        {
            var tmdb = PlexTmdbGuidPattern()
                .Match(guid);

            if (tmdb.Success &&
                int.TryParse(tmdb.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var tmdbId) &&
                tmdbId > 0)
            {
                tmdbIds.Add(tmdbId);

                continue;
            }

            var imdb = PlexImdbGuidPattern()
                .Match(guid);

            if (imdb.Success)
                // MovieIdentity accepts only a lower-case "tt"; the pattern ignores case.
                imdbIds.Add(imdb.Groups["id"].Value.ToLowerInvariant());
        }

        return ([.. tmdbIds], [.. imdbIds]);
    }

    [GeneratedRegex("^tmdb://(?<id>[0-9]{1,10})$", RegexOptions.IgnoreCase)]
    private static partial Regex PlexTmdbGuidPattern();

    [GeneratedRegex("^imdb://(?<id>tt[0-9]{1,12})$", RegexOptions.IgnoreCase)]
    private static partial Regex PlexImdbGuidPattern();

    private static bool IsMovie(TautulliHistoryRecord record) =>
        string.Equals(record.MediaType, "movie", StringComparison.OrdinalIgnoreCase);

    private static SourceMovieReference Reference(int ratingKey) =>
        new()
        {
            Source = MovieSource.Tautulli,
            SourceId = ratingKey.ToString(CultureInfo.InvariantCulture),
        };

    /// <summary>
    ///     Keeps whatever the row can say about its movie. Legacy Plex agents embed the TMDb or IMDb ID in the
    ///     row's GUID (for example <c>com.plexapp.agents.themoviedb://603?lang=en</c>); the current agent's
    ///     <c>plex://movie/…</c> GUID carries no stable identifier, leaving only the title and year.
    /// </summary>
    private static UnresolvedMovieWatchHistory DescribeUnresolved(TautulliHistoryRecord record)
    {
        int? tmdbId = null;
        string? imdbId = null;

        var match = record.Guid is null
            ? null
            : AgentGuidPattern()
                .Match(record.Guid);

        if (match is { Success: true })
        {
            var value = match.Groups["id"].Value;

            if (match.Groups["agent"].Value.Equals("imdb", StringComparison.OrdinalIgnoreCase))
            {
                if (ImdbIdPattern()
                    .IsMatch(value))
                    imdbId = value;
            }
            else if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
                     parsed > 0)
            {
                tmdbId = parsed;
            }
        }

        return new()
        {
            Title = record.Title,
            Year = record.Year is > 0
                ? record.Year
                : null,
            TmdbId = tmdbId,
            ImdbId = imdbId,
        };
    }

    [GeneratedRegex(@"(?:^|\.)(?<agent>imdb|tmdb|themoviedb)://(?<id>[^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex AgentGuidPattern();

    [GeneratedRegex("^tt[0-9]+$", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbIdPattern();

    /// <summary>
    ///     Accumulates one movie's plays. The play aggregate keeps its day-granular history bounds. The viewing accounts
    ///     for the requester watch signal count only plays inside <c>[windowStart, asOf]</c>, as TV does; a play there by
    ///     no user or by Tautulli's built-in Local user (<c>user_id</c> 0, unauthenticated sessions, never a Seerr
    ///     requester's account) is unattributed, because it could be anyone's.
    /// </summary>
    private sealed class WatchAccumulator(DateTimeOffset windowStartUtc, DateTimeOffset asOfUtc)
    {
        private readonly HashSet<int> _distinctViewers = [];
        private readonly HashSet<long> _viewerAccounts = [];
        private DateTimeOffset? _lastWatchedUtc;
        private int _totalPlays;

        public bool HasUnattributedPlay { get; private set; }

        public IReadOnlySet<long> ViewerAccounts => _viewerAccounts;

        public void Add(TautulliHistoryRecord record)
        {
            _totalPlays++;

            if (record.UserId is { } userId)
                _distinctViewers.Add(userId);

            var watchedUtc = DateTimeOffset.FromUnixTimeSeconds(record.Date);

            if (watchedUtc >= windowStartUtc && watchedUtc <= asOfUtc)
            {
                if (record.UserId is > 0 and var account)
                    _viewerAccounts.Add(account);
                else
                    HasUnattributedPlay = true;
            }

            if (_lastWatchedUtc is null || watchedUtc > _lastWatchedUtc.Value)
                _lastWatchedUtc = watchedUtc;
        }

        public MovieWatchAggregate Build(DateTimeOffset windowStartUtc, DateTimeOffset asOfUtc) =>
            new(_totalPlays, _distinctViewers.Count, _lastWatchedUtc, windowStartUtc, asOfUtc, asOfUtc);
    }
}
