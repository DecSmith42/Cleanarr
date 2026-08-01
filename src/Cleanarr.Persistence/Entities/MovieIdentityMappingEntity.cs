namespace Cleanarr.Persistence.Entities;

/// <summary>
///     EF Core entity caching a resolved cross-service movie identity mapping for a single source
///     reference. Deliberately carries no user activity or credential data: only stable movie
///     identifiers and correlation metadata.
/// </summary>
public sealed class MovieIdentityMappingEntity
{
    public Guid Id { get; set; }

    public string Source { get; set; } = string.Empty;

    public string SourceId { get; set; } = string.Empty;

    public int TmdbId { get; set; }

    public string? ImdbId { get; set; }

    public int? RadarrId { get; set; }

    public string? PlexRatingKey { get; set; }

    public string Confidence { get; set; } = string.Empty;

    public DateTimeOffset? LastVerifiedUtc { get; set; }
}
