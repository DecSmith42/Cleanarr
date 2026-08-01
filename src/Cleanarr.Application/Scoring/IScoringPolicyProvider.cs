namespace Cleanarr.Application.Scoring;

/// <summary>Supplies the current, persisted scoring policy to rules and workflows.</summary>
public interface IScoringPolicyProvider
{
    Task<ScoringPolicyContext> GetCurrentAsync(CancellationToken cancellationToken = default);
}
