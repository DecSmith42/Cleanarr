namespace Cleanarr.Application.Ranking;

/// <summary>
///     Gathers the complete, application-owned scoring input for every movie in a ranking run: it fetches
///     Radarr inventory, bounded Tautulli watch history, and TMDb credit/company metadata; correlates
///     stable identities; and maps every integration DTO into a <see cref="Cleanarr.Domain.Movies.MovieScoringInput" />.
///     Integration failures are captured as independent source failures rather than thrown, so one
///     unreachable service cannot corrupt inputs derived from the others.
/// </summary>
public interface IRankingInputGatherer
{
    Task<RankingInputGatheringResult> GatherAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        CancellationToken cancellationToken = default);
}
