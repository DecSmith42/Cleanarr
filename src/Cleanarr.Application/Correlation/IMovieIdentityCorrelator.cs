namespace Cleanarr.Application.Correlation;

/// <summary>
///     Resolves a source-specific movie reference to a stable cross-service identity. Implementations
///     are expected to consult cached mappings first and fall back to low-confidence title/year
///     matching only as an explicit last resort.
/// </summary>
public interface IMovieIdentityCorrelator
{
    /// <summary>
    ///     The most <see cref="ResolveAsync" /> calls <see cref="ResolveManyAsync" /> has in flight at once, so a cold
    ///     cache does not send hundreds of lookups to a source that serves only a few at a time.
    /// </summary>
    const int MaxConcurrentResolutions = 4;

    Task<MovieIdentityCorrelation> ResolveAsync(
        SourceMovieReference reference,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Resolves many references at once, calling <see cref="ResolveAsync" /> at most once per distinct
    ///     reference even when the same reference (e.g., the same Tautulli/Plex rating key) appears many
    ///     times, such as repeated watch-history events for one movie. Callers that already de-duplicate a
    ///     batch of duplicate history events benefit from this without any per-reference bookkeeping of
    ///     their own. At most <see cref="MaxConcurrentResolutions" /> calls run at once.
    /// </summary>
    async Task<IReadOnlyDictionary<SourceMovieReference, MovieIdentityCorrelation>> ResolveManyAsync(
        IReadOnlyCollection<SourceMovieReference> references,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(references);

        var distinctReferences = references
            .Distinct()
            .ToList();

        var resolutions = new ConcurrentDictionary<SourceMovieReference, MovieIdentityCorrelation>();

        await Parallel
            .ForEachAsync(distinctReferences,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = MaxConcurrentResolutions,
                    CancellationToken = cancellationToken,
                },
                async (reference, token) => resolutions[reference] = await ResolveAsync(reference, token)
                    .ConfigureAwait(false))
            .ConfigureAwait(false);

        return resolutions.ToDictionary();
    }
}
