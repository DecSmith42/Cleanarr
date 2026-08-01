using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public sealed class TvRankingWorkflow(
    ITvPolicyStore policies,
    ITvProtectionStore protections,
    ITvRankingInputGatherer gatherer,
    ITvRankingStore store,
    ITvRankingProgressReporter progress,
    IClock clock,
    ITvStorageRecommendationWorkflow recommendations
) : ITvRankingWorkflow
{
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

            foreach (var input in gathered.Inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();

                progress.Report(TvRankingProgressPhase.EvaluatingAndScoring,
                    "Evaluating and scoring series",
                    snapshots.Count + 1,
                    gathered.Inputs.Count);

                snapshots.Add(TvMapping.ToItem(evaluator.Evaluate(input, policy, rules, now)));
            }

            phase = "Storage";

            var preview = await recommendations
                .RecommendAsync(snapshots, settings, cancellationToken)
                .ConfigureAwait(false);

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
                    cancellationToken)
                .ConfigureAwait(false);

            completed = true;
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
