namespace Cleanarr.Application.Ranking;

/// <summary>
///     Orchestrates a single ranking run end to end and deterministically against one pinned instant:
///     load the versioned policy and protection rules, gather scoring inputs from every integration,
///     evaluate eligibility and protection, score only complete unprotected candidates, atomically persist
///     the run and its snapshots/contributions, and build storage recommendations from a fresh
///     measurement. Every step is pinned to a single <see cref="IClock.UtcNow" /> reading so the run is
///     reproducible. Independent integration and storage-measurement failures are recorded on the run without
///     ever being converted into permission to clean up an affected movie; a missing Radarr inventory fails the
///     run outright and persists no partial snapshots.
/// </summary>
public sealed class RankingWorkflow(
    IClock clock,
    IScoringPolicyStore policyStore,
    IProtectionRuleStore protectionRuleStore,
    IRankingInputGatherer inputGatherer,
    IEligibilityEvaluator eligibilityEvaluator,
    IMovieProtectionEvaluator protectionEvaluator,
    IScoreAggregator scoreAggregator,
    IStorageMeasurementProvider measurementProvider,
    IStorageRecommendationSelector recommendationSelector,
    IRankingSnapshotStore snapshotStore,
    IRankingRunStore runStore,
    IRankingProgressReporter progress,
    ISeerrRequesterDirectory requesterDirectory
) : IRankingWorkflow
{
    public async Task<IReadOnlyList<RankingSnapshot>> RunAsync(CancellationToken cancellationToken = default)
    {
        using var activity = CleanarrTelemetry.ActivitySource.StartActivity("cleanarr.ranking.workflow");
        progress.Start();
        var asOfUtc = clock.UtcNow;

        progress.Report(RankingProgressPhase.LoadingPolicy);

        var policyDefinition = await policyStore
            .GetCurrentDefinitionAsync(cancellationToken)
            .ConfigureAwait(false);

        var policy = policyDefinition.Policy;

        var enabledRuleWeights = policyDefinition
            .RuleSettings
            .Where(s => s.IsEnabled)
            .Select(s => new ScoringRuleWeight
            {
                RuleId = s.RuleId,
                Weight = s.Weight,
            })
            .ToList();

        progress.Report(RankingProgressPhase.LoadingProtectionRules);

        var protectionRules = await protectionRuleStore
            .GetActiveRulesAsync(cancellationToken)
            .ConfigureAwait(false);

        var protectionPolicy = ProtectionPolicyFactory.FromRules(protectionRules);

        var runId = await runStore
            .StartRunAsync(policy.PolicyVersion, asOfUtc, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var gathered = await inputGatherer
                .GatherAsync(policy, asOfUtc, cancellationToken)
                .ConfigureAwait(false);

            if (!gathered.InventoryAvailable)
            {
                activity?.SetStatus(ActivityStatusCode.Error, "inventory_unavailable");

                await runStore
                    .FailRunAsync(runId, clock.UtcNow, gathered.Failures, cancellationToken)
                    .ConfigureAwait(false);

                return [];
            }

            CleanarrTelemetry.RankingCandidateCount.Record(gathered.Candidates.Count);
            activity?.SetTag("cleanarr.ranking.candidate_count", gathered.Candidates.Count);
            activity?.SetTag("cleanarr.ranking.source_failure_count", gathered.Failures.Count);
            var snapshots = new List<RankingSnapshot>(gathered.Candidates.Count);

            for (var index = 0; index < gathered.Candidates.Count; index++)
            {
                progress.Report(RankingProgressPhase.EvaluatingAndScoring, index + 1, gathered.Candidates.Count);

                snapshots.Add(BuildSnapshot(runId,
                    gathered.Candidates[index],
                    policy,
                    protectionPolicy,
                    enabledRuleWeights,
                    asOfUtc));
            }

            progress.Report(RankingProgressPhase.SavingResults);

            await snapshotStore
                .SaveAsync(runId, snapshots, cancellationToken)
                .ConfigureAwait(false);

            var recommendation = await BuildRecommendationAsync(snapshots, policy, asOfUtc, cancellationToken)
                .ConfigureAwait(false);

            IReadOnlyList<RankingRunSourceFailure> failures = recommendation.MeasurementFailure is { } storageFailure
                ? [.. gathered.Failures, storageFailure]
                : gathered.Failures;

            await runStore
                .CompleteRunAsync(runId,
                    clock.UtcNow,
                    recommendation.StorageFreeBytes,
                    recommendation.StorageTotalBytes,
                    recommendation.StorageAsOfUtc,
                    recommendation.ItemCount,
                    recommendation.TotalReclaimedBytes,
                    failures,
                    cancellationToken)
                .ConfigureAwait(false);

            // Only a completed run replaces the requester names, so a failed run never shows mismatched ones.
            requesterDirectory.Replace(SeerrRequestLibrary.Movies,
                runId,
                gathered
                    .Candidates
                    .Where(candidate => candidate.Input?.Requests is { RequestCount: > 0 })
                    .Select(candidate => new SeerrRequestDisplay(SeerrRequestLibrary.Movies,
                        candidate.Input!.Identity.TmdbId,
                        candidate.Input.Requests!.LatestRequestedUtc!.Value,
                        candidate.Input.Requests.RequestCount,
                        candidate.LatestRequester?.DisplayName,
                        candidate.LatestRequester?.Id)));

            activity?.SetStatus(ActivityStatusCode.Ok);

            return snapshots;
        }
        catch (OperationCanceledException)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "cancelled");

            await TryFailAsync(runId, "Ranking run was cancelled.")
                .ConfigureAwait(false);

            throw;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, "failed");

            await TryFailAsync(runId,
                    ex.Message is { Length: > 0 } message
                        ? message
                        : ex.GetType()
                            .Name)
                .ConfigureAwait(false);

            throw;
        }
        finally
        {
            progress.Complete();
        }
    }

    private RankingSnapshot BuildSnapshot(
        Guid runId,
        RankingCandidate candidate,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        IReadOnlyList<ScoringRuleWeight> enabledRuleWeights,
        DateTimeOffset asOfUtc)
    {
        var input = candidate.Input ??
                    throw new InvalidOperationException(
                        "A resolved ranking candidate must carry a scoring input; unresolved identities are not built here.");

        var eligibility = eligibilityEvaluator.Evaluate(input, asOfUtc);
        var protection = protectionEvaluator.Evaluate(candidate.Correlation, input, policy, protectionPolicy, asOfUtc);

        ScoreBreakdown? score = null;

        if (eligibility.IsEligible && !protection.IsProtected)
        {
            var aggregation = scoreAggregator.Aggregate(input, policy, enabledRuleWeights, asOfUtc);
            score = aggregation.Breakdown;
        }

        return new()
        {
            RunId = runId,
            Movie = input.Identity,
            MovieTitle = candidate.MovieTitle,
            ReleaseYear = candidate.ReleaseYear,
            People = input.Credits?.People ?? [],
            Eligibility = eligibility,
            Protection = protection,
            Score = score,
            ReclaimableBytes = input.File.HasFile
                ? input.File.FileSizeBytes
                : null,
            LastWatchedUtc = input.Watch?.LastWatchedUtc,
            Requests = input.Requests,
            SeerrLatestRequesterId = input.Requests is { RequestCount: > 0 }
                ? candidate.LatestRequester?.Id
                : null,
            DistinctViewersInLookback = input.Watch?.DistinctViewersInLookback,
            SourceDataTimestamps = candidate.SourceDataTimestamps,
            PolicyVersion = policy.PolicyVersion,
            CalculatedAtUtc = asOfUtc,
        };
    }

    private async Task<RecommendationTotals> BuildRecommendationAsync(
        IReadOnlyList<RankingSnapshot> snapshots,
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken)
    {
        StorageMeasurement? measurement;

        try
        {
            measurement = await measurementProvider
                .GetCurrentAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (StorageMeasurementFailure.IsMeasurementFailure(ex))
        {
            // The snapshots are already saved and stay valid; only the recommendation is withheld, and the failure
            // is recorded on the run instead of failing it.
            return new()
            {
                MeasurementFailure = new()
                {
                    Source = RankingInputGatherer.SourceNames.Storage,
                    ErrorMessage = ex.Message is { Length: > 0 } message
                        ? message
                        : ex.GetType()
                            .Name,
                    OccurredUtc = asOfUtc,
                },
            };
        }

        if (measurement is null)
            return RecommendationTotals.None;

        var age = asOfUtc - measurement.AsOfUtc;

        if (age > policy.StorageMeasurementFreshnessThreshold)
            // Stale storage: record the measurement for traceability but never produce a recommendation
            // set from data too old to trust.
            return new()
            {
                StorageFreeBytes = measurement.FreeBytes,
                StorageTotalBytes = measurement.TotalBytes,
                StorageAsOfUtc = measurement.AsOfUtc,
                ItemCount = null,
                TotalReclaimedBytes = null,
            };

        var set = recommendationSelector.Select(snapshots, measurement.FreeBytes, policy.FreeSpaceBufferBytes, asOfUtc);

        return new()
        {
            StorageFreeBytes = measurement.FreeBytes,
            StorageTotalBytes = measurement.TotalBytes,
            StorageAsOfUtc = measurement.AsOfUtc,
            ItemCount = set.Items.Count,
            TotalReclaimedBytes = set.Items.Count == 0
                ? 0
                : set.Items[^1].CumulativeReclaimedBytes,
        };
    }

    private async Task TryFailAsync(Guid runId, string message)
    {
        try
        {
            // Persist the failed state on a non-cancellable token so a cancelled run is still recorded
            // as failed rather than silently left in the Running state.
            await runStore
                .FailRunAsync(runId,
                    clock.UtcNow,
                    [
                        new()
                        {
                            Source = "Workflow",
                            ErrorMessage = message,
                            OccurredUtc = clock.UtcNow,
                        },
                    ],
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // Best effort: never mask the original failure with a bookkeeping error.
        }
    }

    private sealed record RecommendationTotals
    {
        public static readonly RecommendationTotals None = new();

        public long? StorageFreeBytes { get; init; }

        public long? StorageTotalBytes { get; init; }

        public DateTimeOffset? StorageAsOfUtc { get; init; }

        public int? ItemCount { get; init; }

        public long? TotalReclaimedBytes { get; init; }

        public RankingRunSourceFailure? MeasurementFailure { get; init; }
    }
}
