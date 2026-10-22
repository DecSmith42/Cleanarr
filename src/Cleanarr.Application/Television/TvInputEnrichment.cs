using Cleanarr.Domain.Television;

namespace Cleanarr.Application.Television;

/// <summary>
///     Applies TMDb TV metadata outcomes and catalog-level identity checks to a Sonarr-built series input. Shared by
///     ranking and execution-time deletion revalidation so both derive Sonarr and TMDb inputs identically; revalidation
///     carries episode watch activity forward from the latest ranking instead of re-aggregating Tautulli history.
/// </summary>
internal static class TvInputEnrichment
{
    private const string WatchFindingPrefix = "watch-";

    public static SeriesScoringInput WithRankedWatch(SeriesScoringInput input, TvRankingItem ranked) =>
        input with
        {
            Watch = ranked is
            {
                EpisodePlays: { } plays,
                DistinctViewers: { } viewers,
                WatchWindowStartUtc: { } windowStartUtc,
                WatchAsOfUtc: { } asOfUtc,
            }
                ? new(plays, viewers, ranked.LastWatchedUtc, windowStartUtc, asOfUtc)
                : null,
            SourceFindings = input
                .SourceFindings
                .Concat(ranked
                    .EligibilityFindings
                    .Where(finding => finding.Code.StartsWith(WatchFindingPrefix, StringComparison.Ordinal))
                    .Select(finding => new SeriesFinding(finding.Code, finding.Message)))
                .ToArray(),
        };

    public static SeriesScoringInput WithMetadata(SeriesScoringInput input, CachedTvMetadata data) =>
        input with
        {
            Identity = input.Identity with
            {
                TmdbId = data.TmdbId,
                TvdbId = input.Identity.TvdbId ?? data.TvdbId,
                ImdbId = string.IsNullOrWhiteSpace(input.Identity.ImdbId)
                    ? data.ImdbId
                    : input.Identity.ImdbId,
            },
            IdentityResolved = true,
            MetadataComplete = true,
            MetadataAsOfUtc = data.FetchedUtc,
            AudienceRating = data.AudienceRating,
            AudienceVotes = data.AudienceVotes,
            Credits = data.Credits,
            Companies = data.Companies,
        };

    public static SeriesScoringInput WithMetadataUnavailable(SeriesScoringInput input) =>
        input with
        {
            SourceFindings = input
                .SourceFindings
                .Append(new("tmdb-tv-unavailable", "TMDb TV metadata or stable identity could not be verified."))
                .ToArray(),
        };

    public static SeriesScoringInput AsAmbiguous(SeriesScoringInput input) =>
        input with
        {
            IdentityResolved = false,
            SourceFindings = input
                .SourceFindings
                .Append(new("identity-ambiguous", "Multiple Sonarr series share the same external TV identity."))
                .ToArray(),
        };
}
