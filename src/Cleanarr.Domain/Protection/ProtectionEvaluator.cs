namespace Cleanarr.Domain.Protection;

/// <summary>
///     Evaluates the hard protection vetoes that exclude an otherwise-eligible movie from cleanup:
///     grace periods, explicit allowlists, the local Radarr protection tag, and conservative handling of
///     missing/stale required data. Identity resolution vetoes (<see cref="ProtectionReason.UnresolvedIdentity" />
///     and <see cref="ProtectionReason.AmbiguousCorrelation" />) are evaluated in the application layer, where
///     cross-service identity correlation is performed, and merged with this evaluator's findings.
///     Implementations must be deterministic for the same inputs: no wall-clock reads, random values, or
///     hidden state.
/// </summary>
public interface IProtectionEvaluator
{
    /// <summary>
    ///     Evaluates protection for a single movie. <paramref name="asOfUtc" /> is the instant the containing
    ///     ranking run is pinned to, so every rule agrees on "now".
    /// </summary>
    ProtectionResult Evaluate(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        DateTimeOffset asOfUtc);
}

/// <summary>Deterministic, fixed-clock implementation of <see cref="IProtectionEvaluator" />.</summary>
public sealed class ProtectionEvaluator : IProtectionEvaluator
{
    public ProtectionResult Evaluate(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        DateTimeOffset asOfUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(protectionPolicy);

        var findings = new List<ProtectionFinding>();

        EvaluatePostReleaseGracePeriod(input, policy, asOfUtc, findings);
        EvaluateRecentlyAddedGracePeriod(input, policy, asOfUtc, findings);
        EvaluateManualProtection(input, protectionPolicy, findings);
        EvaluateAllowlistedMovie(input, protectionPolicy, findings);
        EvaluateAllowlistedPeople(input, protectionPolicy, findings);
        EvaluateAllowlistedCompanies(input, protectionPolicy, findings);
        EvaluateRadarrTag(input, protectionPolicy, findings);
        EvaluateRadarrList(input, policy, findings);
        EvaluateRecentlyRequested(input, policy, asOfUtc, findings);
        EvaluateMissingRequiredData(input, policy, protectionPolicy, asOfUtc, findings);

        return findings.Count == 0
            ? ProtectionResult.NotProtected()
            : ProtectionResult.Protect([.. findings]);
    }

    private static void EvaluatePostReleaseGracePeriod(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        List<ProtectionFinding> findings)
    {
        var effectiveReleaseUtc = input.Release.EffectiveReleaseUtc;

        if (effectiveReleaseUtc is null)
            return;

        var graceEndsUtc = effectiveReleaseUtc.Value + policy.PostReleaseGracePeriod;

        if (asOfUtc < graceEndsUtc)
            findings.Add(new()
            {
                Reason = ProtectionReason.PostReleaseGracePeriod,
                Explanation =
                    $"Released {effectiveReleaseUtc.Value:yyyy-MM-dd}; protected until {graceEndsUtc:yyyy-MM-dd} " +
                    $"({policy.PostReleaseGracePeriod.TotalDays:0}-day post-release grace period).",
            });
    }

    private static void EvaluateRecentlyAddedGracePeriod(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        List<ProtectionFinding> findings)
    {
        if (input.File.AddedUtc is null)
            return;

        var graceEndsUtc = input.File.AddedUtc.Value + policy.RecentlyAddedGracePeriod;

        if (asOfUtc < graceEndsUtc)
            findings.Add(new()
            {
                Reason = ProtectionReason.RecentlyAddedGracePeriod,
                Explanation =
                    $"Added {input.File.AddedUtc.Value:yyyy-MM-dd}; protected until {graceEndsUtc:yyyy-MM-dd} " +
                    $"({policy.RecentlyAddedGracePeriod.TotalDays:0}-day recently-added grace period).",
            });
    }

    private static void EvaluateManualProtection(
        MovieScoringInput input,
        ProtectionPolicy protectionPolicy,
        List<ProtectionFinding> findings)
    {
        if (protectionPolicy.ManuallyProtectedMovieTmdbIds.Contains(input.Identity.TmdbId))
            findings.Add(new()
            {
                Reason = ProtectionReason.Manual,
                Explanation = $"TMDb movie ID {input.Identity.TmdbId} was manually protected by an operator.",
            });
    }

    private static void EvaluateAllowlistedMovie(
        MovieScoringInput input,
        ProtectionPolicy protectionPolicy,
        List<ProtectionFinding> findings)
    {
        if (protectionPolicy.AllowlistedMovieTmdbIds.Contains(input.Identity.TmdbId))
            findings.Add(new()
            {
                Reason = ProtectionReason.AllowlistedMovie,
                Explanation = $"TMDb movie ID {input.Identity.TmdbId} is explicitly allowlisted.",
            });
    }

    private static void EvaluateAllowlistedPeople(
        MovieScoringInput input,
        ProtectionPolicy protectionPolicy,
        List<ProtectionFinding> findings)
    {
        if (input.Credits is null)
            return;

        foreach (var entry in protectionPolicy.AllowlistedPeople)
        {
            var matches = input.Credits.People.Any(credit =>
                credit.TmdbPersonId == entry.TmdbPersonId && credit.Role == entry.Role);

            if (matches)
                findings.Add(new()
                {
                    Reason = ProtectionReason.AllowlistedPerson,
                    Explanation = $"Matches allowlisted TMDb person {entry.TmdbPersonId} in the {entry.Role} role.",
                });
        }
    }

