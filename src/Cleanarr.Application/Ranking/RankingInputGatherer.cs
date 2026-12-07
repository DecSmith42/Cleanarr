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
///     policy protects recently requested movies or the requester rule is on (README X3). While the requester rule is
///     on, the Seerr and Tautulli user lists are read, each in its own failure boundary, and each movie gets a
///     <see cref="RequesterWatchSummary" /> (design 09 §6.1). The user lists and the per-movie viewing accounts stay in
///     memory and are dropped when gathering ends.
/// </summary>
public sealed class RankingInputGatherer(
    IRadarrInventoryProvider inventory,
    IRadarrImportListProvider importLists,
    ITautulliWatchAggregator watchAggregator,
    ITmdbMovieMetadataProvider metadataProvider,
    ISeerrRequestHistoryProvider requests,
    int? debugItemLimit = null,
    IRankingProgressReporter? progress = null,
    IRequesterAccountSource? requesterAccounts = null,
    ILogger<RankingInputGatherer>? logger = null
) : IRankingInputGatherer
{
    public async Task<RankingInputGatheringResult> GatherAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        bool requesterWatchEnabled = false,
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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
            await GatherRequestsAsync(policy, requesterWatchEnabled, asOfUtc, failures, cancellationToken)
                .ConfigureAwait(false);

        // The user lists are read only while the requester rule is on, and only when there is history to match.
        var accounts = requesterWatchEnabled && requestIndex is not null
            ? await RequesterAccounts
                .ReadAsync(requesterAccounts, asOfUtc, failures, cancellationToken)
                .ConfigureAwait(false)
            : null;

        var tally = new RequesterWatchTally();
        var unattributedRequestedCount = 0;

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
                RequesterWatch = requesterWatchEnabled
                    ? RequesterWatch(identity.TmdbId, requestIndex, accounts, watch, watchAggregation, policy, asOfUtc, tally)
                    : null,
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

            // Only while the lists were read. Null marks a requested movie whose summary a failed list left unavailable,
            // so the ranking page can list the movies each user-list failure touched.
            if (accounts is not null && requestIndex is not null)
            {
                var requested = requestIndex.ForMovie(identity.TmdbId)
                                    .RequestCount >
                                0;

                // A play with no account cannot be matched to a requester either, so it is reported with the Tautulli
                // user list, which is where the account would have come from. It is reported only while both user
                // lists were read: a failed list already accounts for every requested movie, once per source.
                var unattributed = requested &&
                                   !accounts.SeerrUsersFailed &&
                                   !accounts.TautulliUsersFailed &&
                                   watch is not null &&
                                   Unattributed(identity.TmdbId, watchAggregation);

                if (unattributed)
                    unattributedRequestedCount++;

                sourceDataTimestamps[SourceNames.SeerrUsers] = requested && accounts.SeerrUsersFailed
                    ? null
                    : asOfUtc;

                sourceDataTimestamps[SourceNames.TautulliUsers] = (requested && accounts.TautulliUsersFailed) || unattributed
                    ? null
                    : asOfUtc;
            }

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

        if (requesterWatchEnabled)
            RequesterAccounts.LogCounts(logger, "movies", tally);

        if (unattributedRequestedCount > 0)
            failures.Add(RequesterWatchFailures.UnattributedPlays(unattributedRequestedCount, "movie(s)", asOfUtc));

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

    /// <summary>Whether the movie has a play in the window that carries no Plex account.</summary>
    private static bool Unattributed(int tmdbId, MovieWatchAggregation? watchAggregation) =>
        watchAggregation?.UnattributedPlayTmdbIds.Contains(tmdbId) == true;

    /// <summary>
    ///     The movie's requester summary (design 09 §6.1 step 4): null when the history or its watch data is unavailable,
    ///     or when it has a counted request and either user list failed or one of its plays carries no account. A movie
    ///     with no counted request needs neither list and gets the zero summary.
    /// </summary>
    private static RequesterWatchSummary? RequesterWatch(
        int tmdbId,
        MediaRequestIndex? requestIndex,
        RequesterAccounts? accounts,
        MovieWatchAggregate? watch,
        MovieWatchAggregation? watchAggregation,
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        RequesterWatchTally tally)
    {
        if (requestIndex is null || watch is null || watchAggregation is null)
            return null;

        var requesters = requestIndex.MovieRequesters(tmdbId);

        if (requesters.Count == 0)
            return RequesterWatchSummary.NotRequested;

        if (accounts?.Matcher is not { } matcher || Unattributed(tmdbId, watchAggregation))
            return null;

        return RequesterWatchSummaryBuilder.Build(requesters,
            matcher,
            watchAggregation.ViewerAccounts.GetValueOrDefault(tmdbId) ?? new HashSet<long>(),
            asOfUtc - policy.WatchLookbackWindow,
            asOfUtc,
            policy.RequesterWatchMinimumRequestAge,
            tally);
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

        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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
    ///     or needed at all: an unconfigured Seerr with both the request rule and the requester rule off is neither, and
    ///     records nothing.
    /// </summary>
    private async Task<(MediaRequestIndex? Index, bool Attempted)> GatherRequestsAsync(
        ScoringPolicyContext policy,
        bool requesterWatchEnabled,
        DateTimeOffset asOfUtc,
        List<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken)
    {
        var severity = policy.ProtectRecentlyRequestedMovies || requesterWatchEnabled
            ? SourceFailureSeverity.Blocking
            : SourceFailureSeverity.Informational;

        if (!requests.IsConfigured)
        {
            if (!policy.ProtectRecentlyRequestedMovies && !requesterWatchEnabled)
                return (null, false);

            if (policy.ProtectRecentlyRequestedMovies)
                failures.Add(SeerrRequestFailures.NotConfigured(asOfUtc));

            if (requesterWatchEnabled)
                failures.Add(RequesterWatchFailures.SeerrNotConfigured(asOfUtc));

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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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

            // A rejected key or a timed-out request would fail the same way for every remaining movie, so TMDb is not
            // asked again in this run.
            var sourceAvailable = ex is not (HttpRequestException { StatusCode: HttpStatusCode.Unauthorized }
                or HttpRequestException { InnerException: TimeoutException }
                or OperationCanceledException);

            return (null, null, sourceAvailable);
        }
    }

    private static MovieWatchAggregate EmptyWatch(ScoringPolicyContext policy, DateTimeOffset asOfUtc) =>
        new(0, 0, null, asOfUtc - policy.WatchLookbackWindow, asOfUtc, asOfUtc);

    /// <summary>
    ///     A source failure for <paramref name="ex" />. A cancellation reaches here only when the run's own token was not
    ///     cancelled (that one is rethrown), so it is a request that timed out, such as an <see cref="HttpClient" />
    ///     timeout, and is reported as one rather than as a cancelled run.
    /// </summary>
    private static RankingRunSourceFailure Failure(string source, Exception ex, DateTimeOffset asOfUtc) =>
        new()
        {
            Source = source,
            ErrorMessage = ex switch
            {
                OperationCanceledException => $"The {DisplayName(source)} request timed out.",
                { Message.Length: > 0 } => ex.Message,
                _ => ex.GetType()
                    .Name,
            },
            OccurredUtc = asOfUtc,
        };

    /// <summary>The source as the product names it; the source names themselves are persisted keys.</summary>
    private static string DisplayName(string source) =>
        source == SourceNames.Tmdb
            ? "TMDb"
            : source;

    public static class SourceNames
    {
        public const string Radarr = "Radarr";
        public const string RadarrImportLists = "Radarr import lists";
        public const string Tautulli = "Tautulli";
        public const string Tmdb = "Tmdb";

        /// <summary>The Seerr failure source and the <c>"Seerr"</c> source-timestamp key.</summary>
        public const string Seerr = SeerrRequestFailures.Source;

        /// <summary>The Seerr user-list failure source and source-timestamp key (requester rule only).</summary>
        public const string SeerrUsers = RequesterWatchFailures.SeerrUsersSource;

        /// <summary>The Tautulli user-list failure source and source-timestamp key (requester rule only).</summary>
        public const string TautulliUsers = RequesterWatchFailures.TautulliUsersSource;
    }
}
