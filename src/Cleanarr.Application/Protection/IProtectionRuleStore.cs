namespace Cleanarr.Application.Protection;

/// <summary>
///     Persists and retrieves configurable protection rules (allowlisted movies/people/companies, Radarr
///     tag overrides, and manual protections) edited in the UI. Implemented by infrastructure
///     (EF Core/SQLite). Only active rules should be used by protection evaluation.
/// </summary>
public interface IProtectionRuleStore
{
    Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Creates a new rule when <see cref="ProtectionRuleDefinition.Id" /> is <see cref="Guid.Empty" />, or
    ///     updates the existing rule with that ID otherwise. Returns the saved definition with its
    ///     audit timestamps stamped by the store.
    /// </summary>
    Task<ProtectionRuleDefinition> AddOrUpdateAsync(
        ProtectionRuleDefinition rule,
        CancellationToken cancellationToken = default);

    Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default);
}
