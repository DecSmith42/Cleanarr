namespace Cleanarr.Domain.Television;

public sealed class SeriesEligibilityEvaluator
{
    public IReadOnlyList<SeriesFinding> Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var findings = input.SourceFindings.ToList();

        if (!input.InventoryComplete)
            findings.Add(new(SeriesFindingCodes.InventoryIncomplete, "The whole-series episode and file inventory is incomplete."));

        if (!input.IdentityResolved)
            findings.Add(new(SeriesFindingCodes.IdentityUnresolved, "Stable TV identity could not be resolved unambiguously."));

        if (input.Identity.SonarrId <= 0)
            findings.Add(new(SeriesFindingCodes.IdentityInvalid, "The local Sonarr series identity is invalid."));

        if (input.Lifecycle is not (SeriesLifecycle.Ended or SeriesLifecycle.Continuing))
            findings.Add(new(SeriesFindingCodes.LifecycleUnknown,
                "Series lifecycle does not establish an aired, active library series."));

        if (input.InventoryAsOfUtc > now || now - input.InventoryAsOfUtc > policy.DataFreshnessThreshold)
            findings.Add(new(SeriesFindingCodes.InventoryStale, "The Sonarr inventory is stale or future-dated."));

        if (input.Files.Count == 0 ||
            input.Files.Any(f => f.FileId <= 0 || f.SizeBytes < 0) ||
            input
                .Files
                .GroupBy(f => f.FileId)
                .Any(g => g
                              .Distinct()
                              .Count() >
                          1) ||
            input.StoredBytes <= 0)
            findings.Add(new(SeriesFindingCodes.StorageUnknown, "Known positive whole-series reclaimable bytes are required."));

        if (input.Episodes.Count == 0 ||
            input.Episodes.Any(e => e.AirDateUtc is null) ||
            input.LatestAiredUtc(now) is null)
            findings.Add(new(SeriesFindingCodes.AiringUnknown,
                "Latest aired episode time cannot be established from complete episode data."));

        if (input.Episodes.Any(e => e.FileId is > 0 && e.AirDateUtc > now))
            findings.Add(new(SeriesFindingCodes.AiringFuture, "A stored episode has a future airing timestamp."));

        if (input.EffectiveAddedUtc is null || input.EffectiveAddedUtc > now)
            findings.Add(new(SeriesFindingCodes.AdditionUnknown,
                "Series-added and every stored file's addition time must be known and not future-dated."));

        if (policy.ProtectRecentlyRequestedSeries)
        {
            // Never use a "watch-" code here: deletion recomputes these live rather than carrying them forward.
            if (input.Requests is not { } requests ||
                requests.AsOfUtc > now ||
                now - requests.AsOfUtc > policy.DataFreshnessThreshold)
                findings.Add(new(SeriesFindingCodes.RequestsUnavailable,
                    "Seerr request history is unavailable, incomplete, or stale."));

            if (input.RequestIdentityConflict)
                findings.Add(new(SeriesFindingCodes.RequestsIdentityConflict,
                    "A Seerr request's TVDb and TMDb TV identities point at different series."));
        }

        return findings
            .Distinct()
            .ToArray();
    }
}

