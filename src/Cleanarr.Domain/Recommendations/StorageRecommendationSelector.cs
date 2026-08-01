namespace Cleanarr.Domain.Recommendations;

/// <summary>
///     Selects, from already-ranked and scored movies, the minimal deterministically ordered prefix
///     needed to restore a configured free-space buffer. Selection is a separate concern from scoring
///     and ranking: this type never computes a cleanup score, and it never decides whether a storage
///     measurement is fresh enough to select from at all — callers must only invoke it with a current,
///     fresh free-space reading. Implementations must be deterministic for the same inputs: no
///     wall-clock reads, random values, or hidden state.
/// </summary>
public interface IStorageRecommendationSelector
{
    /// <summary>
    ///     Selects candidates until <paramref name="currentFreeBytes" /> plus cumulative reclaimed bytes
    ///     meets or exceeds <paramref name="freeSpaceBufferBytes" />, or every eligible candidate has been
    ///     selected. <paramref name="candidates" /> may contain ineligible, protected, unscored, or
    ///     otherwise incomplete snapshots; those are always excluded from selection.
    /// </summary>
    StorageRecommendationSet Select(
        IReadOnlyList<RankingSnapshot> candidates,
        long currentFreeBytes,
        long freeSpaceBufferBytes,
        DateTimeOffset generatedAtUtc);
}

/// <summary>
///     Deterministic implementation of <see cref="IStorageRecommendationSelector" />. Candidates are
///     ordered by cleanup score descending, then oldest (or never-watched) last-watch instant, then
///     fewer distinct viewers, then larger reclaimable bytes, then TMDb ID, and selected in that order
///     until the free-space buffer is met. Cumulative byte totals saturate at <see cref="long.MaxValue" />
///     instead of overflowing, since size measurements and buffers are always non-negative here.
/// </summary>
public sealed class StorageRecommendationSelector : IStorageRecommendationSelector
{
    public StorageRecommendationSet Select(
        IReadOnlyList<RankingSnapshot> candidates,
        long currentFreeBytes,
        long freeSpaceBufferBytes,
        DateTimeOffset generatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var items = new List<StorageRecommendationItem>();

        if (currentFreeBytes < freeSpaceBufferBytes)
        {
            var ordered = candidates
                .Where(IsCompleteAndSelectable)
                .OrderByDescending(c => c.Score!.TotalScore)
                .ThenBy(c => c.LastWatchedUtc ?? DateTimeOffset.MinValue)
                .ThenBy(c => c.DistinctViewersInLookback!.Value)
                .ThenByDescending(c => c.ReclaimableBytes!.Value)
                .ThenBy(c => c.Movie.TmdbId);

            var cumulative = 0L;

            foreach (var candidate in ordered)
            {
                var reclaimable = candidate.ReclaimableBytes!.Value;
                cumulative = AddSaturating(cumulative, reclaimable);

                items.Add(new()
                {
                    Movie = candidate.Movie,
                    ReclaimableBytes = reclaimable,
                    CumulativeReclaimedBytes = cumulative,
                    Score = candidate.Score!,
                });

                if (AddSaturating(currentFreeBytes, cumulative) >= freeSpaceBufferBytes)
                    break;
            }
        }

        return new()
        {
            GeneratedAtUtc = generatedAtUtc,
            CurrentFreeBytes = currentFreeBytes,
            FreeSpaceBufferBytes = freeSpaceBufferBytes,
            Items = items,
        };
    }

    /// <summary>
    ///     A candidate may be selected only when it is eligible, unprotected, and scored
    ///     (<see cref="RankingSnapshot.IsRankable" />), and its reclaimable bytes and distinct-viewer data
    ///     are both known. A rankable snapshot missing either is conservatively treated as incomplete and
    ///     excluded, rather than guessed at or silently sorted with default values.
    /// </summary>
    private static bool IsCompleteAndSelectable(RankingSnapshot candidate) =>
        candidate.IsRankable &&
        candidate.ReclaimableBytes is not null &&
        candidate.DistinctViewersInLookback is not null;

    /// <summary>Adds two non-negative values, saturating at <see cref="long.MaxValue" /> instead of overflowing.</summary>
    private static long AddSaturating(long left, long right)
    {
        unchecked
        {
            var sum = left + right;

            return sum < left
                ? long.MaxValue
                : sum;
        }
    }
}
