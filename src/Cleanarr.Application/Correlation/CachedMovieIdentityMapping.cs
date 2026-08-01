namespace Cleanarr.Application.Correlation;

/// <summary>
///     A cached, previously resolved mapping from a source-specific movie reference to a stable
///     identity, persisted so repeated correlation lookups do not need to re-resolve an already
///     confirmed or fallback-matched movie.
/// </summary>
public sealed record CachedMovieIdentityMapping
{
    public required SourceMovieReference Source { get; init; }

    public required MovieIdentity Identity { get; init; }

    /// <summary>Must not be <see cref="CorrelationConfidence.Unresolved" />; only resolved mappings are cached.</summary>
    public required CorrelationConfidence Confidence { get; init; }

    public DateTimeOffset? LastVerifiedUtc { get; init; }
}
