namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, in-memory <see cref="ITmdbClient" /> used only by the E2E host. Never makes a
///     network call. Movie and TV metadata have separate stores even when their numeric IDs overlap.
/// </summary>
public sealed class FakeTmdbClient(
    IReadOnlyDictionary<int, TmdbMovieCredits> creditsByMovieId,
    IReadOnlyDictionary<int, TmdbMovieDetails> detailsByMovieId,
    Exception? creditsException = null,
    Exception? detailsException = null,
    TimeSpan delay = default
) : ITmdbClient
{
    public IReadOnlyDictionary<int, TmdbTvDetails> TvDetails { get; set; } = new Dictionary<int, TmdbTvDetails>();

    public IReadOnlyDictionary<int, TmdbTvExternalIds> TvExternalIds { get; set; } =
        new Dictionary<int, TmdbTvExternalIds>();

    public IReadOnlyDictionary<int, TmdbTvAggregateCredits> TvCredits { get; set; } =
        new Dictionary<int, TmdbTvAggregateCredits>();

    public Exception? TvException { get; set; }

    public TimeSpan TvDelay { get; set; }

    public Task<TmdbTvDetails> GetTvDetailsAsync(int tvId, CancellationToken cancellationToken = default) =>
        GetTvAsync(TvDetails, tvId, cancellationToken);

    public Task<TmdbTvExternalIds> GetTvExternalIdsAsync(int tvId, CancellationToken cancellationToken = default) =>
        GetTvAsync(TvExternalIds, tvId, cancellationToken);

    public Task<TmdbTvAggregateCredits> GetTvAggregateCreditsAsync(
        int tvId,
        CancellationToken cancellationToken = default) =>
        GetTvAsync(TvCredits, tvId, cancellationToken);

    public async Task<IReadOnlyList<TmdbTvSearchItem>> FindTvByTvdbIdAsync(
        int tvdbId,
        CancellationToken cancellationToken = default)
    {
        await DelayTvAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (TvException is not null)
            throw TvException;

        return TvExternalIds
            .Values
            .Where(ids => ids.TvdbId == tvdbId)
            .Select(ids => new TmdbTvSearchItem
            {
                Id = ids.Id,
                Name = TvDetails[ids.Id].Name,
            })
            .ToArray();
    }

    public Task<TmdbMovieSearchResult> SearchMoviesAsync(
        string query,
        int page = 1,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new TmdbMovieSearchResult
        {
            Page = page,
            Results = [],
            TotalPages = 0,
            TotalResults = 0,
        });

    public async Task<TmdbMovieDetails> GetMovieDetailsAsync(int movieId, CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (detailsException is not null)
            throw detailsException;

        if (!detailsByMovieId.TryGetValue(movieId, out var details))
            throw new InvalidOperationException($"No synthetic TMDb details configured for movie {movieId}.");

        return details;
    }

    public async Task<TmdbMovieCredits> GetMovieCreditsAsync(int movieId, CancellationToken cancellationToken = default)
    {
        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (creditsException is not null)
            throw creditsException;

        if (!creditsByMovieId.TryGetValue(movieId, out var credits))
            throw new InvalidOperationException($"No synthetic TMDb credits configured for movie {movieId}.");

        return credits;
    }

    public Task<TmdbProductionCompany> GetProductionCompanyAsync(
        int companyId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new TmdbProductionCompany
        {
            Id = companyId,
            Name = $"Synthetic Studio {companyId}",
        });

    private async Task<T> GetTvAsync<T>(
        IReadOnlyDictionary<int, T> source,
        int tvId,
        CancellationToken cancellationToken)
    {
        await DelayTvAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (TvException is not null)
            throw TvException;

        return source.TryGetValue(tvId, out var value)
            ? value
            : throw new InvalidOperationException($"No synthetic TV metadata configured for ID {tvId}.");
    }

    private Task DelayAsync(CancellationToken cancellationToken) =>
        delay > TimeSpan.Zero
            ? Task.Delay(delay, cancellationToken)
            : Task.CompletedTask;

    private Task DelayTvAsync(CancellationToken cancellationToken) =>
        TvDelay > TimeSpan.Zero
            ? Task.Delay(TvDelay, cancellationToken)
            : Task.CompletedTask;
}
