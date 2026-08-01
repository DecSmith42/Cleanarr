namespace Cleanarr.Application.Scoring;

/// <summary>
///     Persists and retrieves the versioned scoring policy and rule settings edited in the UI.
///     Implemented by infrastructure (EF Core/SQLite). Saving always creates a new immutable policy
///     version rather than mutating a prior one, so historical ranking snapshots remain traceable to
///     the exact policy that produced them.
/// </summary>
public interface IScoringPolicyStore
{
    Task<ScoringPolicyDefinition> GetCurrentDefinitionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Persists a new policy version derived from <paramref name="policy" /> and
    ///     <paramref name="ruleSettings" />. Any <see cref="ScoringPolicyContext.PolicyVersion" /> supplied
    ///     by the caller is ignored; the store always stamps the newly assigned version.
    /// </summary>
    Task<ScoringPolicyDefinition> SaveNewVersionAsync(
        ScoringPolicyContext policy,
        IReadOnlyList<ScoringRuleSetting> ruleSettings,
        CancellationToken cancellationToken = default);
}