    private static void EvaluateAllowlistedCompanies(
        MovieScoringInput input,
        ProtectionPolicy protectionPolicy,
        List<ProtectionFinding> findings)
    {
        if (input.Credits is null)
            return;

        foreach (var companyTmdbId in protectionPolicy.AllowlistedCompanyTmdbIds)
            if (input.Credits.ProductionCompanyTmdbIds.Contains(companyTmdbId))
                findings.Add(new()
                {
                    Reason = ProtectionReason.AllowlistedCompany,
                    Explanation = $"Matches allowlisted TMDb production company {companyTmdbId}.",
                });
    }

    private static void EvaluateRadarrTag(
        MovieScoringInput input,
        ProtectionPolicy protectionPolicy,
        List<ProtectionFinding> findings)
    {
        foreach (var tagId in protectionPolicy.ProtectionRadarrTagIds)
            if (input.RadarrTagIds.Contains(tagId))
                findings.Add(new()
                {
                    Reason = ProtectionReason.RadarrTag,
                    Explanation = $"Carries configured Radarr protection tag {tagId}.",
                });
    }

    private static void EvaluateRadarrList(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        List<ProtectionFinding> findings)
    {
        if (policy.ProtectRadarrListMovies && input.IsOnRadarrImportList is true)
            findings.Add(new()
            {
                Reason = ProtectionReason.RadarrList,
                Explanation = "Present on one or more enabled Radarr import lists.",
            });
    }

    private static void EvaluateRecentlyRequested(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        List<ProtectionFinding> findings)
    {
        if (!policy.ProtectRecentlyRequestedMovies || input.Requests?.LatestRequestedUtc is not { } latestUtc)
            return;

        // A stale or future-dated summary gives only MissingRequiredData, never a date derived from unverified data.
        if (!IsUsableRequestSummary(input.Requests, policy, asOfUtc))
            return;

        if (latestUtc > asOfUtc)
        {
            findings.Add(new()
            {
                Reason = ProtectionReason.RecentlyRequested,
                Explanation = "Requested in Seerr with a future-dated request; protected until it can be verified.",
            });

            return;
        }

        var windowEndsUtc = latestUtc + policy.RecentlyRequestedGracePeriod;

        if (asOfUtc < windowEndsUtc)
            findings.Add(new()
            {
                Reason = ProtectionReason.RecentlyRequested,
                Explanation =
                    $"Requested in Seerr on {latestUtc:yyyy-MM-dd}; protected until {windowEndsUtc:yyyy-MM-dd} " +
                    $"({policy.RecentlyRequestedGracePeriod.TotalDays:0}-day request window).",
            });
    }

    private static bool IsUsableRequestSummary(
        RequestHistorySummary requests,
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc) =>
        requests.AsOfUtc <= asOfUtc && asOfUtc - requests.AsOfUtc <= policy.DataFreshnessThreshold;

    private static void EvaluateMissingRequiredData(
        MovieScoringInput input,
        ScoringPolicyContext policy,
        ProtectionPolicy protectionPolicy,
        DateTimeOffset asOfUtc,
        List<ProtectionFinding> findings)
    {
        if (input.File.AddedUtc is null)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation = "The date the movie was added to the library is unknown, so the recently-added grace " +
                              "period cannot be verified.",
            });

        if (input.Watch is null)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation =
                    "Watch activity data is unavailable; missing data is never treated as a favorable cleanup signal.",
            });
        else if (input.Watch.DataAsOfUtc is null)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation =
                    "The freshness of watch activity data is unknown, so it cannot be trusted for cleanup decisions.",
            });
        else if (asOfUtc - input.Watch.DataAsOfUtc.Value > policy.DataFreshnessThreshold)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation =
                    $"Watch activity data is stale (as of {input.Watch.DataAsOfUtc.Value:yyyy-MM-dd}), exceeding the " +
                    $"{policy.DataFreshnessThreshold.TotalDays:0}-day freshness threshold.",
            });

        var hasPersonOrCompanyAllowlist = protectionPolicy.AllowlistedPeople.Count > 0 ||
                                          protectionPolicy.AllowlistedCompanyTmdbIds.Count > 0;

        if (hasPersonOrCompanyAllowlist && input.Credits is null)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation =
                    "Cast, crew, and production-company metadata is required to verify person/company allowlist " +
                    "protection but is unavailable.",
            });

        if (policy.ProtectRadarrListMovies && input.IsOnRadarrImportList is null)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation = "Radarr import-list membership is unavailable, so list protection cannot be verified.",
            });

        if (!policy.ProtectRecentlyRequestedMovies)
            return;

        if (input.Requests is null)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation =
                    "Seerr request history is unavailable or incomplete, so request protection cannot be verified.",
            });
        else if (input.Requests.AsOfUtc > asOfUtc)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation = "Seerr request history is future-dated, so request protection cannot be verified.",
            });
        else if (asOfUtc - input.Requests.AsOfUtc > policy.DataFreshnessThreshold)
            findings.Add(new()
            {
                Reason = ProtectionReason.MissingRequiredData,
                Explanation =
                    $"Seerr request history is stale (as of {input.Requests.AsOfUtc:yyyy-MM-dd}), exceeding the " +
                    $"{policy.DataFreshnessThreshold.TotalDays:0}-day freshness threshold.",
            });
    }
}
