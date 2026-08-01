namespace Cleanarr.Application.Correlation;

/// <summary>
///     Resolves a source-specific movie reference to a stable cross-service identity. Implementations
///     are expected to consult cached mappings first and fall back to low-confidence title/year
///     matching only as an explicit last resort.
/// </summary>
public interface IMovieIdentityCorrelator
{
    Task<MovieIdentityCorrelation> ResolveAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Resolves many references at once, calling <see cref="ResolveAsync" /> at most once per distinct
    ///     reference even when the same reference (e.g., the same Tautulli/Plex rating key) appears many
    ///     times, such as repeated watch-history events for one movie. Callers that already de-duplicate a
    ///     batch of duplicate history events benefit from this without any per-reference bookkeeping of
    ///     their own.
    /// </summary>
    async Task<IReadOnlyDictionary<SourceMovieReference, MovieIdentityCorrelation>> ResolveManyAsync(
        IReadOnlyCollection<SourceMovieReference> references,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(references);

        var distinctReferences = references
            .Distinct()
            .ToList();

        var resolutions = await Task
            .WhenAll(distinctReferences.Select(async reference => (Reference: reference,
                Correlation: await ResolveAsync(reference, cancellationToken)
                    .ConfigureAwait(false))))
            .ConfigureAwait(false);

        return resolutions.ToDictionary(r => r.Reference, r => r.Correlation);
    }
}
