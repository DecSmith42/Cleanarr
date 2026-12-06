using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public static class TvMapping
{
    public static SeriesPolicy ToDomain(TvPolicySettings settings) =>
        new()
        {
            PolicyVersion = settings.PolicyVersion,
            ProtectContinuingSeries = settings.ProtectContinuingSeries,
            ProtectRecentlyRequestedSeries = settings.ProtectRecentlyRequestedSeries,
            RecentlyRequestedGracePeriod = settings.RecentlyRequestedGracePeriod,
            RequesterWatchMinimumRequestAge = settings.RequesterWatchMinimumRequestAge,
            ClearSeerrRecordAfterDeletion = settings.ClearSeerrRecordAfterDeletion,
            LatestAiringGracePeriod = settings.LatestAiringGracePeriod,
            RecentlyAddedGracePeriod = settings.RecentlyAddedGracePeriod,
            WatchLookbackWindow = settings.WatchLookbackWindow,
            DataFreshnessThreshold = settings.DataFreshnessThreshold,
            StorageMeasurementFreshnessThreshold = settings.StorageMeasurementFreshnessThreshold,
            FreeSpaceBufferBytes = settings.FreeSpaceBufferBytes,
            MinimumVoteCountForRatingConfidence = settings.MinimumVoteCountForRatingConfidence,
            EpisodePlaysNormalizationCap = settings.EpisodePlaysNormalizationCap,
            DistinctViewersNormalizationCap = settings.DistinctViewersNormalizationCap,
            NoPlaysNormalizedValue = settings.NoPlaysNormalizedValue,
            MaxTimeSinceLastWatchedForNormalization = settings.MaxTimeSinceLastWatchedForNormalization,
            MaxTimeSinceAddedForNormalization = settings.MaxTimeSinceAddedForNormalization,
            StorageImpactNormalizationCapBytes = settings.StorageImpactNormalizationCapBytes,
            RuleSettings = settings
                .RuleSettings
                .Select(s => new SeriesRuleSetting(s.RuleId, s.Weight, s.IsEnabled))
                .ToArray(),
            Season = TvSeasonMapping.ToDomain(settings.Season),
        };

    public static SeriesProtectionRule ToDomain(TvProtectionRule rule) =>
        new(rule.Id,
            (SeriesProtectionKind)rule.Kind,
            rule.ExternalId,
            rule.Role is { } role
                ? (SeriesCreditRole)role
                : null,
            rule.DisplayLabel,
            rule.SeasonNumber);

    public static TvRankingItem ToItem(SeriesEvaluation evaluation)
    {
        var input = evaluation.Input;

        return new()
        {
            SonarrId = input.Identity.SonarrId,
            TvdbId = input.Identity.TvdbId,
            TmdbId = input.Identity.TmdbId,
            ImdbId = input.Identity.ImdbId,
            Title = input.Title,
            Year = input.Year,
            Lifecycle = input.Lifecycle.ToString(),
            InventoryComplete = input.InventoryComplete,
            StoredFileCount = input
                .Files
                .DistinctBy(f => f.FileId)
                .Count(),
            StoredEpisodeCount = input.StoredEpisodeCount,
            StoredBytes = input.StoredBytes,
            LatestAiredUtc = input.LatestAiredUtc(evaluation.EvaluatedUtc),
            LatestAddedUtc = input.EffectiveAddedUtc,
            EpisodePlays = input.Watch?.EpisodePlays,
            DistinctViewers = input.Watch?.DistinctViewers,
            LastWatchedUtc = input.Watch?.LastWatchedUtc,
            AudienceRating = input.AudienceRating,
            AudienceVotes = input.AudienceVotes,
            PolicyVersion = evaluation.PolicyVersion,
            EvaluatedUtc = evaluation.EvaluatedUtc,
            InventoryAsOfUtc = input.InventoryAsOfUtc,
            MetadataAsOfUtc = input.MetadataAsOfUtc,
            WatchAsOfUtc = input.Watch?.AsOfUtc,
            WatchWindowStartUtc = input.Watch?.WindowStartUtc,
            SeerrRequestCount = input.Requests?.RequestCount,
            SeerrLatestRequestedUtc = input.Requests?.LatestRequestedUtc,
            SeerrAsOfUtc = input.Requests?.AsOfUtc,
            IsEligible = evaluation.IsEligible,
            IsProtected = evaluation.IsProtected,
            TotalScore = evaluation.TotalScore,
            EligibilityFindings = evaluation
                .EligibilityFindings
                .Select(f => new TvFinding(f.Code, f.Message))
                .ToArray(),
            ProtectionFindings = evaluation
                .ProtectionFindings
                .Select(f => new TvFinding(f.Code, f.Message))
                .ToArray(),
            ScoringFindings = evaluation
                .ScoringFindings
                .Select(f => new TvFinding(f.Code, f.Message))
                .ToArray(),
            Contributions = evaluation
                .Contributions
                .Select(c => new TvScoreContribution(c.RuleId,
                    c.DisplayName,
                    c.NormalizedValue,
                    c.Weight,
                    c.WeightedContribution,
                    c.Explanation))
                .ToArray(),
            Credits = input
                .Credits
                .Select(c => new TvPersonCredit(c.PersonId, c.Name, (TvCreditRole)c.Role))
                .ToArray(),
        };
    }
}
