using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

/// <summary>
///     Runs one whole-series TV ranking. In volume mode (a non-legacy <see cref="StorageLayout" />) the run records the
///     layout fingerprint when it starts, allocates each series to a volume from Sonarr's series folder, with its episode
///     file paths as a consistency check, and saves one allocation per snapshot with the snapshots. Any unallocated
///     series adds one <c>Informational</c> <see cref="StorageSourceNames.StorageAllocation" /> failure. It then takes
///     one measurement set, plans the per-volume preview from the run's own allocations, and records one entry per
///     configured volume, plus one <see cref="StorageSourceNames.Storage" /> failure with fixed text for each volume that
///     is not available: <c>Blocking</c> for a volume a Sonarr mapping targets, <c>Informational</c> otherwise. The single
///     storage columns stay null. A legacy run records no storage failure, as before.
/// </summary>
public sealed class TvRankingWorkflow(
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ITvRankingInputGatherer gatherer,
    ITvRankingStore store,
    ITvRankingProgressReporter progress,
    IClock clock,
    ITvStorageRecommendationWorkflow recommendations,
    ISeerrRequesterDirectory requesterDirectory,
    StorageLayout storageLayout,
    IStorageVolumeMeasurementService? volumeMeasurements = null
) : ITvRankingWorkflow
{
    /// <summary>A workflow for the legacy single-path layout.</summary>
    public TvRankingWorkflow(
        ITvPolicyStore policies,
        ITvProtectionStore protections,
        ITvRankingInputGatherer gatherer,
        ITvRankingStore store,
        ITvRankingProgressReporter progress,
        IClock clock,
        ITvStorageRecommendationWorkflow recommendations,
        ISeerrRequesterDirectory requesterDirectory) : this(policies,
        protections,
        gatherer,
        store,
        progress,
        clock,
        recommendations,
        requesterDirectory,
        StorageLayout.Empty) { }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        RankingRunRecord? run = null;
        var phase = "Policy";
        var started = false;
        var completed = false;

        try
        {
            progress.Report(TvRankingProgressPhase.LoadingPolicy, "Loading TV scoring policy");

            var settings = await policies
                .GetCurrentAsync(cancellationToken)
                .ConfigureAwait(false);

            var policy = TvMapping.ToDomain(settings);
            policy.Validate();

            run = new()
            {
                RunId = Guid.NewGuid(),
                StartedUtc = now,
                PolicyVersion = policy.PolicyVersion,
                Status = RankingRunStatus.Running,
                StorageLayoutFingerprint = storageLayout.Fingerprint,
                Failures = [],
            };

            await store
                .StartRunAsync(run, cancellationToken)
                .ConfigureAwait(false);

            started = true;
            phase = "Protection";
            progress.Report(TvRankingProgressPhase.LoadingProtectionRules, "Loading TV protection rules");

            var rules = (await protections
                    .GetActiveAsync(cancellationToken)
                    .ConfigureAwait(false))
                .Select(TvMapping.ToDomain)
                .ToArray();

            phase = "Sonarr";

            var gathered = await gatherer
                .GatherAsync(policy, now, cancellationToken)
                .ConfigureAwait(false);

            run = run with
            {
                Failures = gathered.Failures,
            };

            phase = "Evaluation";
            var evaluator = new SeriesEvaluator();
            List<TvRankingItem> snapshots = [];
            List<SeriesEvaluation> evaluations = [];

            foreach (var input in gathered.Inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();

                progress.Report(TvRankingProgressPhase.EvaluatingAndScoring,
                    "Evaluating and scoring series",
                    snapshots.Count + 1,
                    gathered.Inputs.Count);

                var evaluation = evaluator.Evaluate(input, policy, rules, now);
                evaluations.Add(evaluation);
                var item = TvMapping.ToItem(evaluation);

                // The requester ID is not on the scoring input, so no evaluator sees it; it is set on the item here.
                snapshots.Add(item.SeerrRequestCount is > 0 &&
                              gathered.Requesters.TryGetValue(item.SonarrId, out var requester)
                    ? item with
                    {
                        SeerrLatestRequesterId = requester.Id,
                    }
                    : item);
            }

            // Seasons are ranked only while season candidates are on; otherwise nothing new runs and no row is written.
            TvSeasonRankingResult? seasons = null;

            if (policy.Season.EnableSeasonCandidates)
            {
                phase = "Seasons";

                seasons = TvSeasonRanking.Evaluate(evaluations,
                    gathered.SeasonWatch,
                    policy,
                    rules,
                    now,
                    (current, total) => progress.Report(TvRankingProgressPhase.EvaluatingSeasons,
                        "Evaluating seasons",
                        current,
                        total),
                    cancellationToken);

                run = run with
                {
                    SeasonDiagnostics = seasons.Diagnostics,
                };
            }

            phase = "Storage";

            IReadOnlyDictionary<int, StorageAllocation>? allocations = null;

            if (!storageLayout.IsLegacy)
            {
                allocations = snapshots.ToDictionary(item => item.SonarrId,
                    item => gathered
                        .StorageLocations
                        .GetValueOrDefault(item.SonarrId, ArrStorageLocation.Missing)
                        .Allocate(storageLayout, StorageSource.Sonarr));

                if (StorageSourceNames.AllocationFailure(
                        allocations.Values.Count(allocation => allocation.Code != StorageAllocationCode.Allocated),
                        "series",
                        "series",
                        now) is { } allocationFailure)
                    run = run with
                    {
                        Failures = [.. run.Failures, allocationFailure],
                    };
            }

            TvStorageRecommendation preview;

            if (allocations is null)
                preview = await recommendations
                    .RecommendAsync(snapshots, settings, cancellationToken)
                    .ConfigureAwait(false);
            else
            {
                var measurements =
                    await (volumeMeasurements ?? new UnconfiguredStorageVolumeMeasurementService(storageLayout))
                        .MeasureAsync(cancellationToken)
                        .ConfigureAwait(false);

                preview = await recommendations
                    .RecommendAsync(snapshots,
                        settings,
                        new TvStorageRunContext(storageLayout.Fingerprint, allocations),
                        measurements,
                        cancellationToken)
                    .ConfigureAwait(false);

                var (records, volumeFailures) = StorageVolumeRunRecords.Build(measurements,
                    TvStorageRecommendationWorkflow.ToPlan(preview),
                    storageLayout.VolumesFor(StorageSource.Sonarr),
                    (group, volume) => TvStorageRecommendationWorkflow.SelectedOn(group, volume, allocations),
                    now);

                run = run with
                {
                    Failures = [.. run.Failures, .. volumeFailures],
                    VolumeMeasurements = records,
                };
            }

            run = run with
            {
                StorageFreeBytes = preview.CurrentFreeBytes,
                StorageTotalBytes = preview.StorageTotalBytes,
                StorageAsOfUtc = preview.StorageAsOfUtc,
                RecommendationItemCount = preview.IsAvailable
                    ? preview.Items.Count
                    : null,
                RecommendationTotalReclaimedBytes = preview.IsAvailable
                    ? preview.TotalReclaimedBytes
                    : null,
            };

            phase = "Persistence";
            progress.Report(TvRankingProgressPhase.SavingResults, "Saving TV ranking results");

            await store
                .CompleteRunAsync(run with
                    {
                        Status = RankingRunStatus.Completed,
                        CompletedUtc = clock.UtcNow,
                    },
                    snapshots
                        .OrderByDescending(s => s.TotalScore)
                        .ThenBy(s => s.SonarrId)
                        .ToArray(),
                    allocations,
                    seasons?.Items ?? [],
                    cancellationToken)
                .ConfigureAwait(false);

            completed = true;

            // Only a completed run replaces the requester names, so a failed run never shows mismatched ones.
            requesterDirectory.Replace(SeerrRequestLibrary.Tv,
                run.RunId,
                snapshots
                    .Where(item => item is { SeerrRequestCount: > 0, SeerrLatestRequestedUtc: not null })
                    .Select(item =>
                    {
                        var requester = gathered.Requesters.GetValueOrDefault(item.SonarrId);

                        return new SeerrRequestDisplay(SeerrRequestLibrary.Tv,
                            item.SonarrId,
                            item.SeerrLatestRequestedUtc!.Value,
                            item.SeerrRequestCount!.Value,
                            requester?.DisplayName,
                            requester?.Id);
                    }));
        }
        finally
        {
            try
            {
                if (started && !completed && run is not null)
                {
                    var message = cancellationToken.IsCancellationRequested
                        ? "TV ranking was cancelled."
                        : "TV ranking failed; no partial snapshot was published.";

                    await store
                        .FailRunAsync(run with
                            {
                                Status = RankingRunStatus.Failed,
                                CompletedUtc = clock.UtcNow,
                                Failures = run
                                    .Failures
                                    .Append(new()
                                    {
                                        Source = phase,
                                        ErrorMessage = message,
                                        OccurredUtc = clock.UtcNow,
                                    })
                                    .ToArray(),
                            },
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
            finally
            {
                progress.Complete();
            }
        }
    }
}
