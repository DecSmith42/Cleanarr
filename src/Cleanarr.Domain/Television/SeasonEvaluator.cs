namespace Cleanarr.Domain.Television;

/// <summary>Finding codes that season evaluation and season watch aggregation produce.</summary>
public static class SeasonFindingCodes
{
    public const string IdentityUnavailable = "season-identity-unavailable";
    public const string SeriesTypeUnsupported = "season-series-type-unsupported";
    public const string StorageUnknown = "season-storage-unknown";
    public const string FileSpansSeasons = "season-file-spans-seasons";
    public const string AiringUnknown = "season-airing-unknown";
    public const string AiringFuture = "season-airing-future";
    public const string AdditionUnknown = "season-addition-unknown";
    public const string WatchUnavailable = "season-watch-unavailable";

    /// <summary>An active Season rule matches this season's series TVDb ID and season number exactly.</summary>
    public const string ProtectedSeason = "protected-season";

    public const string SpecialsProtected = "season-specials-protected";
    public const string AiringGrace = "season-airing-grace";
    public const string AdditionGrace = "season-addition-grace";

    /// <summary>
    ///     The highest-numbered regular season (above 0) of the series, counting every Sonarr episode with or without a
    ///     file. Added only while <see cref="SeasonPolicy.SeasonCandidatesInActiveSeries" /> is on (design 06 D14).
    /// </summary>
    public const string Latest = "season-latest";

    /// <summary>
    ///     An episode of the season has no air date or airs in the future. Added only while
    ///     <see cref="SeasonPolicy.SeasonCandidatesInActiveSeries" /> is on (design 06 D14).
    /// </summary>
    public const string HasUnaired = "season-has-unaired";

    /// <summary>A resolved history row has no season or episode index, or names an episode Sonarr lacks.</summary>
    public const string WatchSeasonUnresolved = "watch-season-unresolved";

    /// <summary>Plex and Sonarr season numbering could not be proven to agree for the series.</summary>
    public const string WatchSeasonNumberingUnverified = "watch-season-numbering-unverified";

    /// <summary>The prefix put on every series protection finding a season inherits.</summary>
    public const string SeriesProtectionPrefix = "series-";
}

/// <summary>
///     Which series findings a season does not inherit (README X2, design 06 sections 6.1 and 6.2). Every other series
///     eligibility and protection finding is copied to every season, so a series finding added later reaches seasons
///     with no change here. Adding a code to a list is a deliberate change, made with its season-scoped replacement.
/// </summary>
public static class SeasonInheritance
{
    /// <summary>Raw series eligibility codes replaced by season-scoped findings.</summary>
    public static IReadOnlyList<string> ExcludedEligibilityCodes { get; } =
    [
        SeriesFindingCodes.StorageUnknown,
        SeriesFindingCodes.AiringUnknown,
        SeriesFindingCodes.AiringFuture,
        SeriesFindingCodes.AdditionUnknown,
    ];

    /// <summary>
    ///     Raw series protection codes not copied. <c>series-has-protected-season</c> is replaced by the season's own
    ///     exact Season-rule match (<see cref="SeasonFindingCodes.ProtectedSeason" />), so protecting one season never
    ///     protects the others.
    /// </summary>
    public static IReadOnlyList<string> ExcludedProtectionCodes { get; } =
    [
        SeriesFindingCodes.SeriesHasProtectedSeason,
    ];

    /// <summary>
    ///     Raw series protection codes also not copied while <see cref="SeasonPolicy.SeasonCandidatesInActiveSeries" />
    ///     is on (design 06 D14): <see cref="SeasonFindingCodes.AiringGrace" /> and
    ///     <see cref="SeasonFindingCodes.AdditionGrace" /> replace the two graces, and
    ///     <see cref="SeasonFindingCodes.Latest" /> and <see cref="SeasonFindingCodes.HasUnaired" /> replace the
    ///     continuing veto. Explicit protection rules are never on this list.
    /// </summary>
    public static IReadOnlyList<string> ActiveSeriesExcludedProtectionCodes { get; } =
    [
        SeriesFindingCodes.ContinuingSeries,
        SeriesFindingCodes.LatestAiringGrace,
        SeriesFindingCodes.LatestAdditionGrace,
    ];

    /// <summary>The raw series protection codes a season does not inherit under <paramref name="policy" />.</summary>
    public static IReadOnlyList<string> ExcludedProtectionCodesFor(SeasonPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        return policy.SeasonCandidatesInActiveSeries
            ? [.. ExcludedProtectionCodes, .. ActiveSeriesExcludedProtectionCodes]
            : ExcludedProtectionCodes;
    }

