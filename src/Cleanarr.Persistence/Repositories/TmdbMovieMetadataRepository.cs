namespace Cleanarr.Persistence.Repositories;

/// <summary>EF Core/SQLite-backed cache of application-owned TMDb movie metadata.</summary>
public sealed class TmdbMovieMetadataRepository(IDbContextFactory<CleanarrDbContext> dbContextFactory)
    : ITmdbMovieMetadataCache
{
    public async Task<CachedTmdbMovieMetadata?> TryGetAsync(
        int tmdbMovieId,
        CancellationToken cancellationToken = default)
    {
        if (tmdbMovieId <= 0)
            throw new ArgumentOutOfRangeException(nameof(tmdbMovieId), tmdbMovieId, "TMDb movie ID must be positive.");

        await using var db = await dbContextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .TmdbMovieMetadata
            .AsNoTracking()
            .Include(metadata => metadata.Credits)
            .Include(metadata => metadata.ProductionCompanies)
            .FirstOrDefaultAsync(metadata => metadata.TmdbMovieId == tmdbMovieId, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
            return null;

        return new()
        {
            TmdbMovieId = entity.TmdbMovieId,
            CachedUtc = entity.CachedUtc,
            Credits = new()
            {
                People = entity
                    .Credits
                    .OrderBy(credit => credit.Position)
                    .Select(credit => new MoviePersonCredit
                    {
                        TmdbPersonId = credit.TmdbPersonId,
                        DisplayName = credit.DisplayName,
                        Role = Enum.Parse<CreditRole>(credit.Role),
                    })
                    .ToList(),
                ProductionCompanyTmdbIds = entity
                    .ProductionCompanies
                    .OrderBy(company => company.Position)
                    .Select(company => company.TmdbProductionCompanyId)
                    .ToList(),
            },
        };
    }

    public async Task SaveAsync(CachedTmdbMovieMetadata metadata, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        if (metadata.TmdbMovieId <= 0)
            throw new ArgumentOutOfRangeException(nameof(metadata), "TMDb movie ID must be positive.");

        await using var db = await dbContextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        await using var transaction = await db
            .Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .TmdbMovieMetadata
            .FirstOrDefaultAsync(item => item.TmdbMovieId == metadata.TmdbMovieId, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = new()
            {
                TmdbMovieId = metadata.TmdbMovieId,
            };

            db.TmdbMovieMetadata.Add(entity);
        }
        else
        {
            await db
                .TmdbMovieCredits
                .Where(credit => credit.TmdbMovieId == metadata.TmdbMovieId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            await db
                .TmdbMovieProductionCompanies
                .Where(company => company.TmdbMovieId == metadata.TmdbMovieId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        entity.CachedUtc = metadata.CachedUtc;

        db.TmdbMovieCredits.AddRange(metadata.Credits.People.Select((credit, position) => new TmdbMovieCreditEntity
        {
            Id = Guid.NewGuid(),
            TmdbMovieId = metadata.TmdbMovieId,
            TmdbPersonId = credit.TmdbPersonId,
            DisplayName = credit.DisplayName,
            Role = credit.Role.ToString(),
            Position = position,
        }));

        db.TmdbMovieProductionCompanies.AddRange(
            metadata.Credits.ProductionCompanyTmdbIds.Select((companyId, position) =>
                new TmdbMovieProductionCompanyEntity
                {
                    Id = Guid.NewGuid(),
                    TmdbMovieId = metadata.TmdbMovieId,
                    TmdbProductionCompanyId = companyId,
                    Position = position,
                }));

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);

        await transaction
            .CommitAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
