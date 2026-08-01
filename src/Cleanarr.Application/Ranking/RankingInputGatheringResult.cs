namespace Cleanarr.Application.Ranking;

/// <summary>
///     The outcome of gathering scoring inputs for a ranking run from every integration. Each integration
///     is treated as independently unavailable: <see cref="Failures" /> records per-source failures without
///     aborting the whole run, except when the Radarr inventory itself is unavailable
///     (<see cref="InventoryAvailable" /> is false), in which case no movies can be ranked at all and the
///     run must fail. A recorded failure never becomes permission to clean up an affected movie.
/// </summary>
public sealed record RankingInputGatheringResult
{
    public required bool InventoryAvailable { get; init; }

    public required IReadOnlyList<RankingCandidate> Candidates { get; init; }

    public required IReadOnlyList<RankingRunSourceFailure> Failures { get; init; }
}
