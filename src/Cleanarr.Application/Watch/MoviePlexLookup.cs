using Cleanarr.Application.Television;
using Cleanarr.Plex;

namespace Cleanarr.Application.Watch;

/// <summary>How a Plex lookup of a movie by its <c>plex://movie/</c> GUID ended.</summary>
internal enum MoviePlexLookupOutcome
{
    /// <summary>Exactly one movie section returned exactly the movie asked for, and Plex gave its GUIDs.</summary>
    Found,

    /// <summary>No movie section returned the movie.</summary>
    NotFound,

    /// <summary>
    ///     More than one item came back with the requested GUID and type <c>movie</c>, in one section or across several:
    ///     the movie is held more than once, and nothing is trusted.
    /// </summary>
    Ambiguous,

    /// <summary>
    ///     Plex returned something other than the movie asked for: another GUID or type, no rating key, or metadata for
    ///     another key or type, or without the requested GUID. The <c>guid</c> filter may not be applied, or Plex
    ///     re-matched the item; nothing is trusted.
    /// </summary>
    Unexpected,

    /// <summary>A request failed, was malformed or timed out.</summary>
    Failed,
}

/// <summary>The result of one movie's Plex lookup: the GUIDs Plex holds for it when <see cref="Outcome" /> is Found.</summary>
internal sealed record MoviePlexLookupResult(MoviePlexLookupOutcome Outcome, IReadOnlyList<string> Guids)
{
    public static MoviePlexLookupResult Of(MoviePlexLookupOutcome outcome) => new(outcome, []);
}

/// <summary>
///     Finds the external GUIDs of movies whose watch history Plex no longer knows by its rating key (a library move or
///     rescan gives movies new keys, while Tautulli history keeps the old ones). Plex looks each movie up by its
///     <c>plex://movie/</c> GUID in every movie section and then reads that item's GUIDs. The movie counterpart of
///     <see cref="TvPlexShowLookup" />, with the same limits.
/// </summary>
internal sealed class MoviePlexLookup(IPlexClient plex)
{
    private const string GuidPrefix = "plex://movie/";

    /// <summary>The most Plex lookups in flight at once.</summary>
    internal const int MaxConcurrency = 3;

    /// <summary>After this many failed lookups in a row the rest of the run is not tried, so a dead Plex costs little.</summary>
    internal const int MaxConsecutiveFailures = 3;

    /// <summary>The time one movie's lookup may take, all requests included.</summary>
    internal TimeSpan LookupTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    ///     Looks up each movie GUID. Every GUID gets a result. Only the caller's cancellation is rethrown; a failure or
    ///     timeout is a <see cref="MoviePlexLookupOutcome.Failed" /> result.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, MoviePlexLookupResult>> LookupAsync(
        IReadOnlyCollection<string> movieGuids,
        CancellationToken cancellationToken)
    {
        if (movieGuids.Count == 0)
            return new Dictionary<string, MoviePlexLookupResult>();

        IReadOnlyList<string> sections;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(LookupTimeout);

            sections = await plex
                .GetMovieSectionKeysAsync(timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            return movieGuids.ToDictionary(g => g, _ => MoviePlexLookupResult.Of(MoviePlexLookupOutcome.Failed));
        }

        if (sections.Count == 0)
            return movieGuids.ToDictionary(g => g, _ => MoviePlexLookupResult.Of(MoviePlexLookupOutcome.NotFound));

        ConcurrentDictionary<string, MoviePlexLookupResult> results = new(StringComparer.Ordinal);
        var consecutiveFailures = 0;

        // Once tripped, the cut-off stays tripped: a lookup still in flight that then succeeds must not reopen it.
        var tripped = 0;

        await Parallel
            .ForEachAsync(movieGuids,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = MaxConcurrency,
                    CancellationToken = cancellationToken,
                },
                async (guid, token) =>
                {
                    if (Volatile.Read(ref tripped) == 1)
                    {
                        results[guid] = MoviePlexLookupResult.Of(MoviePlexLookupOutcome.Failed);

                        return;
                    }

                    var result = await LookupOneAsync(sections, guid, token)
                        .ConfigureAwait(false);

                    if (result.Outcome == MoviePlexLookupOutcome.Failed)
                    {
                        if (Interlocked.Increment(ref consecutiveFailures) >= MaxConsecutiveFailures)
                            Interlocked.Exchange(ref tripped, 1);
                    }
                    else
                        Interlocked.Exchange(ref consecutiveFailures, 0);

                    results[guid] = result;
                })
            .ConfigureAwait(false);

        return results;
    }

    private async Task<MoviePlexLookupResult> LookupOneAsync(
        IReadOnlyList<string> sections,
        string guid,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(LookupTimeout);

            // Every section is asked, so a second copy of the movie in another library is always seen.
            List<PlexMovieMatch> matches = [];

            foreach (var section in sections)
                matches.AddRange(await plex
                    .FindMoviesByGuidAsync(section, guid, timeout.Token)
                    .ConfigureAwait(false));

            if (matches.Count == 0)
                return MoviePlexLookupResult.Of(MoviePlexLookupOutcome.NotFound);

            if (!matches.All(m => IsRequestedMovie(m, guid)))
                return MoviePlexLookupResult.Of(MoviePlexLookupOutcome.Unexpected);

            if (matches is not [{ RatingKey: { } ratingKey }])
                return MoviePlexLookupResult.Of(MoviePlexLookupOutcome.Ambiguous);

            var movie = await plex
                .GetShowGuidsAsync(ratingKey, timeout.Token)
                .ConfigureAwait(false);

            // The metadata must still carry the GUID searched for: Plex may have re-matched the item in between, and its
            // external IDs would then name another movie.
            return movie.RatingKey == ratingKey &&
                   string.Equals(movie.Type, "movie", StringComparison.Ordinal) &&
                   movie.Guids.Contains(guid, StringComparer.Ordinal)
                ? new(MoviePlexLookupOutcome.Found, movie.Guids)
                : MoviePlexLookupResult.Of(MoviePlexLookupOutcome.Unexpected);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            // Covers the per-lookup timeout and HttpClient's own. No exception text is kept.
            return MoviePlexLookupResult.Of(MoviePlexLookupOutcome.Failed);
        }
    }

    private static bool IsRequestedMovie(PlexMovieMatch match, string guid) =>
        match.RatingKey is not null &&
        string.Equals(match.Guid, guid, StringComparison.Ordinal) &&
        string.Equals(match.Type, "movie", StringComparison.Ordinal);

    /// <summary>
    ///     A history row's <c>plex://movie/</c> GUID with any query stripped, or null when the row has none of that form.
    /// </summary>
    public static string? MovieGuid(string? rowGuid)
    {
        var guid = rowGuid?.Split('?')[0].Trim();

        return guid is not null &&
               guid.StartsWith(GuidPrefix, StringComparison.Ordinal) &&
               guid.Length > GuidPrefix.Length &&
               guid.Length <= GuidPrefix.Length + 64 &&
               guid.Skip(GuidPrefix.Length).All(char.IsAsciiLetterOrDigit)
            ? guid
            : null;
    }
}