    /// <summary>
    ///     Whether a season inherits the raw series finding <paramref name="code" /> under <paramref name="policy" />,
    ///     as an eligibility or a protection finding. Season revalidation refuses on every series finding for which this
    ///     is true.
    /// </summary>
    public static bool Inherits(string code, SeasonPolicy policy) =>
        !ExcludedEligibilityCodes.Contains(code, StringComparer.Ordinal) &&
        !ExcludedProtectionCodesFor(policy).Contains(code, StringComparer.Ordinal);

    /// <summary>The series eligibility findings a season inherits, unprefixed.</summary>
    public static IReadOnlyList<SeriesFinding> Eligibility(IEnumerable<SeriesFinding> series) =>
        series
            .Where(f => !ExcludedEligibilityCodes.Contains(f.Code, StringComparer.Ordinal))
            .ToArray();

    /// <summary>
    ///     The series protection findings a season inherits, prefixed <c>series-</c> after the exclusions are removed by
    ///     their raw codes.
    /// </summary>
    public static IReadOnlyList<SeriesFinding> Protection(IEnumerable<SeriesFinding> series, SeasonPolicy policy)
    {
        var excluded = ExcludedProtectionCodesFor(policy);

        return series
            .Where(f => !excluded.Contains(f.Code, StringComparer.Ordinal))
            .Select(f => f with
            {
                Code = SeasonFindingCodes.SeriesProtectionPrefix + f.Code,
            })
            .ToArray();
    }
}

public sealed class SeasonEligibilityEvaluator
{
    /// <summary>Sonarr series types whose seasons can be candidates. Fixed in code, not configuration.</summary>
    public static IReadOnlyList<string> SupportedSeriesTypes { get; } = ["standard", "daily"];

    /// <summary>
    ///     The series' own eligibility findings, as its finished evaluation recorded them, minus the exclusions; then the
    ///     season's source findings; then the season's own checks.
    /// </summary>
    public IReadOnlyList<SeriesFinding> Evaluate(
        SeasonScoringInput input,
        SeriesEvaluation series,
        DateTimeOffset now)
    {
        var findings = SeasonInheritance
            .Eligibility(series.EligibilityFindings)
            .Concat(input.SourceFindings)
            .ToList();

        if (!input.Key.IsValid)
            findings.Add(new(SeasonFindingCodes.IdentityUnavailable,
                "A season candidate needs the series TVDb ID and a non-negative season number."));

        if (input.Series.SeriesType?.Trim() is not { } type ||
            !SupportedSeriesTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
            findings.Add(new(SeasonFindingCodes.SeriesTypeUnsupported,
                "Only standard and daily series have season candidates."));

        if (!input.StorageConsistent ||
            input.OwnedFiles.Count == 0 ||
            input.OwnedFiles.Any(f => f.FileId <= 0 || f.SizeBytes <= 0) ||
            input.StoredBytes <= 0)
            findings.Add(new(SeasonFindingCodes.StorageUnknown,
                "Known positive season-owned file sizes are required."));

        if (input.SharedFileIds.Count != 0)
            findings.Add(new(SeasonFindingCodes.FileSpansSeasons,
                "A file of this season also holds an episode of another season, or Sonarr files it under another season."));

        if (input.Episodes.Count == 0 || input.Episodes.Any(e => e.AirDateUtc is null))
            findings.Add(new(SeasonFindingCodes.AiringUnknown, "An episode of this season has no air date."));

        if (input.Episodes.Any(e => e.AirDateUtc > now))
            findings.Add(new(SeasonFindingCodes.AiringFuture, "An episode of this season airs in the future."));

        if (input.EffectiveAddedUtc is null || input.EffectiveAddedUtc > now)
            findings.Add(new(SeasonFindingCodes.AdditionUnknown,
                "Series-added and every season-owned file's addition time must be known and not future-dated."));

        if (input.Watch is null)
            findings.Add(new(SeasonFindingCodes.WatchUnavailable,
                "Season watch activity is unavailable; no-plays cannot be inferred."));

        return findings
            .Distinct()
            .ToArray();
    }
}

public sealed class SeasonProtectionEvaluator
{
    /// <summary>
    ///     The series' protection findings, minus the exclusions and prefixed <c>series-</c>, then the season vetoes,
    ///     including an exact match of an active Season rule in <paramref name="rules" />.
    /// </summary>
    public IReadOnlyList<SeriesFinding> Evaluate(
        SeasonScoringInput input,
        SeriesEvaluation series,
        SeriesPolicy policy,
        IReadOnlyList<SeriesProtectionRule> rules,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var findings = SeasonInheritance
            .Protection(series.ProtectionFindings, policy.Season)
            .ToList();

        findings.AddRange(rules
            .Where(rule => Matches(rule, input.Key))
            .Select(rule => new SeriesFinding(SeasonFindingCodes.ProtectedSeason, rule.Label)));

        if (input.Key.SeasonNumber == 0 && policy.Season.ProtectSpecialsFromSeasonCleanup)
            findings.Add(new(SeasonFindingCodes.SpecialsProtected,
                "Specials (season 0) are protected from season cleanup by this TV policy."));

        if (input.LatestAiredUtc(now) is { } aired && now - aired < policy.LatestAiringGracePeriod)
            findings.Add(new(SeasonFindingCodes.AiringGrace, "A recently aired episode protects this season."));

        if (input.EffectiveAddedUtc is { } added && now - added < policy.RecentlyAddedGracePeriod)
            findings.Add(new(SeasonFindingCodes.AdditionGrace,
                "A recent series or season-file addition protects this season."));

        if (policy.Season.SeasonCandidatesInActiveSeries)
        {
            // Every Sonarr episode counts, with or without a file, so an announced next season moves this protection
            // onto it; the season before it is then covered only by the season graces.
            var latest = input
                .Series
                .Episodes
                .Where(e => e.SeasonNumber > 0)
                .Select(e => (int?)e.SeasonNumber)
                .Max();

            if (input.Key.SeasonNumber > 0 && latest is { } highest && input.Key.SeasonNumber >= highest)
                findings.Add(new(SeasonFindingCodes.Latest,
                    "The latest regular season of the series is protected while active-series season candidates are on."));

            if (input.Episodes.Any(e => e.AirDateUtc is null || e.AirDateUtc > now))
                findings.Add(new(SeasonFindingCodes.HasUnaired,
                    "An unaired or undated episode protects this season while active-series season candidates are on."));
        }

        return findings
            .Distinct()
            .ToArray();
    }

