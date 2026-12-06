namespace Cleanarr.Application.Radarr;

/// <summary>Execution-time revalidation of one Radarr movie deletion.</summary>
internal interface IMovieDeletionRevalidator
{
    /// <summary>Completes only when the movie may still be deleted, recording what it learns in the audit.</summary>
    Task RevalidateAsync(int radarrId, int tmdbId, DeletionAuditContext audit, CancellationToken cancellationToken);
}

/// <summary>
///     Default <see cref="IMovieDeletionRevalidator" />. It rebuilds the movie's eligibility and protection inputs
///     from current sources (the Radarr record and tags, Radarr import lists, and TMDb credits when person or company
///     rules exist) and evaluates them with the ranking run's evaluators against the current policy and active
///     protection rules. Watch activity comes from the latest completed ranking snapshot, so the policy's
///     data-freshness threshold refuses deletions driven by a stale ranking. Unavailable data and uninterpretable
///     rules are always vetoes, never permission to delete. While the policy protects recently requested movies, Seerr
///     request history for the request window is read live, never carried forward from the snapshot, so a request made
///     after the ranking refuses the deletion. The Radarr record is read last to keep the gap before the DELETE short.
/// </summary>
internal sealed class MovieDeletionRevalidator(
    IRadarrClient client,
    IRankingSnapshotStore snapshotStore,
    IScoringPolicyStore policyStore,
    IProtectionRuleStore protectionRuleStore,
    IRadarrImportListProvider importLists,
    ITmdbMovieMetadataProvider metadataProvider,
    IEligibilityEvaluator eligibilityEvaluator,
    IMovieProtectionEvaluator protectionEvaluator,
    ISeerrRequestHistoryProvider requests,
    IClock clock
) : IMovieDeletionRevalidator
{
    /// <summary>Completes only when the movie may still be deleted, recording what it learns in the audit.</summary>
    public async Task RevalidateAsync(
        int radarrId,
        int tmdbId,
        DeletionAuditContext audit,
        CancellationToken cancellationToken)
    {
        var snapshot = await snapshotStore
            .GetLatestForMovieAsync(tmdbId, cancellationToken)
            .ConfigureAwait(false);

        if (snapshot is not null)
        {
            audit.Title = snapshot.MovieTitle;
            audit.Ranking = ToAuditRanking(snapshot);

            // Every snapshot of a movie run is stamped with the run's pinned instant, so this is the run's start.
            audit.RankingStartedUtc = snapshot.CalculatedAtUtc;
        }

        var policy = (await policyStore
                .GetCurrentDefinitionAsync(cancellationToken)
                .ConfigureAwait(false))
            .Policy;

        audit.RevalidationPolicyVersion = policy.PolicyVersion;
        audit.ClearSeerrRecordAfterDeletion = policy.ClearSeerrRecordAfterDeletion;

        var unparsableRules = new List<ProtectionRuleDefinition>();

        var protectionPolicy = ProtectionPolicyFactory.FromRules(await protectionRuleStore
                .GetActiveRulesAsync(cancellationToken)
                .ConfigureAwait(false),
            unparsableRules);

        var credits = await TryGetCreditsAsync(tmdbId, protectionPolicy, cancellationToken)
            .ConfigureAwait(false);

        var isOnImportList = await TryGetImportListMembershipAsync(tmdbId, policy, cancellationToken)
            .ConfigureAwait(false);

        var requestSummary = await TryGetRequestSummaryAsync(tmdbId, policy, cancellationToken)
            .ConfigureAwait(false);

        var movies = await client
            .GetMoviesAsync(cancellationToken)
            .ConfigureAwait(false);

        var current = movies.SingleOrDefault(movie => movie.Id == radarrId);

        if (current is null)
            throw new DeletionIdentityChangedException($"Radarr movie #{radarrId} no longer exists.");

        if (current.TmdbId != tmdbId)
            throw new DeletionIdentityChangedException(
                $"Radarr movie #{radarrId} no longer matches TMDb #{tmdbId}; deletion was not sent.");

        audit.Title ??= current.Title;

        var vetoes = GetCurrentVetoes(current,
            snapshot,
            policy,
            protectionPolicy,
            unparsableRules,
            credits,
            isOnImportList,
            requestSummary);

        if (vetoes.Count > 0)
            throw new DeletionRefusedException(vetoes);
    }

    private static DeletionAuditRanking ToAuditRanking(RankingSnapshot snapshot) =>
        new()
        {
            RunId = snapshot.RunId,
            PolicyVersion = snapshot.PolicyVersion,
            // The audited total leaves the requester rule out too: it is the sum of the retained contributions, so the
            // stored breakdown adds up to it and the requester rule's value cannot be derived from the difference.
            // Summing, rather than subtracting from the ranked total, keeps the other contributions exact whatever the
            // requester rule's weight.
            TotalScore = snapshot
                .Score
                ?.Contributions
                .Where(contribution => contribution.RuleId != ScoringRuleIds.RequesterUnwatched)
                .Sum(contribution => contribution.WeightedContribution),
            // The requester rule's value is per-user activity data, so it never reaches an audit row (design 09 §5.5).
            Contributions = snapshot
                .Score
                ?.Contributions
                .Where(contribution => contribution.RuleId != ScoringRuleIds.RequesterUnwatched)
                .Select(contribution => new DeletionAuditScoreContribution(contribution.RuleId,
                    contribution.DisplayName,
                    contribution.NormalizedValue,
                    contribution.Weight,
                    contribution.WeightedContribution))
                .ToList() ?? [],
        };

    private List<string> GetCurrentVetoes(
        RadarrMovie current,
        RankingSnapshot? snapshot,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        IReadOnlyList<ProtectionRuleDefinition> unparsableRules,
        MovieCredits? credits,
        bool? isOnImportList,
        RequestHistorySummary? requestSummary)
    {
        if (snapshot is null)
            return ["The movie is not part of the latest completed ranking; run ranking again before deleting it."];

        if (snapshot.Movie.RadarrId != current.Id)
            return
            [
                "The latest ranking recorded a different Radarr record for this movie; run ranking again before " +
                "deleting it.",
            ];

        // The caller has verified a positive TMDb ID, so a stable identity always maps.
        var identity = RadarrMovieMapper.TryMapIdentity(current)!;
        var now = clock.UtcNow;

        var input = new MovieScoringInput
        {
            Identity = identity,
            Release = RadarrMovieMapper.MapRelease(current),
            File = RadarrMovieMapper.MapFileState(current),
            Watch = WatchFromSnapshot(snapshot, policy),
            Ratings = RadarrMovieMapper.MapRatings(current, now),
            Credits = credits,
            RadarrTagIds = current.Tags,
            IsOnRadarrImportList = isOnImportList,
            Requests = requestSummary,
        };

        var correlation = MovieIdentityCorrelation.Resolved(new()
            {
                Source = MovieSource.Radarr,
                SourceId = identity.TmdbId.ToString(CultureInfo.InvariantCulture),
            },
            identity,
            CorrelationConfidence.Confirmed,
            now);

        var eligibility = eligibilityEvaluator.Evaluate(input, now);
        var protection = protectionEvaluator.Evaluate(correlation, input, policy, protectionPolicy, now);

        var vetoes = eligibility
            .Findings
            .Select(finding => $"{finding.Reason}: {finding.Explanation}")
            .Concat(protection.Findings.Select(finding => $"{finding.Reason}: {finding.Explanation}"))
            .Concat(unparsableRules.Select(rule =>
                $"{rule.Reason}: Active protection rule '{rule.DisplayLabel}' cannot be interpreted, so it cannot " +
                "be ruled out."))
            .ToList();

        // The freshness check above only catches old data; a future timestamp cannot prove freshness either.
        if (snapshot.CalculatedAtUtc > now || input.Watch?.DataAsOfUtc > now)
            vetoes.Add($"{ProtectionReason.MissingRequiredData}: The latest ranking's watch activity is dated in the " +
                       "future, so its freshness cannot be verified.");

        return vetoes;
    }

    /// <summary>
    ///     Credits are only needed to evaluate person and company rules. When such rules exist, a failed lookup
    ///     leaves credits unavailable, which the protection evaluator treats as a veto.
    /// </summary>
    private async Task<MovieCredits?> TryGetCreditsAsync(
        int tmdbId,
        ProtectionPolicy protectionPolicy,
        CancellationToken cancellationToken)
    {
        if (protectionPolicy.AllowlistedPeople.Count == 0 && protectionPolicy.AllowlistedCompanyTmdbIds.Count == 0)
            return null;

        try
        {
            return await metadataProvider
                .GetCreditsAsync(tmdbId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Unknown membership (null) is a veto whenever the policy protects import-list movies.</summary>
    private async Task<bool?> TryGetImportListMembershipAsync(
        int tmdbId,
        ScoringPolicyContext policy,
        CancellationToken cancellationToken)
    {
        if (!policy.ProtectRadarrListMovies)
            return null;

        try
        {
            var listed = await importLists
                .GetListedTmdbIdsAsync(cancellationToken)
                .ConfigureAwait(false);

            return listed.Contains(tmdbId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    ///     Reads the movie's Seerr requests in the request window, live. With the rule off Seerr is never called, and the
    ///     null summary produces no finding. With it on, any failure (Seerr unconfigured, unreachable, rate limited,
    ///     truncated or missing permission) returns null, which the protection evaluator turns into
    ///     <see cref="ProtectionReason.MissingRequiredData" />. Only the caller's cancellation propagates.
    /// </summary>
    private async Task<RequestHistorySummary?> TryGetRequestSummaryAsync(
        int tmdbId,
        ScoringPolicyContext policy,
        CancellationToken cancellationToken)
    {
        if (!policy.ProtectRecentlyRequestedMovies)
            return null;

        var now = clock.UtcNow;
        var since = now - policy.RecentlyRequestedGracePeriod;

        try
        {
            var history = await requests
                .GetHistoryAsync(since, cancellationToken)
                .ConfigureAwait(false);

            return MediaRequestIndex
                .Build(history, RequestCountingOptions.Default, since, now)
                .ForMovie(tmdbId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    ///     Rebuilds the latest ranking's watch result for the protection evaluator's availability and freshness
    ///     checks. Total plays are not persisted on snapshots, so the distinct-viewer count stands in as its lower
    ///     bound; no score is calculated from this aggregate.
    /// </summary>
    private static MovieWatchAggregate? WatchFromSnapshot(RankingSnapshot snapshot, ScoringPolicyContext policy)
    {
        if (snapshot.DistinctViewersInLookback is not { } viewers)
            return null;

        snapshot.SourceDataTimestamps.TryGetValue(RankingInputGatherer.SourceNames.Tautulli, out var dataAsOfUtc);

        return new(viewers,
            viewers,
            snapshot.LastWatchedUtc,
            snapshot.CalculatedAtUtc - policy.WatchLookbackWindow,
            snapshot.CalculatedAtUtc,
            dataAsOfUtc);
    }
}
