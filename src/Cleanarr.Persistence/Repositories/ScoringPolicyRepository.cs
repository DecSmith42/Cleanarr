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

        ScoringPolicyDefinition.ValidateRuleSettings(ruleSettings);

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
            RequesterWatchMinimumRequestAgeTicks = policy.RequesterWatchMinimumRequestAge.Ticks,
            ClearSeerrRecordAfterDeletion = policy.ClearSeerrRecordAfterDeletion,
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
            RequesterWatchMinimumRequestAgeTicks = RequesterWatchLimits.DefaultMinimumRequestAge.Ticks,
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
                // Off by default (design 09 D5): it needs Seerr and user lists the admin may not have set up.
                CreateDefaultRuleWeight(ScoringRuleIds.RequesterUnwatched, false),
            ],
        };

    private static ScoringRuleWeightEntity CreateDefaultRuleWeight(string ruleId, bool isEnabled = true) =>
        new()
        {
            RuleId = ruleId,
            Weight = 1d,
            IsEnabled = isEnabled,
        };

    /// <summary>
    ///     Maps a stored version, normalising its rule rows per rule ID (README X7): the stored rows, unknown IDs
    ///     included, then each known rule with no stored row appended disabled with weight 1. Nothing is
    ///     written back and the version is unchanged, so a version stored before a rule existed scores exactly as before.
    ///     A definition naming an unknown rule ID, enabled or not, then fails its load-time check.
    /// </summary>
    private static ScoringPolicyDefinition ToDefinition(ScoringPolicyEntity entity)
    {
        var definition = new ScoringPolicyDefinition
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
                RequesterWatchMinimumRequestAge = TimeSpan.FromTicks(entity.RequesterWatchMinimumRequestAgeTicks),
                ClearSeerrRecordAfterDeletion = entity.ClearSeerrRecordAfterDeletion,
            },
            RuleSettings = NormalizeRuleSettings(entity.RuleWeights),
        };

        ScoringPolicyDefinition.ValidateRuleSettings(definition.RuleSettings);

        return definition;
    }

    private static List<ScoringRuleSetting> NormalizeRuleSettings(IEnumerable<ScoringRuleWeightEntity> stored)
    {
        var settings = stored
            .Select(w => new ScoringRuleSetting
            {
                RuleId = w.RuleId,
                Weight = w.Weight,
                IsEnabled = w.IsEnabled,
            })
            .ToList();

        var storedIds = settings
            .Select(s => s.RuleId)
            .ToHashSet(StringComparer.Ordinal);

        settings.AddRange(ScoringRuleIds
            .All
            .Where(id => !storedIds.Contains(id))
            .Select(id => new ScoringRuleSetting
            {
                RuleId = id,
                Weight = 1d,
                IsEnabled = false,
            }));

        return settings;
    }
}
