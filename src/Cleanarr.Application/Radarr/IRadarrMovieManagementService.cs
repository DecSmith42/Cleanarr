namespace Cleanarr.Application.Radarr;

/// <summary>Revalidates and executes explicit Radarr movie-management requests.</summary>
public interface IRadarrMovieManagementService
{
    /// <summary>
    ///     Deletes a Radarr movie record and its files. Throws <see cref="DeletionIdentityChangedException" /> when
    ///     the record no longer exists or now belongs to another movie, <see cref="DeletionRefusedException" /> when
    ///     execution-time revalidation finds the movie ineligible, protected, or unverifiable, and
    ///     <see cref="DeletionAuditUnavailableException" /> when the attempt cannot be audited before the DELETE.
    ///     Nothing is deleted in any of those cases. Every attempt is recorded through <see cref="DeletionAuditor" />.
    /// </summary>
    Task DeleteMovieAsync(
        int radarrId,
        int tmdbId,
        DeletionTrigger trigger,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="IRadarrMovieManagementService" />. Execution-time revalidation rebuilds the movie's
///     eligibility and protection inputs from current sources (the Radarr record and tags, Radarr import lists, and
///     TMDb credits when person or company rules exist) and evaluates them with the ranking run's evaluators against
///     the current policy and active protection rules. Watch activity comes from the latest completed ranking
///     snapshot, so the policy's data-freshness threshold refuses deletions driven by a stale ranking. Unavailable
///     data and uninterpretable rules are always vetoes, never permission to delete. The Radarr record is read last
///     to keep the gap before the DELETE short; only the write-ahead audit entry is saved in between.
/// </summary>
public sealed class RadarrMovieManagementService(
    IRadarrClient client,
    IRankingSnapshotStore snapshotStore,
    IScoringPolicyStore policyStore,
    IProtectionRuleStore protectionRuleStore,
    IRadarrImportListProvider importLists,
    ITmdbMovieMetadataProvider metadataProvider,
    IEligibilityEvaluator eligibilityEvaluator,
    IMovieProtectionEvaluator protectionEvaluator,
    IClock clock,
    DeletionAuditor auditor
) : IRadarrMovieManagementService
{
    public Task DeleteMovieAsync(
        int radarrId,
        int tmdbId,
        DeletionTrigger trigger,
        CancellationToken cancellationToken = default)
    {
        if (radarrId <= 0)
            throw new ArgumentOutOfRangeException(nameof(radarrId), radarrId, "Radarr movie ID must be positive.");

        if (tmdbId <= 0)
            throw new ArgumentOutOfRangeException(nameof(tmdbId), tmdbId, "TMDb movie ID must be positive.");

        var audit = new DeletionAuditContext(DeletionMediaKind.Movie, radarrId, trigger)
        {
            TmdbId = tmdbId,
        };

        return auditor.ExecuteAsync(audit,
            () => RevalidateAsync(radarrId, tmdbId, audit, cancellationToken),
            () => client.DeleteMovieAsync(radarrId, cancellationToken),
            cancellationToken);
    }

    /// <summary>Completes only when the movie may still be deleted, recording what it learns in the audit.</summary>
    private async Task RevalidateAsync(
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
        }

        var policy = (await policyStore
                .GetCurrentDefinitionAsync(cancellationToken)
                .ConfigureAwait(false))
            .Policy;

        audit.RevalidationPolicyVersion = policy.PolicyVersion;

        var unparsableRules = new List<ProtectionRuleDefinition>();

        var protectionPolicy = ProtectionPolicyFactory.FromRules(await protectionRuleStore
                .GetActiveRulesAsync(cancellationToken)
                .ConfigureAwait(false),
            unparsableRules);

        var credits = await TryGetCreditsAsync(tmdbId, protectionPolicy, cancellationToken)
            .ConfigureAwait(false);

        var isOnImportList = await TryGetImportListMembershipAsync(tmdbId, policy, cancellationToken)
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
            isOnImportList);

        if (vetoes.Count > 0)
            throw new DeletionRefusedException(vetoes);
    }

    private static DeletionAuditRanking ToAuditRanking(RankingSnapshot snapshot) =>
        new()
        {
            RunId = snapshot.RunId,
            PolicyVersion = snapshot.PolicyVersion,
            TotalScore = snapshot.Score?.TotalScore,
            Contributions = snapshot
                .Score
                ?.Contributions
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
        bool? isOnImportList)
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
