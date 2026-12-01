namespace Cleanarr.Domain.Television;

/// <summary>One season offered to <see cref="SeasonRecommendationSelector" />.</summary>
public sealed record SeasonRecommendationCandidate(
    int SonarrId,
    int SeasonNumber,
    double Score,
    long StoredBytes,
    bool IsEligible,
    bool IsProtected
);

/// <summary>
///     Selects seasons for the season storage preview (design 06 section 9): score descending, then Sonarr series ID and
///     season number, accumulating owned bytes until the deficit is met. Season scores are comparable only with other
///     season scores, so whole-series candidates never enter this selection.
/// </summary>
public sealed class SeasonRecommendationSelector
{
    public IReadOnlyList<SeasonRecommendationCandidate> Select(
        IReadOnlyList<SeasonRecommendationCandidate> candidates,
        long deficitBytes)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (deficitBytes <= 0)
            return [];

        if (candidates
                .Select(c => (c.SonarrId, c.SeasonNumber))
                .Distinct()
                .Count() !=
            candidates.Count)
            throw new ArgumentException("Each season must occur once.", nameof(candidates));

        List<SeasonRecommendationCandidate> selected = [];
        long reclaimed = 0;

        foreach (var candidate in candidates
                     .Where(c => c.IsEligible &&
                                 !c.IsProtected &&
                                 c.SonarrId > 0 &&
                                 c.SeasonNumber >= 0 &&
                                 c.StoredBytes > 0 &&
                                 double.IsFinite(c.Score))
                     .OrderByDescending(c => c.Score)
                     .ThenBy(c => c.SonarrId)
                     .ThenBy(c => c.SeasonNumber))
        {
            selected.Add(candidate);
            reclaimed = checked(reclaimed + candidate.StoredBytes);

            if (reclaimed >= deficitBytes)
                break;
        }

        return selected;
    }
}
