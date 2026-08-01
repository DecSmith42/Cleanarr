namespace Cleanarr.Application.Correlation;

/// <summary>How confidently a source reference was correlated to a stable movie identity.</summary>
public enum CorrelationConfidence
{
    /// <summary>No stable identity could be determined; the reference must be treated as protected.</summary>
    Unresolved,

    /// <summary>Resolved only through an explicit, ambiguity-prone title/year fallback match.</summary>
    LowConfidenceFallback,

    /// <summary>Resolved through a stable identifier (TMDb/IMDb ID or a previously verified cached mapping).</summary>
    Confirmed,
}

/// <summary>
///     The result of attempting to correlate a source-specific movie reference to a stable
///     <see cref="MovieIdentity" />. <see cref="Identity" /> is only ever null when
///     <see cref="Confidence" /> is <see cref="CorrelationConfidence.Unresolved" />, so callers can rely on
///     its presence for any resolved confidence level.
/// </summary>
public sealed record MovieIdentityCorrelation
{
    private MovieIdentityCorrelation() { }

    public SourceMovieReference Source { get; private init; } = null!;

    public MovieIdentity? Identity { get; private init; }

    public CorrelationConfidence Confidence { get; private init; }

    public DateTimeOffset? LastVerifiedUtc { get; private init; }

    public static MovieIdentityCorrelation Resolved(
        SourceMovieReference source,
        MovieIdentity identity,
        CorrelationConfidence confidence,
        DateTimeOffset? lastVerifiedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (confidence == CorrelationConfidence.Unresolved)
            throw new ArgumentException("A resolved correlation cannot use Unresolved confidence.", nameof(confidence));

        return new()
        {
            Source = source,
            Identity = identity,
            Confidence = confidence,
            LastVerifiedUtc = lastVerifiedUtc,
        };
    }

    public static MovieIdentityCorrelation Unresolved(SourceMovieReference source) =>
        new()
        {
            Source = source,
            Identity = null,
            Confidence = CorrelationConfidence.Unresolved,
        };
}
