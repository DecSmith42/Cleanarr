using Cleanarr.Application.Television;
using Cleanarr.Domain.Television;

namespace Cleanarr.Persistence.Repositories;

public sealed class TvMetadataRepository(IDbContextFactory<CleanarrDbContext> factory) : ITvMetadataCache
{
    public async Task<CachedTvMetadata?> GetAsync(int tmdbId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tmdbId);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .Set<TvMetadataEntity>()
            .AsNoTracking()
            .AsSplitQuery()
            .Include(m => m.Credits)
            .Include(m => m.Companies)
            .SingleOrDefaultAsync(m => m.TmdbId == tmdbId, cancellationToken)
            .ConfigureAwait(false);

        return entity is null
            ? null
            : new()
            {
                TmdbId = entity.TmdbId,
                TvdbId = entity.TvdbId,
                ImdbId = entity.ImdbId,
                AudienceRating = entity.AudienceRating,
                AudienceVotes = entity.AudienceVotes,
                FetchedUtc = entity.FetchedUtc,
                Credits = entity
                    .Credits
                    .OrderBy(c => c.Position)
                    .Select(c => new SeriesPersonCredit(c.PersonId, c.Name, Enum.Parse<SeriesCreditRole>(c.Role)))
                    .ToList(),
                Companies = entity
                    .Companies
                    .OrderBy(c => c.Position)
                    .Select(c => new SeriesCompany(c.CompanyId, c.Name))
                    .ToList(),
            };
    }

    public async Task SaveAsync(CachedTvMetadata metadata, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(metadata.TmdbId);

        await using var db = await factory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .Set<TvMetadataEntity>()
            .FindAsync([metadata.TmdbId], cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = new()
            {
                TmdbId = metadata.TmdbId,
            };

            db.Add(entity);
        }
        else
        {
            await db
                .Set<TvMetadataCreditEntity>()
                .Where(c => c.TmdbId == metadata.TmdbId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            await db
                .Set<TvMetadataCompanyEntity>()
                .Where(c => c.TmdbId == metadata.TmdbId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        entity.TvdbId = metadata.TvdbId;
        entity.ImdbId = metadata.ImdbId;
        entity.AudienceRating = metadata.AudienceRating;
        entity.AudienceVotes = metadata.AudienceVotes;
        entity.FetchedUtc = metadata.FetchedUtc;

        db.AddRange(metadata.Credits.Select((c, position) => new TvMetadataCreditEntity
        {
            TmdbId = metadata.TmdbId,
            Position = position,
            PersonId = c.PersonId,
            Name = c.Name,
            Role = c.Role.ToString(),
        }));

        db.AddRange(metadata.Companies.Select((c, position) => new TvMetadataCompanyEntity
        {
            TmdbId = metadata.TmdbId,
            Position = position,
            CompanyId = c.CompanyId,
            Name = c.Name,
        }));

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
