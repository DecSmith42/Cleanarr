namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed store for the versioned scoring policy and rule weights. Every save creates
///     a new, immutable policy version rather than mutating a prior one.
/// </summary>
public sealed class ScoringPolicyRepository(CleanarrDbContext db, IClock clock)
    : IScoringPolicyProvider, IScoringPolicyStore
{
    public async Task<ScoringPolicyContext> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var definition = await GetCurrentDefinitionAsync(cancellationToken)
            .ConfigureAwait(false);

        return definition.Policy;
    }

    public async Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default)
    {
        var entity = await db
            .ScoringPolicies
            .Include(p => p.RuleWeights)
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = CreateDefaultEntity(clock.UtcNow);
            db.ScoringPolicies.Add(entity);

            await db
                .SaveChangesAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return ToDefinition(entity);
    }

    public async Task<ScoringPolicyDefinition> SaveNewVersionAsync(
        ScoringPolicyContext policy,
        IReadOnlyList<ScoringRuleSetting> ruleSettings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(ruleSettings);

        var entity = new ScoringPolicyEntity
        {
            PostReleaseGracePeriodTicks = policy.PostReleaseGracePeriod.Ticks,
            WatchLookbackWindowTicks = policy.WatchLookbackWindow.Ticks,
            DataFreshnessThresholdTicks = policy.DataFreshnessThreshold.Ticks,
            RecentlyAddedGracePeriodTicks = policy.RecentlyAddedGracePeriod.Ticks,
            FreeSpaceBufferBytes = policy.FreeSpaceBufferBytes,
            ProtectRadarrListMovies = policy.ProtectRadarrListMovies,
            ProtectRecentlyRequestedMovies = policy.ProtectRecentlyRequestedMovies,
            RecentlyRequestedGracePeriodTicks = policy.RecentlyRequestedGracePeriod.Ticks,
            CreatedUtc = clock.UtcNow,
            RuleWeights = ruleSettings
                .Select(s => new ScoringRuleWeightEntity
                {
                    RuleId = s.RuleId,
                    Weight = s.Weight,
                    IsEnabled = s.IsEnabled,
                })
                .ToList(),
        };

        db.ScoringPolicies.Add(entity);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        return ToDefinition(entity);
    }

    private static ScoringPolicyEntity CreateDefaultEntity(DateTimeOffset createdUtc) =>
        new()
        {
            PostReleaseGracePeriodTicks = TimeSpan.FromDays(30)
                .Ticks,
            WatchLookbackWindowTicks = TimeSpan.FromDays(365)
                .Ticks,
            DataFreshnessThresholdTicks = TimeSpan.FromDays(7)
                .Ticks,
            RecentlyAddedGracePeriodTicks = TimeSpan.FromDays(30)
                .Ticks,
            FreeSpaceBufferBytes = 0,
            ProtectRadarrListMovies = true,
            ProtectRecentlyRequestedMovies = false,
            RecentlyRequestedGracePeriodTicks = TimeSpan.FromDays(90)
                .Ticks,
            CreatedUtc = createdUtc,
            RuleWeights =
            [
                CreateDefaultRuleWeight(ScoringRuleIds.CriticRating),
                CreateDefaultRuleWeight(ScoringRuleIds.AudienceRating),
                CreateDefaultRuleWeight(ScoringRuleIds.TimeSinceLastWatched),
                CreateDefaultRuleWeight(ScoringRuleIds.TotalPlays),
                CreateDefaultRuleWeight(ScoringRuleIds.DistinctViewers),
                CreateDefaultRuleWeight(ScoringRuleIds.TimeSinceAdded),
                CreateDefaultRuleWeight(ScoringRuleIds.StorageImpact),
            ],
        };

    private static ScoringRuleWeightEntity CreateDefaultRuleWeight(string ruleId) =>
        new()
        {
            RuleId = ruleId,
            Weight = 1d,
            IsEnabled = true,
        };

    private static ScoringPolicyDefinition ToDefinition(ScoringPolicyEntity entity) =>
        new()
        {
            Policy = new()
            {
                PolicyVersion = entity.Version,
                PostReleaseGracePeriod = TimeSpan.FromTicks(entity.PostReleaseGracePeriodTicks),
                WatchLookbackWindow = TimeSpan.FromTicks(entity.WatchLookbackWindowTicks),
                DataFreshnessThreshold = TimeSpan.FromTicks(entity.DataFreshnessThresholdTicks),
                RecentlyAddedGracePeriod = TimeSpan.FromTicks(entity.RecentlyAddedGracePeriodTicks),
                FreeSpaceBufferBytes = entity.FreeSpaceBufferBytes,
                ProtectRadarrListMovies = entity.ProtectRadarrListMovies,
                ProtectRecentlyRequestedMovies = entity.ProtectRecentlyRequestedMovies,
                RecentlyRequestedGracePeriod = TimeSpan.FromTicks(entity.RecentlyRequestedGracePeriodTicks),
            },
            RuleSettings = entity
                .RuleWeights
                .Select(w => new ScoringRuleSetting
                {
                    RuleId = w.RuleId,
                    Weight = w.Weight,
                    IsEnabled = w.IsEnabled,
                })
                .ToList(),
        };
}
