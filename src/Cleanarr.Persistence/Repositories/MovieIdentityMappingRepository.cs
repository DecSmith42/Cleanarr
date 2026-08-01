namespace Cleanarr.Persistence.Repositories;

/// <summary>
///     EF Core/SQLite-backed cache of resolved cross-service movie identity mappings. Stores only stable
///     identifiers and correlation metadata, never credentials or individual user activity.
/// </summary>
public sealed class MovieIdentityMappingRepository(IDbContextFactory<CleanarrDbContext> dbContextFactory)
    : IMovieIdentityMappingCache
{
    public async Task<CachedMovieIdentityMapping?> TryGetAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);

        var sourceName = reference.Source.ToString();

        await using var db = await dbContextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .MovieIdentityMappings
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Source == sourceName && m.SourceId == reference.SourceId, cancellationToken)
            .ConfigureAwait(false);

        return entity is null
            ? null
            : ToCachedMapping(entity);
    }

    public async Task SaveAsync(CachedMovieIdentityMapping mapping, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);

        if (mapping.Confidence == CorrelationConfidence.Unresolved)
            throw new ArgumentException("Only resolved mappings may be cached.", nameof(mapping));

        var sourceName = mapping.Source.Source.ToString();

        await using var db = await dbContextFactory
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        var entity = await db
            .MovieIdentityMappings
            .FirstOrDefaultAsync(m => m.Source == sourceName && m.SourceId == mapping.Source.SourceId,
                cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = new()
            {
                Id = Guid.NewGuid(),
                Source = sourceName,
                SourceId = mapping.Source.SourceId,
            };

            db.MovieIdentityMappings.Add(entity);
        }

        entity.TmdbId = mapping.Identity.TmdbId;
        entity.ImdbId = mapping.Identity.ImdbId;
        entity.RadarrId = mapping.Identity.RadarrId;
        entity.PlexRatingKey = mapping.Identity.PlexRatingKey;
        entity.Confidence = mapping.Confidence.ToString();
        entity.LastVerifiedUtc = mapping.LastVerifiedUtc;

        await db
            .SaveChangesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static CachedMovieIdentityMapping ToCachedMapping(MovieIdentityMappingEntity entity) =>
        new()
        {
            Source = new()
            {
                Source = Enum.Parse<MovieSource>(entity.Source),
                SourceId = entity.SourceId,
            },
            Identity = new()
            {
                TmdbId = entity.TmdbId,
                ImdbId = entity.ImdbId,
                RadarrId = entity.RadarrId,
                PlexRatingKey = entity.PlexRatingKey,
            },
            Confidence = Enum.Parse<CorrelationConfidence>(entity.Confidence),
            LastVerifiedUtc = entity.LastVerifiedUtc,
        };
}
