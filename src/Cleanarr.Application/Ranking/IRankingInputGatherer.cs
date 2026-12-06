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
    /// <summary>Gathers every movie's scoring input.</summary>
    /// <param name="policy">The run's policy.</param>
    /// <param name="asOfUtc">The run's pinned instant.</param>
    /// <param name="requesterWatchEnabled">
    ///     Whether the policy enables the requester rule (design 09). Only then are the Seerr and Tautulli user lists read
    ///     and <see cref="MovieScoringInput.RequesterWatch" /> built; otherwise every summary is null.
    /// </param>
    /// <param name="cancellationToken">Cancels the gather.</param>
    Task<RankingInputGatheringResult> GatherAsync(
        ScoringPolicyContext policy,
        DateTimeOffset asOfUtc,
        bool requesterWatchEnabled = false,
        CancellationToken cancellationToken = default);
}