public sealed class SeriesProtectionEvaluator
{
    public IReadOnlyList<SeriesFinding> Evaluate(
        SeriesScoringInput input,
        SeriesPolicy policy,
        IReadOnlyList<SeriesProtectionRule> rules,
        DateTimeOffset now)
    {
        List<SeriesFinding> findings = [];

        if (policy.ProtectContinuingSeries && input.Lifecycle == SeriesLifecycle.Continuing)
            findings.Add(new(SeriesFindingCodes.ContinuingSeries, "Continuing series are protected by this TV policy."));

        if (input.LatestAiredUtc(now) is { } aired && now - aired < policy.LatestAiringGracePeriod)
            findings.Add(new(SeriesFindingCodes.LatestAiringGrace, "A recently aired episode protects the entire series."));

        if (input.EffectiveAddedUtc is { } added && now - added < policy.RecentlyAddedGracePeriod)
            findings.Add(new(SeriesFindingCodes.LatestAdditionGrace,
                "A recent series or episode-file addition protects the entire series."));

        // A stale or future-dated summary gives only the requests-unavailable eligibility finding.
        if (policy.ProtectRecentlyRequestedSeries &&
            input.Requests is { LatestRequestedUtc: { } requested } requests &&
            requests.AsOfUtc <= now &&
            now - requests.AsOfUtc <= policy.DataFreshnessThreshold)
        {
            if (requested > now)
            {
                findings.Add(new(SeriesFindingCodes.RecentlyRequested,
                    "Requested in Seerr with a future-dated request; protected until it can be verified."));
            }
            else
            {
                var windowEndsUtc = requested + policy.RecentlyRequestedGracePeriod;

                if (now < windowEndsUtc)
                    findings.Add(new(SeriesFindingCodes.RecentlyRequested,
                        $"Requested in Seerr on {requested:yyyy-MM-dd}; protected until {windowEndsUtc:yyyy-MM-dd} " +
                        $"({policy.RecentlyRequestedGracePeriod.TotalDays:0}-day request window)."));
            }
        }

        foreach (var rule in rules)
        {
            var matches = rule.Kind switch
            {
                SeriesProtectionKind.Series => input.Identity.TvdbId == rule.ExternalId,
                SeriesProtectionKind.Manual => input.Identity.SonarrId == rule.ExternalId,
                SeriesProtectionKind.Person => input.Credits.Any(c =>
                    c.PersonId == rule.ExternalId && c.Role == rule.Role),
                SeriesProtectionKind.Company => input.Companies.Any(c => c.CompanyId == rule.ExternalId),
                SeriesProtectionKind.SonarrTag => input.Tags.Contains(rule.ExternalId),
                // Any protected season of the series blocks whole-series deletion, which would delete it.
                SeriesProtectionKind.Season => input.Identity.TvdbId is > 0 && input.Identity.TvdbId == rule.ExternalId,
                _ => false,
            };

            if (matches)
                findings.Add(new(SeriesFindingCodes.ProtectedBy(rule.Kind),
                    rule.Kind == SeriesProtectionKind.Season
                        ? $"A protected season blocks whole-series deletion: {rule.Label}"
                        : rule.Label));
        }

        return findings;
    }
}

public interface ISeriesScoringRule
{
    string RuleId { get; }

    string DisplayName { get; }

    ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now);
}

public abstract class SeriesScoringRule : ISeriesScoringRule
{
    public abstract string RuleId { get; }

    public abstract string DisplayName { get; }

    public abstract ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now);

    protected ScoreContribution Contribution(double value, string explanation) =>
        new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = Math.Clamp(value, 0, 1),
            Weight = 1,
            Explanation = explanation,
        };

    protected static SeriesWatchAggregate Watch(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var watch = input.Watch;

        if (watch is null ||
            watch.AsOfUtc > now ||
            now - watch.AsOfUtc > policy.DataFreshnessThreshold ||
            watch.WindowStartUtc > now - policy.WatchLookbackWindow ||
            watch.EpisodePlays < 0 ||
            watch.DistinctViewers < 0 ||
            watch.DistinctViewers > watch.EpisodePlays ||
            watch.EpisodePlays == 0 != watch.LastWatchedUtc is null ||
            watch.LastWatchedUtc > now ||
            watch.LastWatchedUtc < watch.WindowStartUtc)
            throw new InvalidOperationException(
                "Complete, fresh, consistently correlated episode activity is unavailable.");

        return watch;
    }
}

public sealed class SeriesAudienceRatingRule : SeriesScoringRule
{
    public override string RuleId => SeriesRuleIds.AudienceRating;

    public override string DisplayName => "Audience rating";

    public override ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        if (!input.MetadataComplete ||
            input.MetadataAsOfUtc is not { } fetched ||
            fetched > now ||
            now - fetched > policy.DataFreshnessThreshold ||
            input.AudienceRating is not { } rating ||
            !double.IsFinite(rating) ||
            rating is < 0 or > 10 ||
            input.AudienceVotes is not >= 0)
            throw new InvalidOperationException("Fresh TV audience metadata is unavailable.");

        var confidence = Math.Min(1, (double)input.AudienceVotes.Value / policy.MinimumVoteCountForRatingConfidence);

