namespace Cleanarr.Application.Watch;

/// <summary>
///     Fetches bounded Tautulli watch history for the configured lookback window and aggregates it into
///     per-movie <see cref="MovieWatchAggregate" /> values keyed by stable TMDb ID. History records carry
///     only a Plex rating key, so each distinct rating key is correlated to a stable identity through
///     <see cref="IMovieIdentityCorrelator" /> (which is called at most once per distinct key). Aggregation
///     records total plays, distinct anonymous viewers (by numeric Plex user ID, never a username), and
///     the most recent watch instant. Records whose rating key cannot be correlated are conservatively
///     dropped rather than guessed at.
/// </summary>
public interface ITautulliWatchAggregator
{
    Task<IReadOnlyDictionary<int, MovieWatchAggregate>> AggregateAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="ITautulliWatchAggregator" /> backed by Tautulli history and the identity correlator.</summary>
public sealed class TautulliWatchAggregator(ITautulliClient client, IMovieIdentityCorrelator correlator)
    : ITautulliWatchAggregator
{
    public async Task<IReadOnlyDictionary<int, MovieWatchAggregate>> AggregateAsync(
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
            .Where(r => IsMovie(r) && r.RatingKey is > 0)
            .ToList();

        var references = movieRecords
            .Select(r => new SourceMovieReference
            {
                Source = MovieSource.Tautulli,
                SourceId = r.RatingKey!.Value.ToString(CultureInfo.InvariantCulture),
            })
            .Distinct()
            .ToList();

        var correlations = references.Count == 0
            ? new Dictionary<SourceMovieReference, MovieIdentityCorrelation>()
            : await correlator
                .ResolveManyAsync(references, cancellationToken)
                .ConfigureAwait(false);

        var accumulators = new Dictionary<int, WatchAccumulator>();

        foreach (var record in movieRecords)
        {
            var reference = new SourceMovieReference
            {
                Source = MovieSource.Tautulli,
                SourceId = record.RatingKey!.Value.ToString(CultureInfo.InvariantCulture),
            };

            if (!correlations.TryGetValue(reference, out var correlation) ||
                correlation.Confidence == CorrelationConfidence.Unresolved ||
                correlation.Identity is null)
                continue;

            var tmdbId = correlation.Identity.TmdbId;

            if (!accumulators.TryGetValue(tmdbId, out var accumulator))
            {
                accumulator = new();
                accumulators[tmdbId] = accumulator;
            }

            accumulator.Add(record);
        }

        return accumulators.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Build(windowStartUtc, asOfUtc));
    }

    private static bool IsMovie(TautulliHistoryRecord record) =>
        string.Equals(record.MediaType, "movie", StringComparison.OrdinalIgnoreCase);

    private sealed class WatchAccumulator
    {
        private readonly HashSet<int> _distinctViewers = [];
        private DateTimeOffset? _lastWatchedUtc;
        private int _totalPlays;

        public void Add(TautulliHistoryRecord record)
        {
            _totalPlays++;

            if (record.UserId is { } userId)
                _distinctViewers.Add(userId);

            var watchedUtc = DateTimeOffset.FromUnixTimeSeconds(record.Date);

            if (_lastWatchedUtc is null || watchedUtc > _lastWatchedUtc.Value)
                _lastWatchedUtc = watchedUtc;
        }

        public MovieWatchAggregate Build(DateTimeOffset windowStartUtc, DateTimeOffset asOfUtc) =>
            new(_totalPlays, _distinctViewers.Count, _lastWatchedUtc, windowStartUtc, asOfUtc, asOfUtc);
    }
}
