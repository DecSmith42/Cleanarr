using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

public static class TvSeasonMapping
{
    public static SeasonPolicy ToDomain(TvSeasonPolicySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new()
        {
            EnableSeasonCandidates = settings.EnableSeasonCandidates,
            ProtectSpecialsFromSeasonCleanup = settings.ProtectSpecialsFromSeasonCleanup,
            SeasonCandidatesInActiveSeries = settings.SeasonCandidatesInActiveSeries,
            SeasonEpisodePlaysNormalizationCap = settings.SeasonEpisodePlaysNormalizationCap,
            SeasonDistinctViewersNormalizationCap = settings.SeasonDistinctViewersNormalizationCap,
            SeasonStorageImpactNormalizationCapBytes = settings.SeasonStorageImpactNormalizationCapBytes,
            RuleSettings = settings
                .RuleSettings
                .Select(s => new SeriesRuleSetting(s.RuleId, s.Weight, s.IsEnabled))
                .ToArray(),
        };
    }

    public static TvSeasonRankingItem ToItem(SeasonEvaluation evaluation)
    {
        ArgumentNullException.ThrowIfNull(evaluation);

        var input = evaluation.Input;

        return new()
        {
            SonarrId = input.Key.SonarrSeriesId,
            SeriesTvdbId = input.Key.SeriesTvdbId,
            SeasonNumber = input.Key.SeasonNumber,
            StoredFileCount = input.StoredFileCount,
            StoredEpisodeCount = input.StoredEpisodeCount,
            StoredBytes = input.StoredBytes,
            LatestAiredUtc = input.LatestAiredUtc(evaluation.EvaluatedUtc),
            LatestAddedUtc = input.EffectiveAddedUtc,
            EpisodePlays = input.Watch?.EpisodePlays,
            DistinctViewers = input.Watch?.DistinctViewers,
            LastWatchedUtc = input.Watch?.LastWatchedUtc,
            WatchWindowStartUtc = input.Watch?.WindowStartUtc,
            PolicyVersion = evaluation.PolicyVersion,
            EvaluatedUtc = evaluation.EvaluatedUtc,
            IsEligible = evaluation.IsEligible,
            IsProtected = evaluation.IsProtected,
            TotalScore = evaluation.TotalScore,
            EligibilityFindings = Findings(evaluation.EligibilityFindings),
            ProtectionFindings = Findings(evaluation.ProtectionFindings),
            ScoringFindings = Findings(evaluation.ScoringFindings),
            Contributions = evaluation
                .Contributions
                .Select(c => new TvScoreContribution(c.RuleId,
                    c.DisplayName,
                    c.NormalizedValue,
                    c.Weight,
                    c.WeightedContribution,
                    c.Explanation))
                .ToArray(),
            Files = input
                .OwnedFiles
                .DistinctBy(f => f.FileId)
                .OrderBy(f => f.FileId)
                .Select(f => new TvSeasonFile(f.FileId, f.SizeBytes))
                .ToArray(),
            Episodes = input
                .Episodes
                .OrderBy(e => e.EpisodeId)
                .Select(e => new TvSeasonEpisode(e.EpisodeId, e.FileId))
                .ToArray(),
        };
    }

    private static TvFinding[] Findings(IEnumerable<SeriesFinding> findings) =>
        findings
            .Select(f => new TvFinding(f.Code, f.Message))
            .ToArray();
}