    /// <summary>
    ///     Whether a Season rule protects exactly this season: the same series TVDb ID and season number. A season with
    ///     no series TVDb ID matches no rule, and is never a candidate anyway. A Season rule with no season number, which
    ///     validation never saves, protects every season of its series rather than none.
    /// </summary>
    public static bool Matches(SeriesProtectionRule rule, SeasonKey key) =>
        rule.Kind == SeriesProtectionKind.Season &&
        key.SeriesTvdbId is > 0 &&
        rule.ExternalId == key.SeriesTvdbId &&
        (rule.SeasonNumber is null || rule.SeasonNumber == key.SeasonNumber);
}

public interface ISeasonScoringRule
{
    string RuleId { get; }

    string DisplayName { get; }

    ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now);
}

public abstract class SeasonScoringRule : ISeasonScoringRule
{
    public abstract string RuleId { get; }

    public abstract string DisplayName { get; }

    public abstract ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now);

    protected ScoreContribution Contribution(double value, string explanation) =>
        new()
        {
            RuleId = RuleId,
            DisplayName = DisplayName,
            NormalizedValue = Math.Clamp(value, 0, 1),
            Weight = 1,
            Explanation = explanation,
        };

    /// <summary>The season counterpart of the series watch guard: missing, stale or inconsistent activity throws.</summary>
    protected static SeasonWatchAggregate Watch(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now)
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
                "Complete, fresh, consistently attributed season activity is unavailable.");

        return watch;
    }
}

public sealed class SeasonEpisodePlaysRule : SeasonScoringRule
{
    public override string RuleId => SeasonRuleIds.EpisodePlays;

    public override string DisplayName => "Season episode plays";

    public override ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var watch = Watch(input, policy, now);
        var cap = policy.Season.SeasonEpisodePlaysNormalizationCap;

        return Contribution(1 - Math.Min(1, (double)watch.EpisodePlays / cap),
            $"{watch.EpisodePlays} season episode plays in lookback; cap {cap}.");
    }
}

public sealed class SeasonDistinctViewersRule : SeasonScoringRule
{
    public override string RuleId => SeasonRuleIds.DistinctViewers;

    public override string DisplayName => "Season distinct viewers";

    public override ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var watch = Watch(input, policy, now);
        var cap = policy.Season.SeasonDistinctViewersNormalizationCap;

        return Contribution(1 - Math.Min(1, (double)watch.DistinctViewers / cap),
            $"{watch.DistinctViewers} distinct season viewers; cap {cap}.");
    }
}

public sealed class SeasonWatchRecencyRule : SeasonScoringRule
{
    public override string RuleId => SeasonRuleIds.WatchRecency;

    public override string DisplayName => "Season watch recency";

    public override ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var watch = Watch(input, policy, now);

