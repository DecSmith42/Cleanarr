using System.Globalization;

namespace Cleanarr.E2EHost.Scenarios;

/// <summary>
///     Seeds scenario state through Cleanarr's application and persistence interfaces only (scoring
///     policy, protection rules, and ranking runs/snapshots) - never through direct SQL. Most scenarios
///     simply run the real <see cref="IRankingWorkflow" /> against the scenario's fake integration clients;
///     <see cref="SeedProtectedIncompleteAsync" /> builds ranking snapshots directly through the same
///     eligibility/protection/scoring evaluators the workflow itself uses, because Radarr-sourced ranking
///     candidates are always assigned a confirmed cross-service identity by
///     <c>RankingInputGatherer</c> (Radarr owns primary identity directly), so an ambiguous/low-confidence
///     correlation can never occur there in production. Building it directly is the only way to
///     demonstrate that state realistically.
/// </summary>
internal static class ScenarioSeeder
{
    /// <summary>Persists a new immutable scoring-policy version with the supplied grace/lookback/buffer values.</summary>
    public static async Task SeedScoringPolicyAsync(
        IServiceProvider services,
        TimeSpan postReleaseGracePeriod,
        TimeSpan recentlyAddedGracePeriod,
        TimeSpan dataFreshnessThreshold,
        long freeSpaceBufferBytes,
        CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<IRankingSettingsService>();

        var current = await settingsService
            .GetScoringPolicyAsync(cancellationToken)
            .ConfigureAwait(false);

        var update = new ScoringPolicyUpdate
        {
            PostReleaseGracePeriod = postReleaseGracePeriod,
            RecentlyAddedGracePeriod = recentlyAddedGracePeriod,
            DataFreshnessThreshold = dataFreshnessThreshold,
            WatchLookbackWindow = current.Policy.WatchLookbackWindow,
            FreeSpaceBufferBytes = freeSpaceBufferBytes,
            ProtectRadarrListMovies = current.Policy.ProtectRadarrListMovies,
            ProtectRecentlyRequestedMovies = current.Policy.ProtectRecentlyRequestedMovies,
            RecentlyRequestedGracePeriod = current.Policy.RecentlyRequestedGracePeriod,
            RuleSettings = current.RuleSettings,
        };

        await settingsService
            .SaveScoringPolicyAsync(update, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Adds one active protection rule through <see cref="IProtectionRuleStore" />.</summary>
    public static async Task AddProtectionRuleAsync(
        IServiceProvider services,
        ProtectionReason reason,
        string externalId,
        string displayLabel,
        string? role,
        CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IProtectionRuleStore>();

        await store
            .AddOrUpdateAsync(new()
                {
                    Id = Guid.Empty,
                    Reason = reason,
                    ExternalId = externalId,
                    DisplayLabel = displayLabel,
                    Role = role,
                    IsActive = true,
                    CreatedUtc = DateTimeOffset.UnixEpoch,
                    UpdatedUtc = DateTimeOffset.UnixEpoch,
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Runs the real, production <see cref="IRankingWorkflow" /> against the scenario's fake integration clients.</summary>
    public static async Task RunRankingWorkflowAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<IRankingWorkflow>();

        await workflow
            .RunAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Builds and persists the <c>ProtectedIncomplete</c> scenario's ranking snapshots directly through
    ///     <see cref="IEligibilityEvaluator" />, <see cref="IMovieProtectionEvaluator" />, and
    ///     <see cref="IScoreAggregator" /> - the same evaluators <see cref="RankingWorkflow" /> itself calls -
    ///     so every finding is genuine evaluator output, not a hand-authored string. A manual protection
    ///     rule is seeded first through <see cref="IProtectionRuleStore" /> so one candidate is protected by
    ///     a configured rule rather than only by a grace period.
    /// </summary>
    public static async Task SeedProtectedIncompleteAsync(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        const int manuallyProtectedTmdbId = 300_007;

        await AddProtectionRuleAsync(services,
                ProtectionReason.Manual,
                manuallyProtectedTmdbId.ToString(CultureInfo.InvariantCulture),
                "Manually protected synthetic title",
                null,
                cancellationToken)
            .ConfigureAwait(false);

        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;

        var clock = sp.GetRequiredService<IClock>();
        var policyStore = sp.GetRequiredService<IScoringPolicyStore>();
        var protectionRuleStore = sp.GetRequiredService<IProtectionRuleStore>();
        var eligibilityEvaluator = sp.GetRequiredService<IEligibilityEvaluator>();
        var protectionEvaluator = sp.GetRequiredService<IMovieProtectionEvaluator>();
        var scoreAggregator = sp.GetRequiredService<IScoreAggregator>();
        var runStore = sp.GetRequiredService<IRankingRunStore>();
        var snapshotStore = sp.GetRequiredService<IRankingSnapshotStore>();
        var recommendationWorkflow = sp.GetRequiredService<IStorageRecommendationWorkflow>();
        var measurementProvider = sp.GetRequiredService<IStorageMeasurementProvider>();

        var asOfUtc = clock.UtcNow;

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

        var activeRules = await protectionRuleStore
            .GetActiveRulesAsync(cancellationToken)
            .ConfigureAwait(false);

        var protectionPolicy = BuildProtectionPolicy(activeRules);

        var longAgo = asOfUtc - policy.PostReleaseGracePeriod - TimeSpan.FromDays(400);

        var candidates = new List<(MovieIdentityCorrelation Correlation, MovieScoringInput Input)>
        {
            BuildCandidate( // 1. Released, eligible, unprotected, scored - the healthy baseline.
                300_001,
                longAgo,
                longAgo,
                true,
                FreshWatch(asOfUtc, policy, 6, 3, asOfUtc.AddDays(-20)),
                CorrelationConfidence.Confirmed),
            BuildCandidate( // 2. Protected: still within the post-release grace period.
                300_002,
                asOfUtc - policy.PostReleaseGracePeriod / 2,
                longAgo,
                true,
                FreshWatch(asOfUtc, policy, 0, 0, null),
                CorrelationConfidence.Confirmed),
            BuildCandidate( // 3. Ineligible: no file to reclaim.
                300_003,
                longAgo,
                longAgo,
                false,
                FreshWatch(asOfUtc, policy, 1, 1, asOfUtc.AddDays(-5)),
                CorrelationConfidence.Confirmed),
            BuildCandidate( // 4. Protected: identity only resolved through a low-confidence title/year fallback match.
                300_004,
                longAgo,
                longAgo,
                true,
                FreshWatch(asOfUtc, policy, 2, 2, asOfUtc.AddDays(-40)),
                CorrelationConfidence.LowConfidenceFallback),
            BuildCandidate( // 5. Protected: watch activity data is stale (older than the configured freshness threshold).
                300_005,
                longAgo,
                longAgo,
                true,
                new(3,
                    2,
                    asOfUtc - policy.DataFreshnessThreshold - TimeSpan.FromDays(10),
                    asOfUtc - policy.WatchLookbackWindow,
                    asOfUtc,
                    asOfUtc - policy.DataFreshnessThreshold - TimeSpan.FromDays(10)),
                CorrelationConfidence.Confirmed),
            BuildCandidate( // 6. Protected: watch activity data is entirely unavailable.
                300_006,
                longAgo,
                longAgo,
                true,
                null,
                CorrelationConfidence.Confirmed),
            BuildCandidate( // 7. Protected: an operator manually protected this title via a configured rule.
                manuallyProtectedTmdbId,
                longAgo,
                longAgo,
                true,
                FreshWatch(asOfUtc, policy, 4, 2, asOfUtc.AddDays(-90)),
                CorrelationConfidence.Confirmed),
        };

        var runId = await runStore
            .StartRunAsync(policy.PolicyVersion, asOfUtc, cancellationToken)
            .ConfigureAwait(false);

        var snapshots = candidates
            .Select(candidate => BuildSnapshot(runId,
                candidate.Correlation,
                candidate.Input,
                policy,
                protectionPolicy,
                enabledRuleWeights,
                eligibilityEvaluator,
                protectionEvaluator,
                scoreAggregator,
                asOfUtc))
            .ToList();

        await snapshotStore
            .SaveAsync(runId, snapshots, cancellationToken)
            .ConfigureAwait(false);

        var measurement = await measurementProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var outcome = await recommendationWorkflow
            .RecommendAsync(cancellationToken)
            .ConfigureAwait(false);

        await runStore
            .CompleteRunAsync(runId,
                clock.UtcNow,
                measurement?.FreeBytes,
                measurement?.TotalBytes,
                measurement?.AsOfUtc,
                outcome.Recommendations?.Items.Count,
                outcome.Recommendations is { Items.Count: > 0 } set
                    ? set.Items[^1].CumulativeReclaimedBytes
                    : null,
                [],
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static (MovieIdentityCorrelation Correlation, MovieScoringInput Input) BuildCandidate(
        int tmdbId,
        DateTimeOffset releaseUtc,
        DateTimeOffset addedUtc,
        bool hasFile,
        MovieWatchAggregate? watch,
        CorrelationConfidence confidence)
    {
        var identity = new MovieIdentity
        {
            TmdbId = tmdbId,
        };

        var input = new MovieScoringInput
        {
            Identity = identity,
            Release = new()
            {
                DigitalReleaseUtc = releaseUtc,
            },
            File = new()
            {
                HasFile = hasFile,
                FileSizeBytes = hasFile
                    ? 6_500_000_000
                    : null,
                AddedUtc = addedUtc,
            },
            Watch = watch,
            Ratings = new()
            {
                Critic = new(62m, RatingScale.ZeroToHundred, 300, releaseUtc),
                Audience = new(6.4m, RatingScale.ZeroToTen, 300, releaseUtc),
            },
            Credits = new()
            {
                People = [],
                ProductionCompanyTmdbIds = [],
            },
            RadarrTagIds = [],
        };

        var source = new SourceMovieReference
        {
            Source = MovieSource.Radarr,
            SourceId = tmdbId.ToString(CultureInfo.InvariantCulture),
        };

        var correlation = MovieIdentityCorrelation.Resolved(source, identity, confidence, releaseUtc);

        return (correlation, input);
    }

    private static MovieWatchAggregate FreshWatch(
        DateTimeOffset asOfUtc,
        ScoringPolicyContext policy,
        int plays,
        int viewers,
        DateTimeOffset? lastWatchedUtc) =>
        new(plays, viewers, lastWatchedUtc, asOfUtc - policy.WatchLookbackWindow, asOfUtc, asOfUtc);

    private static RankingSnapshot BuildSnapshot(
        Guid runId,
        MovieIdentityCorrelation correlation,
        MovieScoringInput input,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        IReadOnlyList<ScoringRuleWeight> enabledRuleWeights,
        IEligibilityEvaluator eligibilityEvaluator,
        IMovieProtectionEvaluator protectionEvaluator,
        IScoreAggregator scoreAggregator,
        DateTimeOffset asOfUtc)
    {
        var eligibility = eligibilityEvaluator.Evaluate(input, asOfUtc);
        var protection = protectionEvaluator.Evaluate(correlation, input, policy, protectionPolicy, asOfUtc);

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
            Eligibility = eligibility,
            Protection = protection,
            Score = score,
            ReclaimableBytes = input.File.HasFile
                ? input.File.FileSizeBytes
                : null,
            LastWatchedUtc = input.Watch?.LastWatchedUtc,
            DistinctViewersInLookback = input.Watch?.DistinctViewersInLookback,
            SourceDataTimestamps = new Dictionary<string, DateTimeOffset?>
            {
                ["Radarr"] = asOfUtc,
                ["Tautulli"] = input.Watch is null
                    ? null
                    : asOfUtc,
                ["Tmdb"] = asOfUtc,
            },
            PolicyVersion = policy.PolicyVersion,
            CalculatedAtUtc = asOfUtc,
        };
    }

    private static ProtectionPolicy BuildProtectionPolicy(IReadOnlyList<ProtectionRuleDefinition> rules)
    {
        var manuallyProtected = new List<int>();

        foreach (var rule in rules)
            if (rule.Reason == ProtectionReason.Manual &&
                int.TryParse(rule.ExternalId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tmdbId))
                manuallyProtected.Add(tmdbId);

        return new()
        {
            ManuallyProtectedMovieTmdbIds = manuallyProtected,
        };
    }
}
