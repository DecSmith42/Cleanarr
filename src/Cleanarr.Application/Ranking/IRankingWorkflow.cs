namespace Cleanarr.Application.Ranking;

/// <summary>
///     Orchestrates a single ranking run: gathering scoring inputs, evaluating eligibility, protection,
///     and scoring rules, and producing one <see cref="RankingSnapshot" /> per movie. Concrete scoring
///     rules and their aggregation are implemented separately from this contract.
/// </summary>
public interface IRankingWorkflow
{
    Task<IReadOnlyList<RankingSnapshot>> RunAsync(CancellationToken cancellationToken = default);
}
