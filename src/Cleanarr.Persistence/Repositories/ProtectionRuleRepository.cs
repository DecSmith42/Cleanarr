namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed store for configurable protection rules (allowlists, Radarr tag overrides, and manual
///     protections). Each call uses its own context from the factory, so a write does not depend on the lifetime of the
///     scope (for the UI, the Blazor circuit) that asked for it.
/// </summary>
public sealed class ProtectionRuleRepository(IDbContextFactory<CleanarrDbContext> factory, IClock clock)
    : IProtectionRuleStore
{
    public async Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entities = await db
            .ProtectionRules
            .Where(r => r.IsActive)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(ToDefinition)
            .ToList();
    }

    public async Task<ProtectionRuleDefinition> AddOrUpdateAsync(
        ProtectionRuleDefinition rule,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var now = clock.UtcNow;

        var entity = rule.Id == Guid.Empty
            ? await db
                .ProtectionRules
                .FirstOrDefaultAsync(r =>
                        r.Reason == rule.Reason.ToString() && r.ExternalId == rule.ExternalId && r.Role == rule.Role,
                    cancellationToken)
                .ConfigureAwait(false)
            : await db
                .ProtectionRules
                .FirstOrDefaultAsync(r => r.Id == rule.Id, cancellationToken)
                .ConfigureAwait(false);

        if (entity is null)
        {
            entity = new()
            {
                Id = rule.Id == Guid.Empty
                    ? Guid.NewGuid()
                    : rule.Id,
                CreatedUtc = now,
            };

            db.ProtectionRules.Add(entity);
        }

        entity.Reason = rule.Reason.ToString();
        entity.ExternalId = rule.ExternalId;
        entity.DisplayLabel = rule.DisplayLabel;
        entity.Role = rule.Role;
        entity.IsActive = rule.IsActive;
        entity.UpdatedUtc = now;

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        return ToDefinition(entity);
    }

    public async Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .ProtectionRules
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
            return;

        entity.IsActive = false;
        entity.UpdatedUtc = clock.UtcNow;

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static ProtectionRuleDefinition ToDefinition(ProtectionRuleEntity entity) =>
        new()
        {
            Id = entity.Id,
            Reason = Enum.Parse<ProtectionReason>(entity.Reason),
            ExternalId = entity.ExternalId,
            DisplayLabel = entity.DisplayLabel,
            Role = entity.Role,
            IsActive = entity.IsActive,
            CreatedUtc = entity.CreatedUtc,
            UpdatedUtc = entity.UpdatedUtc,
        };
}
