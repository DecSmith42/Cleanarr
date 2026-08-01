using Cleanarr.Application.Television;

namespace Cleanarr.Persistence.Repositories;

public sealed class TvIdentityMappingRepository(IDbContextFactory<CleanarrDbContext> factory) : ITvIdentityMappingCache
{
    public async Task<TvIdentityMapping?> GetAsync(
        string sourceInstance,
        string sourceKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceInstance);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .Set<TvIdentityMappingEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(m => m.SourceInstance == sourceInstance && m.SourceKey == sourceKey,
                cancellationToken)
            .ConfigureAwait(false);

        return entity is null
            ? null
            : new(entity.SourceInstance,
                entity.SourceKey,
                entity.SonarrId,
                entity.TvdbId,
                entity.TmdbId,
                entity.ValidatedUtc);
    }

    public async Task SaveAsync(TvIdentityMapping mapping, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping.SourceInstance);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping.SourceKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mapping.SonarrId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mapping.TmdbId);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .Set<TvIdentityMappingEntity>()
            .FindAsync([mapping.SourceInstance, mapping.SourceKey], cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = new()
            {
                SourceInstance = mapping.SourceInstance,
                SourceKey = mapping.SourceKey,
            };

            db.Add(entity);
        }

        entity.SonarrId = mapping.SonarrId;
        entity.TvdbId = mapping.TvdbId;
        entity.TmdbId = mapping.TmdbId;
        entity.ValidatedUtc = mapping.ValidatedUtc;

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
