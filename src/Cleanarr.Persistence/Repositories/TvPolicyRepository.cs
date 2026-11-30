using Cleanarr.Application.Television;

namespace Cleanarr.Persistence.Repositories;

public sealed class TvPolicyRepository(IDbContextFactory<CleanarrDbContext> factory, IClock clock) : ITvPolicyStore
{
    public async Task<TvPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .Set<TvPolicyEntity>()
            .AsNoTracking()
            .Include(p => p.RuleWeights)
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (entity is not null)
            return ToSettings(entity);

        return await SaveNewVersionAsync(new(), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TvPolicySettings> SaveNewVersionAsync(
        TvPolicySettings policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        TvMapping
            .ToDomain(policy)
            .Validate();

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = new TvPolicyEntity
        {
            CreatedUtc = clock.UtcNow,
            ProtectContinuingSeries = policy.ProtectContinuingSeries,
            ProtectRecentlyRequestedSeries = policy.ProtectRecentlyRequestedSeries,
            RecentlyRequestedGracePeriodTicks = policy.RecentlyRequestedGracePeriod.Ticks,
            LatestAiringGracePeriodTicks = policy.LatestAiringGracePeriod.Ticks,
            RecentlyAddedGracePeriodTicks = policy.RecentlyAddedGracePeriod.Ticks,
            WatchLookbackWindowTicks = policy.WatchLookbackWindow.Ticks,
            DataFreshnessThresholdTicks = policy.DataFreshnessThreshold.Ticks,
            StorageMeasurementFreshnessThresholdTicks = policy.StorageMeasurementFreshnessThreshold.Ticks,
            FreeSpaceBufferBytes = policy.FreeSpaceBufferBytes,
            MinimumVoteCountForRatingConfidence = policy.MinimumVoteCountForRatingConfidence,
            EpisodePlaysNormalizationCap = policy.EpisodePlaysNormalizationCap,
            DistinctViewersNormalizationCap = policy.DistinctViewersNormalizationCap,
            NoPlaysNormalizedValue = policy.NoPlaysNormalizedValue,
            MaxTimeSinceLastWatchedForNormalizationTicks = policy.MaxTimeSinceLastWatchedForNormalization.Ticks,
            MaxTimeSinceAddedForNormalizationTicks = policy.MaxTimeSinceAddedForNormalization.Ticks,
            StorageImpactNormalizationCapBytes = policy.StorageImpactNormalizationCapBytes,
            RuleWeights = policy
                .RuleSettings
                .Select((r, position) => new TvRuleWeightEntity
                {
                    RuleId = r.RuleId,
                    DisplayName = r.DisplayName,
                    Position = position,
                    Weight = r.Weight,
                    IsEnabled = r.IsEnabled,
                })
                .ToList(),
        };

        db.Add(entity);

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        return ToSettings(entity);
    }

    private static TvPolicySettings ToSettings(TvPolicyEntity entity) =>
        new()
        {
            PolicyVersion = entity.Version,
            ProtectContinuingSeries = entity.ProtectContinuingSeries,
            ProtectRecentlyRequestedSeries = entity.ProtectRecentlyRequestedSeries,
            RecentlyRequestedGracePeriod = TimeSpan.FromTicks(entity.RecentlyRequestedGracePeriodTicks),
            LatestAiringGracePeriod = TimeSpan.FromTicks(entity.LatestAiringGracePeriodTicks),
            RecentlyAddedGracePeriod = TimeSpan.FromTicks(entity.RecentlyAddedGracePeriodTicks),
            WatchLookbackWindow = TimeSpan.FromTicks(entity.WatchLookbackWindowTicks),
            DataFreshnessThreshold = TimeSpan.FromTicks(entity.DataFreshnessThresholdTicks),
            StorageMeasurementFreshnessThreshold = TimeSpan.FromTicks(entity.StorageMeasurementFreshnessThresholdTicks),
            FreeSpaceBufferBytes = entity.FreeSpaceBufferBytes,
            MinimumVoteCountForRatingConfidence = entity.MinimumVoteCountForRatingConfidence,
            EpisodePlaysNormalizationCap = entity.EpisodePlaysNormalizationCap,
            DistinctViewersNormalizationCap = entity.DistinctViewersNormalizationCap,
            NoPlaysNormalizedValue = entity.NoPlaysNormalizedValue,
            MaxTimeSinceLastWatchedForNormalization =
                TimeSpan.FromTicks(entity.MaxTimeSinceLastWatchedForNormalizationTicks),
            MaxTimeSinceAddedForNormalization = TimeSpan.FromTicks(entity.MaxTimeSinceAddedForNormalizationTicks),
            StorageImpactNormalizationCapBytes = entity.StorageImpactNormalizationCapBytes,
            RuleSettings = entity
                .RuleWeights
                .OrderBy(r => r.Position)
                .Select(r => new TvRuleSetting(r.RuleId, r.DisplayName, r.Weight, r.IsEnabled))
                .ToList(),
        };
}
