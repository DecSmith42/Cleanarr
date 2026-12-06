using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;

namespace Cleanarr.Persistence.Repositories;

public sealed class TvPolicyRepository(IDbContextFactory<CleanarrDbContext> factory, IClock clock) : ITvPolicyStore
{
    public async Task<TvPolicySettings> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        // The weights are loaded by the version found here, never by re-running "the latest version": a version saved
        // between the queries must not leave this one with no season rows, which would load as every rule disabled.
        var entity = await db
            .Set<TvPolicyEntity>()
            .AsNoTracking()
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (entity is not null)
        {
            entity.RuleWeights = await db
                .Set<TvRuleWeightEntity>()
                .AsNoTracking()
                .Where(w => w.PolicyVersion == entity.Version)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            entity.SeasonRuleWeights = await db
                .Set<TvSeasonRuleWeightEntity>()
                .AsNoTracking()
                .Where(w => w.PolicyVersion == entity.Version)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return ToSettings(entity);
        }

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
            RequesterWatchMinimumRequestAgeTicks = policy.RequesterWatchMinimumRequestAge.Ticks,
            ClearSeerrRecordAfterDeletion = policy.ClearSeerrRecordAfterDeletion,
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
            EnableSeasonCandidates = policy.Season.EnableSeasonCandidates,
            ProtectSpecialsFromSeasonCleanup = policy.Season.ProtectSpecialsFromSeasonCleanup,
            SeasonCandidatesInActiveSeries = policy.Season.SeasonCandidatesInActiveSeries,
            SeasonEpisodePlaysNormalizationCap = policy.Season.SeasonEpisodePlaysNormalizationCap,
            SeasonDistinctViewersNormalizationCap = policy.Season.SeasonDistinctViewersNormalizationCap,
            SeasonStorageImpactNormalizationCapBytes = policy.Season.SeasonStorageImpactNormalizationCapBytes,
            SeasonRuleWeights = policy
                .Season
                .RuleSettings
                .Select((r, position) => new TvSeasonRuleWeightEntity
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
            RequesterWatchMinimumRequestAge = TimeSpan.FromTicks(entity.RequesterWatchMinimumRequestAgeTicks),
            ClearSeerrRecordAfterDeletion = entity.ClearSeerrRecordAfterDeletion,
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
            RuleSettings = SeriesRuleSettings(entity.RuleWeights),
            Season = new()
            {
                EnableSeasonCandidates = entity.EnableSeasonCandidates,
                ProtectSpecialsFromSeasonCleanup = entity.ProtectSpecialsFromSeasonCleanup,
                SeasonCandidatesInActiveSeries = entity.SeasonCandidatesInActiveSeries,
                SeasonEpisodePlaysNormalizationCap = entity.SeasonEpisodePlaysNormalizationCap,
                SeasonDistinctViewersNormalizationCap = entity.SeasonDistinctViewersNormalizationCap,
                SeasonStorageImpactNormalizationCapBytes = entity.SeasonStorageImpactNormalizationCapBytes,
                RuleSettings = SeasonRuleSettings(entity.SeasonRuleWeights),
            },
        };

    /// <summary>
    ///     Normalizes stored series rule rows per rule ID (README X7), exactly as <see cref="SeasonRuleSettings" /> does
    ///     season rows: the stored rows in their stored order, unknown IDs included so that validation fails closed, then
    ///     each known series rule with no stored row, appended disabled with weight 1 and its default display name.
    ///     Nothing is written back and the version is unchanged, so a version stored before the requester rule existed
    ///     loads with it disabled and scores exactly as before.
    /// </summary>
    private static List<TvRuleSetting> SeriesRuleSettings(IEnumerable<TvRuleWeightEntity> stored)
    {
        var settings = stored
            .OrderBy(r => r.Position)
            .Select(r => new TvRuleSetting(r.RuleId, r.DisplayName, r.Weight, r.IsEnabled))
            .ToList();

        var storedIds = settings
            .Select(s => s.RuleId)
            .ToHashSet(StringComparer.Ordinal);

        settings.AddRange(SeriesRuleIds
            .All
            .Where(id => !storedIds.Contains(id))
            .Select(id => new TvRuleSetting(id, TvPolicySettings.DefaultDisplayNames[id], 1, false)));

        return settings;
    }

    /// <summary>
    ///     Normalizes stored season rule rows per rule ID (README X7): the stored rows in their stored order, unknown IDs
    ///     included so that validation fails closed, then each known season rule with no stored row, appended disabled
    ///     with weight 1 and its default display name. Nothing is written back and the version is unchanged, so a
    ///     version stored before season ranking existed loads with every season rule disabled.
    /// </summary>
    private static List<TvRuleSetting> SeasonRuleSettings(IEnumerable<TvSeasonRuleWeightEntity> stored)
    {
        var settings = stored
            .OrderBy(r => r.Position)
            .Select(r => new TvRuleSetting(r.RuleId, r.DisplayName, r.Weight, r.IsEnabled))
            .ToList();

        var storedIds = settings
            .Select(s => s.RuleId)
            .ToHashSet(StringComparer.Ordinal);

        settings.AddRange(SeasonRuleIds
            .All
            .Where(id => !storedIds.Contains(id))
            .Select(id => new TvRuleSetting(id, TvSeasonPolicySettings.DefaultDisplayNames[id], 1, false)));

        return settings;
    }
}
