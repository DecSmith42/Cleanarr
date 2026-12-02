using Cleanarr.Application.Television;

namespace Cleanarr.Persistence.Repositories;

public sealed class TvProtectionRepository(IDbContextFactory<CleanarrDbContext> factory, IClock clock)
    : ITvProtectionStore
{
    public async Task<IReadOnlyList<TvProtectionRule>> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entities = await db
            .Set<TvProtectionEntity>()
            .AsNoTracking()
            .Where(p => p.IsActive)
            .OrderBy(p => p.DisplayLabel)
            .ThenBy(p => p.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entities
            .Select(ToRule)
            .ToList();
    }

    public async Task<TvProtectionRule> SaveAsync(TvProtectionRule rule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = rule.Id == Guid.Empty
            ? null
            : await db
                .Set<TvProtectionEntity>()
                .FindAsync([rule.Id], cancellationToken)
                .ConfigureAwait(false);

        if (entity is null)
        {
            entity = new()
            {
                Id = rule.Id == Guid.Empty
                    ? Guid.NewGuid()
                    : rule.Id,
                CreatedUtc = clock.UtcNow,
            };

            db.Add(entity);
        }

        entity.Kind = rule.Kind.ToString();
        entity.ExternalId = rule.ExternalId;
        entity.Role = rule.Role?.ToString();
        entity.SeasonNumber = rule.SeasonNumber;
        entity.DisplayLabel = rule.DisplayLabel;
        entity.IsActive = rule.IsActive;
        entity.UpdatedUtc = clock.UtcNow;

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        return ToRule(entity);
    }

    public async Task DeactivateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .Set<TvProtectionEntity>()
            .FindAsync([id], cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
            return;

        entity.IsActive = false;
        entity.UpdatedUtc = clock.UtcNow;

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static TvProtectionRule ToRule(TvProtectionEntity entity) =>
        new()
        {
            Id = entity.Id,
            Kind = Enum.Parse<TvProtectionKind>(entity.Kind),
            ExternalId = entity.ExternalId,
            Role = entity.Role is null
                ? null
                : Enum.Parse<TvCreditRole>(entity.Role),
            SeasonNumber = entity.SeasonNumber,
            DisplayLabel = entity.DisplayLabel,
            IsActive = entity.IsActive,
            CreatedUtc = entity.CreatedUtc,
            UpdatedUtc = entity.UpdatedUtc,
        };
}