        return Contribution((1 - rating / 10) * confidence,
            $"Audience rating {rating:0.##}/10 from {input.AudienceVotes} votes; confidence {confidence:P0}.");
    }
}

public sealed class SeriesEpisodePlaysRule : SeriesScoringRule
{
    public override string RuleId => SeriesRuleIds.EpisodePlays;

    public override string DisplayName => "Episode plays";

    public override ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var watch = Watch(input, policy, now);

        return Contribution(1 - Math.Min(1, (double)watch.EpisodePlays / policy.EpisodePlaysNormalizationCap),
            $"{watch.EpisodePlays} episode plays in lookback; cap {policy.EpisodePlaysNormalizationCap}.");
    }
}

public sealed class SeriesDistinctViewersRule : SeriesScoringRule
{
    public override string RuleId => SeriesRuleIds.DistinctViewers;

    public override string DisplayName => "Distinct viewers";

    public override ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var watch = Watch(input, policy, now);

        return Contribution(1 - Math.Min(1, (double)watch.DistinctViewers / policy.DistinctViewersNormalizationCap),
            $"{watch.DistinctViewers} distinct whole-series viewers; cap {policy.DistinctViewersNormalizationCap}.");
    }
}

public sealed class SeriesWatchRecencyRule : SeriesScoringRule
{
    public override string RuleId => SeriesRuleIds.WatchRecency;

    public override string DisplayName => "Watch recency";

    public override ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var watch = Watch(input, policy, now);

        return watch.LastWatchedUtc is { } last
            ? Contribution((now - last).TotalSeconds / policy.MaxTimeSinceLastWatchedForNormalization.TotalSeconds,
                $"Last episode activity {(now - last).TotalDays:0.#} days ago.")
            : Contribution(policy.NoPlaysNormalizedValue, "No plays in lookback; configured no-plays pressure.");
    }
}

public sealed class SeriesTimeSinceAddedRule : SeriesScoringRule
{
    public override string RuleId => SeriesRuleIds.TimeSinceAdded;

    public override string DisplayName => "Time since latest addition";

    public override ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        if (input.EffectiveAddedUtc is not { } added || added > now)
            throw new InvalidOperationException(
                "The latest series/file addition timestamp is unavailable or future-dated.");

        return Contribution((now - added).TotalSeconds / policy.MaxTimeSinceAddedForNormalization.TotalSeconds,
            $"Latest series/file addition {(now - added).TotalDays:0.#} days ago.");
    }
}

public sealed class SeriesStorageImpactRule : SeriesScoringRule
{
    public override string RuleId => SeriesRuleIds.StorageImpact;

    public override string DisplayName => "Whole-series storage impact";

    public override ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        if (!input.InventoryComplete || input.StoredBytes <= 0)
            throw new InvalidOperationException("Complete positive whole-series storage is unavailable.");

        return Contribution((double)input.StoredBytes / policy.StorageImpactNormalizationCapBytes,
            $"{input.StoredBytes} whole-series bytes, bounded by {policy.StorageImpactNormalizationCapBytes} bytes.");
    }
}

/// <summary>
///     Adds cleanup pressure when the people who requested a series in Seerr have not played any of its episodes
///     (design 09 §5). The value is the share of requesters in the <c>NotWatched</c> bucket of
///     <see cref="SeriesScoringInput.RequesterWatch" />; a series nobody requested scores 0. A null or inconsistent
///     summary throws <see cref="ScoringDataUnavailableException" />, which the evaluator records as the
///     <c>scoring-tv-requester-unwatched</c> finding. The explanation is one of the fixed texts in
///     <see cref="RequesterWatchText" />.
/// </summary>
public sealed class SeriesRequesterUnwatchedRule : SeriesScoringRule
{
    public override string RuleId => SeriesRuleIds.RequesterUnwatched;

    public override string DisplayName => "Requester has not watched";

    public override ScoreContribution Evaluate(SeriesScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        if (input.RequesterWatch is not { IsConsistent: true } summary)
            throw new ScoringDataUnavailableException(RuleId, RequesterWatchText.Unavailable);

        return Contribution(summary.NormalizedValue, RequesterWatchText.For(summary));
    }
}

