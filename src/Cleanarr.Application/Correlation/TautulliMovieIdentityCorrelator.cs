namespace Cleanarr.Application.Correlation;

/// <summary>
///     Resolves Tautulli/Plex rating-key references to a stable cross-service <see cref="MovieIdentity" />
///     by fetching Tautulli movie metadata and parsing its stable external GUIDs. TMDb ID is trusted
///     directly from a parsed GUID; an IMDb-only GUID or a missing/malformed GUID set is resolved against
///     <see cref="IKnownMovieCatalog" /> (normally sourced from Radarr, which owns the primary TMDb identity)
///     by IMDb ID and, only when that also fails and exactly one candidate matches, by normalized
///     title/year as an explicit low-confidence fallback. Ambiguous or unresolved references are never
///     guessed at further.
/// </summary>
public sealed partial class TautulliMovieIdentityCorrelator : IMovieIdentityCorrelator
{
    private readonly TimeSpan _cacheFreshnessThreshold;
    private readonly IClock _clock;

    /// <summary>
    ///     De-duplicates concurrent/duplicate metadata lookups for the same rating key so repeated watch
    ///     history events for one movie never trigger more than one in-flight Tautulli metadata request.
    ///     Failed lookups are removed so a later call can retry against a transient failure.
    /// </summary>
    private readonly ConcurrentDictionary<int, Task<TautulliMovieMetadata>> _inFlightMetadataLookups = new();

    private readonly IKnownMovieCatalog _knownMovieCatalog;
    private readonly IMovieIdentityMappingCache _mappingCache;
    private readonly ITautulliClient _tautulliClient;

    public TautulliMovieIdentityCorrelator(
        ITautulliClient tautulliClient,
        IMovieIdentityMappingCache mappingCache,
        IKnownMovieCatalog knownMovieCatalog,
        IClock clock,
        TimeSpan cacheFreshnessThreshold)
    {
        ArgumentNullException.ThrowIfNull(tautulliClient);
        ArgumentNullException.ThrowIfNull(mappingCache);
        ArgumentNullException.ThrowIfNull(knownMovieCatalog);
        ArgumentNullException.ThrowIfNull(clock);

        if (cacheFreshnessThreshold <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(cacheFreshnessThreshold),
                cacheFreshnessThreshold,
                "Cache freshness threshold must be positive.");

        _tautulliClient = tautulliClient;
        _mappingCache = mappingCache;
        _knownMovieCatalog = knownMovieCatalog;
        _clock = clock;
        _cacheFreshnessThreshold = cacheFreshnessThreshold;
    }

