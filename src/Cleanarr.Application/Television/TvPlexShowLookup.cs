using Cleanarr.Plex;

namespace Cleanarr.Application.Television;

/// <summary>How a Plex lookup of a show through one of its episodes ended.</summary>
internal enum TvPlexLookupOutcome
{
    /// <summary>Plex returned exactly the episode asked for, and its show.</summary>
    Found,

    /// <summary>No show section returned the episode for any GUID tried.</summary>
    NotFound,

    /// <summary>
    ///     Plex returned something other than exactly that one episode with a show: more than one item, another GUID or
    ///     type, no show key, or a parent that is not a show. Either the <c>guid</c> filter is not applied, or the
    ///     episode is in more than one library; nothing is trusted.
    /// </summary>
    Unexpected,

    /// <summary>A request failed, was malformed or timed out.</summary>
    Failed,
}

/// <summary>The result of one show's Plex lookup: the current show key and its GUIDs when <see cref="Outcome" /> is Found.</summary>
internal sealed record TvPlexLookupResult(TvPlexLookupOutcome Outcome, int? ShowKey, IReadOnlyList<string> Guids)
{
    public static TvPlexLookupResult Of(TvPlexLookupOutcome outcome) => new(outcome, null, []);
}

/// <summary>
///     Finds a show's current Plex identity from episode GUIDs, for watch history whose show rating key Plex no longer
///     knows (a library move or rescan gives shows new keys, while Tautulli history keeps the old ones). Plex looks the
///     episode up by its <c>plex://episode/</c> GUID in each TV section and then reads the episode's show and its external
///     GUIDs. The caller still resolves those GUIDs through <see cref="TvShowAncestry" />, so its strict rules apply.
/// </summary>
internal sealed class TvPlexShowLookup(IPlexClient plex)
{
    /// <summary>The most Plex lookups in flight at once.</summary>
    internal const int MaxConcurrency = 3;

    /// <summary>The most distinct episode GUIDs tried for one show, since an episode may since have been deleted.</summary>
    internal const int MaxGuidsPerShow = 2;

    /// <summary>After this many failed lookups in a row the rest of the run is not tried, so a dead Plex costs little.</summary>
    internal const int MaxConsecutiveFailures = 3;

    /// <summary>The time one show's lookup may take, all requests included.</summary>
    internal TimeSpan LookupTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    ///     Looks up each show key's current show from its episode GUIDs. Every key gets a result. Only the caller's
    ///     cancellation is rethrown; a failure or timeout is a <see cref="TvPlexLookupOutcome.Failed" /> result.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, TvPlexLookupResult>> LookupAsync(
        IReadOnlyDictionary<int, IReadOnlyList<string>> episodeGuidsByShowKey,
        CancellationToken cancellationToken)
    {
        if (episodeGuidsByShowKey.Count == 0)
            return new Dictionary<int, TvPlexLookupResult>();

        IReadOnlyList<string> sections;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(LookupTimeout);

            sections = await plex
                .GetShowSectionKeysAsync(timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            return episodeGuidsByShowKey.Keys.ToDictionary(k => k, _ => TvPlexLookupResult.Of(TvPlexLookupOutcome.Failed));
        }

        if (sections.Count == 0)
            return episodeGuidsByShowKey.Keys.ToDictionary(k => k,
                _ => TvPlexLookupResult.Of(TvPlexLookupOutcome.NotFound));

        ConcurrentDictionary<int, TvPlexLookupResult> results = new();
        var consecutiveFailures = 0;

        // Once tripped, the cut-off stays tripped: a lookup still in flight that then succeeds must not reopen it.
        var tripped = 0;

        await Parallel
            .ForEachAsync(episodeGuidsByShowKey,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = MaxConcurrency,
                    CancellationToken = cancellationToken,
                },
                async (pair, token) =>
                {
                    if (Volatile.Read(ref tripped) == 1)
                    {
                        results[pair.Key] = TvPlexLookupResult.Of(TvPlexLookupOutcome.Failed);

                        return;
                    }

                    var result = await LookupOneAsync(sections, pair.Value, token)
                        .ConfigureAwait(false);

                    if (result.Outcome == TvPlexLookupOutcome.Failed)
                    {
                        if (Interlocked.Increment(ref consecutiveFailures) >= MaxConsecutiveFailures)
                            Interlocked.Exchange(ref tripped, 1);
                    }
                    else
                        Interlocked.Exchange(ref consecutiveFailures, 0);

                    results[pair.Key] = result;
                })
            .ConfigureAwait(false);

        return results;
    }

    private async Task<TvPlexLookupResult> LookupOneAsync(
        IReadOnlyList<string> sections,
        IReadOnlyList<string> episodeGuids,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(LookupTimeout);

            foreach (var guid in episodeGuids.Take(MaxGuidsPerShow))
            {
                List<PlexEpisodeMatch> matches = [];

                foreach (var section in sections)
                {
                    matches.AddRange(await plex
                        .FindEpisodesByGuidAsync(section, guid, timeout.Token)
                        .ConfigureAwait(false));

                    if (matches.Count > 1)
                        break;
                }

                if (matches.Count == 0)
                    continue;

                if (matches is not [{ GrandparentRatingKey: { } showKey } match] ||
                    !string.Equals(match.Guid, guid, StringComparison.Ordinal) ||
                    !string.Equals(match.Type, "episode", StringComparison.Ordinal))
                    return TvPlexLookupResult.Of(TvPlexLookupOutcome.Unexpected);

                var show = await plex
                    .GetShowGuidsAsync(showKey, timeout.Token)
                    .ConfigureAwait(false);

                return show.RatingKey == showKey && string.Equals(show.Type, "show", StringComparison.Ordinal)
                    ? new(TvPlexLookupOutcome.Found, showKey, show.Guids)
                    : TvPlexLookupResult.Of(TvPlexLookupOutcome.Unexpected);
            }

            return TvPlexLookupResult.Of(TvPlexLookupOutcome.NotFound);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (TvSourceFailure.IsExpected(ex))
        {
            // Covers the per-lookup timeout and HttpClient's own. No exception text is kept.
            return TvPlexLookupResult.Of(TvPlexLookupOutcome.Failed);
        }
    }

    /// <summary>
    ///     The distinct <c>plex://episode/</c> GUIDs of a show's history rows, most recent play first, query stripped.
    /// </summary>
    public static IReadOnlyList<string> EpisodeGuids(IEnumerable<TautulliEpisodeHistoryRecord> rows) =>
        rows
            .OrderByDescending(r => r.Date)
            .Select(r => r.Guid?.Split('?')[0].Trim())
            .Where(g => g is not null &&
                        g.StartsWith("plex://episode/", StringComparison.Ordinal) &&
                        g.Length > "plex://episode/".Length &&
                        g.Skip("plex://episode/".Length).All(char.IsAsciiLetterOrDigit) &&
                        g.Length <= "plex://episode/".Length + 64)
            .Select(g => g!)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxGuidsPerShow)
            .ToArray();
}