public sealed class SeriesEvaluator
{
    private static readonly ISeriesScoringRule[] Rules =
    [
        new SeriesAudienceRatingRule(),
        new SeriesEpisodePlaysRule(),
        new SeriesDistinctViewersRule(),
        new SeriesWatchRecencyRule(),
        new SeriesTimeSinceAddedRule(),
        new SeriesStorageImpactRule(),
        new SeriesRequesterUnwatchedRule(),
    ];

    public SeriesEvaluation Evaluate(
        SeriesScoringInput input,
        SeriesPolicy policy,
        IReadOnlyList<SeriesProtectionRule> protections,
        DateTimeOffset now)
    {
        policy.Validate();

        var eligibility = new SeriesEligibilityEvaluator()
            .Evaluate(input, policy, now)
            .ToList();

        if (protections.Any(p => p.Kind is SeriesProtectionKind.Person or SeriesProtectionKind.Company) &&
            (!input.MetadataComplete ||
             input.MetadataAsOfUtc is not { } fetched ||
             fetched > now ||
             now - fetched > policy.DataFreshnessThreshold))
            eligibility.Add(new(SeriesFindingCodes.ProtectionMetadataUnavailable,
                "Fresh complete TV credits and companies are required for configured protections."));

        List<ScoreContribution> contributions = [];
        List<SeriesFinding> scoringFindings = [];

        foreach (var setting in policy.RuleSettings.Where(s => s.IsEnabled))
        {
            var rule = Rules.Single(r => r.RuleId == setting.RuleId);

            try
            {
                contributions.Add(rule.Evaluate(input, policy, now) with
                {
                    Weight = setting.Weight,
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ScoringDataUnavailableException)
            {
                scoringFindings.Add(new($"scoring-{rule.RuleId}", ex.Message));
            }
        }

        var total = contributions.Sum(c => c.WeightedContribution);

        if (!double.IsFinite(total))
            scoringFindings.Add(new("scoring-overflow", "The weighted score exceeds the supported numeric range."));

        return new()
        {
            Input = input,
            PolicyVersion = policy.PolicyVersion,
            EvaluatedUtc = now,
            EligibilityFindings = eligibility,
            ProtectionFindings = new SeriesProtectionEvaluator().Evaluate(input, policy, protections, now),
            ScoringFindings = scoringFindings,
            Contributions = contributions,
            TotalScore = scoringFindings.Count == 0
                ? total
                : null,
        };
    }
}

public sealed class SeriesRecommendationSelector
{
    public IReadOnlyList<SeriesRecommendationCandidate> Select(
        IReadOnlyList<SeriesRecommendationCandidate> candidates,
        long deficitBytes)
    {
        if (deficitBytes <= 0)
            return [];

        if (candidates
                .Select(c => c.SonarrId)
                .Distinct()
                .Count() !=
            candidates.Count)
            throw new ArgumentException("Each whole series must occur once.", nameof(candidates));

        List<SeriesRecommendationCandidate> selected = [];
        long reclaimed = 0;

        foreach (var candidate in candidates
                     .Where(c => c.IsEligible &&
                                 !c.IsProtected &&
                                 c.SonarrId > 0 &&
                                 c.StoredBytes > 0 &&
                                 double.IsFinite(c.Score))
                     .OrderByDescending(c => c.Score)
                     .ThenBy(c => c.SonarrId))
        {
            selected.Add(candidate);
            reclaimed = checked(reclaimed + candidate.StoredBytes);

            if (reclaimed >= deficitBytes)
                break;
        }

        return selected;
    }

    public IReadOnlyList<SeriesEvaluation> Select(IReadOnlyList<SeriesEvaluation> candidates, long deficitBytes)
    {
        var selected = Select(candidates
                .Select(c => new SeriesRecommendationCandidate(c.Input.Identity.SonarrId,
                    c.TotalScore ?? double.NaN,
                    c.Input.StoredBytes,
                    c.IsEligible,
                    c.IsProtected))
                .ToArray(),
            deficitBytes);

        return selected
            .Select(s => candidates.Single(c => c.Input.Identity.SonarrId == s.SonarrId))
            .ToArray();
    }
}