    public Task<MovieIdentityCorrelation> ResolveAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);

        return reference.Source switch
        {
            MovieSource.Tautulli or MovieSource.Plex => ResolveRatingKeyAsync(reference, cancellationToken),
            _ => throw new NotSupportedException(
                $"{nameof(TautulliMovieIdentityCorrelator)} only resolves Tautulli/Plex rating-key references. " +
                $"{reference.Source} identity is established directly from its own source data, not correlated."),
        };
    }

    private async Task<MovieIdentityCorrelation> ResolveRatingKeyAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken)
    {
        var ratingKey = int.Parse(reference.SourceId, NumberStyles.None, CultureInfo.InvariantCulture);

        var cached = await _mappingCache
            .TryGetAsync(reference, cancellationToken)
            .ConfigureAwait(false);

        if (cached is not null && IsFresh(cached.LastVerifiedUtc))
            return MovieIdentityCorrelation.Resolved(reference,
                cached.Identity,
                cached.Confidence,
                cached.LastVerifiedUtc);

        TautulliMovieMetadata metadata;

        try
        {
            metadata = await GetMetadataAsync(ratingKey, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A single unreachable/failing lookup must not prevent other references from resolving; it
            // is treated conservatively rather than corrupting or aborting a larger correlation batch. A
            // cancellation the caller did not ask for is a request that timed out, and is handled the same way.
            return MovieIdentityCorrelation.Unresolved(reference);
        }

        var (identity, confidence) = await ResolveIdentityAsync(reference, metadata, cancellationToken)
            .ConfigureAwait(false);

        if (identity is null)
            return MovieIdentityCorrelation.Unresolved(reference);

        var resolvedAtUtc = _clock.UtcNow;

        await _mappingCache
            .SaveAsync(new()
                {
                    Source = reference,
                    Identity = identity,
                    Confidence = confidence,
                    LastVerifiedUtc = resolvedAtUtc,
                },
                cancellationToken)
            .ConfigureAwait(false);

        return MovieIdentityCorrelation.Resolved(reference, identity, confidence, resolvedAtUtc);
    }

    private async Task<(MovieIdentity? Identity, CorrelationConfidence Confidence)> ResolveIdentityAsync(
        SourceMovieReference reference,
        TautulliMovieMetadata metadata,
        CancellationToken cancellationToken)
    {
        var (tmdbId, imdbId) = ParseGuids(metadata.Guids);

        if (tmdbId is { } confirmedTmdbId)
            return (new()
            {
                TmdbId = confirmedTmdbId,
                ImdbId = imdbId,
                PlexRatingKey = reference.SourceId,
            }, CorrelationConfidence.Confirmed);

        var catalog = await _knownMovieCatalog
            .GetAllAsync(cancellationToken)
            .ConfigureAwait(false);

        if (imdbId is not null)
        {
            var imdbMatches = catalog
                .Where(known => string.Equals(known.Identity.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (imdbMatches.Count == 1)
                return (BuildIdentity(imdbMatches[0].Identity, imdbId, reference.SourceId),
                    CorrelationConfidence.Confirmed);
        }

        if (!string.IsNullOrWhiteSpace(metadata.Title) && metadata.Year is { } year)
        {
            var normalizedTitle = NormalizeTitle(metadata.Title);

            var titleMatches = catalog
                .Where(known => known.Year == year && NormalizeTitle(known.Title) == normalizedTitle)
                .ToList();

            if (titleMatches.Count == 1)
                return (BuildIdentity(titleMatches[0].Identity, imdbId, reference.SourceId),
                    CorrelationConfidence.LowConfidenceFallback);
        }

        // Either no candidate matched or more than one did; an ambiguous match must never be guessed at.
        return (null, CorrelationConfidence.Unresolved);
    }

    private static MovieIdentity BuildIdentity(
        MovieIdentity matchedIdentity,
        string? imdbIdFromGuids,
        string ratingKey) =>
        new()
        {
            TmdbId = matchedIdentity.TmdbId,
            ImdbId = imdbIdFromGuids ?? matchedIdentity.ImdbId,
            PlexRatingKey = ratingKey,
        };

    private bool IsFresh(DateTimeOffset? lastVerifiedUtc) =>
        lastVerifiedUtc is { } verifiedUtc && _clock.UtcNow - verifiedUtc <= _cacheFreshnessThreshold;

    private Task<TautulliMovieMetadata> GetMetadataAsync(int ratingKey, CancellationToken cancellationToken) =>
        _inFlightMetadataLookups.GetOrAdd(ratingKey, key => FetchMetadataAsync(key, cancellationToken));

    private async Task<TautulliMovieMetadata> FetchMetadataAsync(int ratingKey, CancellationToken cancellationToken)
    {
        try
        {
            return await _tautulliClient
                .GetMovieMetadataAsync(ratingKey, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // Remove the failed lookup so a later resolution attempt can retry rather than being
            // permanently poisoned by one transient failure.
            _inFlightMetadataLookups.TryRemove(ratingKey, out _);

            throw;
        }
    }

    private static (int? TmdbId, string? ImdbId) ParseGuids(IReadOnlyList<string> guids)
    {
        int? tmdbId = null;
        string? imdbId = null;

        foreach (var guid in guids)
        {
            if (string.IsNullOrWhiteSpace(guid))
                continue;

            if (tmdbId is null)
            {
                var tmdbMatch = TmdbGuidPattern()
                    .Match(guid);

                if (tmdbMatch.Success &&
                    int.TryParse(tmdbMatch.Groups[1].Value,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var parsedTmdbId) &&
                    parsedTmdbId > 0)
                {
                    tmdbId = parsedTmdbId;

                    continue;
                }
            }

            if (imdbId is null)
            {
                var imdbMatch = ImdbGuidPattern()
                    .Match(guid);

                if (imdbMatch.Success)
                    imdbId = imdbMatch.Groups[1].Value;
            }
        }

        return (tmdbId, imdbId);
    }

    /// <summary>
    ///     Lower-cases and strips everything but letters/digits so cosmetic differences (case,
    ///     punctuation, spacing) never affect the fallback title/year match.
    /// </summary>
    private static string NormalizeTitle(string title) =>
        NonAlphanumericPattern()
            .Replace(title, string.Empty)
            .ToLowerInvariant();

    [GeneratedRegex(@"^tmdb://(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TmdbGuidPattern();

    [GeneratedRegex(@"^imdb://(tt\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbGuidPattern();

    [GeneratedRegex(@"[^a-zA-Z0-9]")]
    private static partial Regex NonAlphanumericPattern();
}
