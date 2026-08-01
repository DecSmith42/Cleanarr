namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed store for configurable protection rules (allowlists, Radarr tag overrides, and manual
///     protections).
/// </summary>
public sealed class ProtectionRuleRepository(CleanarrDbContext db, IClock clock) : IProtectionRuleStore
{
    public async Task<IReadOnlyList<ProtectionRuleDefinition>> GetActiveRulesAsync(
        CancellationToken cancellationToken = default)
    {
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
