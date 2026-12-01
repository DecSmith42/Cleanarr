using System.Net;

namespace Cleanarr.Application.Ranking;

/// <summary>
///     Default <see cref="IRankingInputGatherer" />. Radarr inventory is the candidate set and the primary
///     identity source; Radarr import lists supply protection membership; Tautulli supplies bounded watch
///     aggregates; TMDb supplies credit/company metadata. Each integration is isolated: a Radarr inventory
///     failure fails the whole run (no inventory to rank), while an import-list, Tautulli, or TMDb failure is
///     recorded independently and leaves the affected data unavailable, which downstream evaluation treats
///     conservatively (protecting the movie) rather than as a cleanup signal. Tautulli history that cannot be
///     correlated leaves watch data unavailable for every movie it could belong to, never zero plays. Seerr is
///     optional: when configured, its full request history is read whatever the policy, so details can show requests;
///     unavailable history leaves every movie's requests null, and the failure is <c>Blocking</c> only while the
///     policy protects recently requested movies (README X3).
/// </summary>
public sealed class RankingInputGatherer(
    IRadarrInventoryProvider inventory,
    IRadarrImportListProvider importLists,
    ITautulliWatchAggregator watchAggregator,
    ITmdbMovieMetadataProvider metadataProvider,
    ISeerrRequestHistoryProvider requests,
    int? debugItemLimit = null,
    IRankingProgressReporter? progress = null
) : IRankingInputGatherer
{
    public async Task<RankingInputGatheringResult> GatherAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var failures = new List<RankingRunSourceFailure>();
        var progressReporter = progress ?? new RankingProgressTracker();

        progressReporter.Report(RankingProgressPhase.GatheringInventory);
        IReadOnlyList<RadarrMovie> movies;

        try
        {
            movies = await inventory
                .GetMoviesAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new()
            {
                InventoryAvailable = false,
                Candidates = [],
                Failures = [Failure(SourceNames.Radarr, ex, asOfUtc)],
            };
        }

        var moviesToRank = debugItemLimit is { } limit
            ? movies
                .Take(limit)
                .ToList()
            : movies;

        var (listedTmdbIds, importListsAsOfUtc) =
            await GatherImportListsAsync(policy, asOfUtc, failures, cancellationToken)
                .ConfigureAwait(false);

        var (requestIndex, requestsAttempted) =
            await GatherRequestsAsync(policy, asOfUtc, failures, cancellationToken)
                .ConfigureAwait(false);

        progressReporter.Report(RankingProgressPhase.GatheringWatchActivity);

        var watchAggregation = await GatherWatchAsync(policy, asOfUtc, failures, cancellationToken)
            .ConfigureAwait(false);

        var candidates = new List<RankingCandidate>();
        var seenTmdbIds = new HashSet<int>();
        var unresolvedWatchCandidateCount = 0;
        var tmdbFailureRecorded = false;
        var tmdbAvailable = true;
        progressReporter.Report(RankingProgressPhase.EnrichingMetadata, totalItems: moviesToRank.Count);

        for (var index = 0; index < moviesToRank.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progressReporter.Report(RankingProgressPhase.EnrichingMetadata, index + 1, moviesToRank.Count);
            var movie = moviesToRank[index];

            var identity = RadarrMovieMapper.TryMapIdentity(movie);

            if (identity is null || !seenTmdbIds.Add(identity.TmdbId))
                continue;

            MovieCredits? credits = null;
            DateTimeOffset? creditsAsOfUtc = null;

            if (tmdbAvailable)
            {
                var creditsResult = await GatherCreditsAsync(identity.TmdbId,
                        asOfUtc,
                        failures,
                        () => tmdbFailureRecorded,
                        () => tmdbFailureRecorded = true,
                        cancellationToken)
                    .ConfigureAwait(false);

                credits = creditsResult.Credits;
                creditsAsOfUtc = creditsResult.AsOfUtc;
                tmdbAvailable = creditsResult.SourceAvailable;
            }

            var watchUnresolved = watchAggregation is not null &&
                                  watchAggregation.UnresolvedHistory.Any(history =>
                                      history.CouldBelongTo(identity, Titles(movie), movie.Year));

            if (watchUnresolved)
                unresolvedWatchCandidateCount++;

            var watch = watchAggregation is not null && !watchUnresolved
                ? watchAggregation.Aggregates.GetValueOrDefault(identity.TmdbId) ?? EmptyWatch(policy, asOfUtc)
                : null;

            var input = new MovieScoringInput
            {
                Identity = identity,
                Release = RadarrMovieMapper.MapRelease(movie),
                File = RadarrMovieMapper.MapFileState(movie),
                Watch = watch,
                Ratings = RadarrMovieMapper.MapRatings(movie, asOfUtc),
                Credits = credits,
                RadarrTagIds = movie.Tags,
                IsOnRadarrImportList = listedTmdbIds?.Contains(identity.TmdbId),
                Requests = requestIndex?.ForMovie(identity.TmdbId),
            };

            var correlation = MovieIdentityCorrelation.Resolved(new()
                {
                    Source = MovieSource.Radarr,
                    SourceId = identity.TmdbId.ToString(CultureInfo.InvariantCulture),
                },
                identity,
                CorrelationConfidence.Confirmed,
                asOfUtc);

            var sourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                [SourceNames.Radarr] = asOfUtc,
                [SourceNames.Tautulli] = watch is not null
                    ? asOfUtc
                    : null,
                [SourceNames.Tmdb] = creditsAsOfUtc,
            };

            if (policy.ProtectRadarrListMovies)
                sourceDataTimestamps[SourceNames.RadarrImportLists] = importListsAsOfUtc;

            // No key at all when Seerr was neither configured nor needed; null when it was read and failed.
            if (requestsAttempted)
                sourceDataTimestamps[SourceNames.Seerr] = requestIndex is null
                    ? null
                    : asOfUtc;

            candidates.Add(new()
            {
                Correlation = correlation,
                MovieTitle = movie.Title,
                ReleaseYear = movie.Year,
                Input = input,
                SourceDataTimestamps = sourceDataTimestamps,
                LatestRequester = requestIndex?.MovieLatestRequester(identity.TmdbId),
                StorageLocation = RadarrMovieMapper.MapStorageLocation(movie),
            });
        }

        if (unresolvedWatchCandidateCount > 0)
            failures.Add(new()
            {
                Source = SourceNames.Tautulli,
                ErrorMessage =
                    "Some movie watch history could not be correlated to a stable identity, so watch activity is " +
                    $"unavailable for {unresolvedWatchCandidateCount} movie(s) it could belong to.",
                OccurredUtc = asOfUtc,
            });

        return new()
        {
            InventoryAvailable = true,
            Candidates = candidates,
            Failures = failures,
        };
    }

    /// <summary>Every title Radarr knows the movie by, so uncorrelated history under another title matches.</summary>
    private static IEnumerable<string?> Titles(RadarrMovie movie) =>
        movie
            .AlternateTitles
            .Select(alternate => alternate.Title)
            .Prepend(movie.OriginalTitle)
            .Prepend(movie.Title);

    /// <summary>Returns null when Tautulli is unavailable, which leaves every movie's watch data unavailable.</summary>
    private async Task<MovieWatchAggregation?> GatherWatchAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        List<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken)
    {
        try
        {
            return await watchAggregator
                .AggregateAsync(policy, asOfUtc, cancellationToken)
                .ConfigureAwait(false);
        }

        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            failures.Add(Failure(SourceNames.Tautulli, ex, asOfUtc));

            return null;
        }
    }

    /// <summary>
    ///     Reads the full Seerr history once. Returns a null index when it is unavailable, and whether Seerr was read
    ///     or needed at all: an unconfigured Seerr with the request rule off is neither, and records nothing.
    /// </summary>
    private async Task<(MediaRequestIndex? Index, bool Attempted)> GatherRequestsAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        List<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken)
    {
        var severity = policy.ProtectRecentlyRequestedMovies
            ? SourceFailureSeverity.Blocking
            : SourceFailureSeverity.Informational;

        if (!requests.IsConfigured)
        {
            if (!policy.ProtectRecentlyRequestedMovies)
                return (null, false);

            failures.Add(SeerrRequestFailures.NotConfigured(asOfUtc));

            return (null, true);
        }

        try
        {
            var history = await requests
                .GetHistoryAsync(null, cancellationToken)
                .ConfigureAwait(false);

            return (MediaRequestIndex.Build(history,
                    RequestCountingOptions.Default,
                    asOfUtc - policy.RecentlyRequestedGracePeriod,
                    asOfUtc),
                true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            failures.Add(SeerrRequestFailures.ReadFailed(ex, severity, asOfUtc));

            return (null, true);
        }
    }

    private async Task<(IReadOnlySet<int>? TmdbIds, DateTimeOffset? AsOfUtc)> GatherImportListsAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        List<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken)
    {
        if (!policy.ProtectRadarrListMovies)
            return (null, null);

        try
        {
            var tmdbIds = await importLists
                .GetListedTmdbIdsAsync(cancellationToken)
                .ConfigureAwait(false);

            return (tmdbIds, asOfUtc);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            failures.Add(Failure(SourceNames.RadarrImportLists, ex, asOfUtc));

            return (null, null);
        }
    }

    private async Task<(MovieCredits? Credits, DateTimeOffset? AsOfUtc, bool SourceAvailable)> GatherCreditsAsync(
        int tmdbId,
        DateTimeOffset asOfUtc,
        List<RankingRunSourceFailure> failures,
        Func<bool> failureAlreadyRecorded,
        Action markFailureRecorded,
        CancellationToken cancellationToken)
    {
        try
        {
            var credits = await metadataProvider
                .GetCreditsAsync(tmdbId, cancellationToken)
                .ConfigureAwait(false);

            return (credits, asOfUtc, true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!failureAlreadyRecorded())
            {
                failures.Add(Failure(SourceNames.Tmdb, ex, asOfUtc));
                markFailureRecorded();
            }

            var sourceAvailable = ex is not HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };

            return (null, null, sourceAvailable);
        }
    }

    private static MovieWatchAggregate EmptyWatch(ScoringPolicyContext policy, DateTimeOffset asOfUtc) =>
        new(0, 0, null, asOfUtc - policy.WatchLookbackWindow, asOfUtc, asOfUtc);

    private static RankingRunSourceFailure Failure(string source, Exception ex, DateTimeOffset asOfUtc) =>
        new()
        {
            Source = source,
            ErrorMessage = ex.Message is { Length: > 0 } message
                ? message
                : ex.GetType()
                    .Name,
            OccurredUtc = asOfUtc,
        };

    public static class SourceNames
    {
        public const string Radarr = "Radarr";
        public const string RadarrImportLists = "Radarr import lists";
        public const string Tautulli = "Tautulli";
        public const string Tmdb = "Tmdb";

        /// <summary>The Seerr failure source and the <c>"Seerr"</c> source-timestamp key.</summary>
        public const string Seerr = SeerrRequestFailures.Source;
    }
}