        return watch.LastWatchedUtc is { } last
            ? Contribution((now - last).TotalSeconds / policy.MaxTimeSinceLastWatchedForNormalization.TotalSeconds,
                $"Last season activity {(now - last).TotalDays:0.#} days ago.")
            : Contribution(policy.NoPlaysNormalizedValue,
                "No season plays in lookback; configured no-plays pressure.");
    }
}

public sealed class SeasonTimeSinceAddedRule : SeasonScoringRule
{
    public override string RuleId => SeasonRuleIds.TimeSinceAdded;

    public override string DisplayName => "Time since latest season addition";

    public override ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        if (input.EffectiveAddedUtc is not { } added || added > now)
            throw new InvalidOperationException(
                "The latest series/season-file addition timestamp is unavailable or future-dated.");

        return Contribution((now - added).TotalSeconds / policy.MaxTimeSinceAddedForNormalization.TotalSeconds,
            $"Latest series/season-file addition {(now - added).TotalDays:0.#} days ago.");
    }
}

public sealed class SeasonStorageImpactRule : SeasonScoringRule
{
    public override string RuleId => SeasonRuleIds.StorageImpact;

    public override string DisplayName => "Season storage impact";

    public override ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        if (!input.Series.InventoryComplete || !input.StorageConsistent || input.StoredBytes <= 0)
            throw new InvalidOperationException("Complete positive season-owned storage is unavailable.");

        var cap = policy.Season.SeasonStorageImpactNormalizationCapBytes;

        return Contribution((double)input.StoredBytes / cap,
            $"{input.StoredBytes} season-owned bytes, bounded by {cap} bytes.");
    }
}

/// <summary>Reads the series TMDb rating: there is no per-season rating (design 06 O7), and its label says so.</summary>
public sealed class SeasonAudienceRatingRule : SeasonScoringRule
{
    public override string RuleId => SeasonRuleIds.AudienceRating;

    public override string DisplayName => "Series audience rating";

    public override ScoreContribution Evaluate(SeasonScoringInput input, SeriesPolicy policy, DateTimeOffset now)
    {
        var series = input.Series;

        if (!series.MetadataComplete ||
            series.MetadataAsOfUtc is not { } fetched ||
            fetched > now ||
            now - fetched > policy.DataFreshnessThreshold ||
            series.AudienceRating is not { } rating ||
            !double.IsFinite(rating) ||
            rating is < 0 or > 10 ||
            series.AudienceVotes is not >= 0)
            throw new InvalidOperationException("Fresh series audience metadata is unavailable.");

        var confidence = Math.Min(1, (double)series.AudienceVotes.Value / policy.MinimumVoteCountForRatingConfidence);

        return Contribution((1 - rating / 10) * confidence,
            $"Series audience rating {rating:0.##}/10 from {series.AudienceVotes} votes; confidence {confidence:P0}.");
    }
}

/// <summary>
///     Evaluates one season against the finished evaluation of its series, so series findings are computed once, on
///     one object. Season scores are comparable only with other season scores.
/// </summary>
public sealed class SeasonEvaluator
{
    private static readonly ISeasonScoringRule[] Rules =
    [
        new SeasonEpisodePlaysRule(),
        new SeasonDistinctViewersRule(),
        new SeasonWatchRecencyRule(),
        new SeasonTimeSinceAddedRule(),
        new SeasonStorageImpactRule(),
        new SeasonAudienceRatingRule(),
    ];

    public SeasonEvaluation Evaluate(
        SeasonScoringInput input,
        SeriesEvaluation series,
        SeriesPolicy policy,
        IReadOnlyList<SeriesProtectionRule> rules,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(rules);
        policy.Validate();

        if (!ReferenceEquals(series.Input, input.Series) ||
            series.PolicyVersion != policy.PolicyVersion ||
            series.EvaluatedUtc != now)
            throw new ArgumentException(
                "A season must be evaluated against its own series' evaluation, under the same policy and time.",
                nameof(series));

        List<ScoreContribution> contributions = [];
        List<SeriesFinding> scoringFindings = [];

        foreach (var setting in policy.Season.RuleSettings.Where(s => s.IsEnabled))
        {
            var rule = Rules.Single(r => r.RuleId == setting.RuleId);

            try
            {
                contributions.Add(rule.Evaluate(input, policy, now) with
                {
                    Weight = setting.Weight,
                });
            }
            catch (InvalidOperationException ex)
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
            EligibilityFindings = new SeasonEligibilityEvaluator().Evaluate(input, series, now),
            ProtectionFindings = new SeasonProtectionEvaluator().Evaluate(input, series, policy, rules, now),
            ScoringFindings = scoringFindings,
            Contributions = contributions,
            TotalScore = scoringFindings.Count == 0
                ? total
                : null,
        };
    }
}
