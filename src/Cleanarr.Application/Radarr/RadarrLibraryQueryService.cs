namespace Cleanarr.Application.Radarr;

/// <summary>
///     Builds the display-only Radarr inventory view: every Radarr movie with the Tautulli plays recorded in
///     the trailing year, matched by normalized title and release year. The match is for display only and
///     never feeds ranking, protection, or deletion, which use stable-ID correlation instead. Radarr and
///     Tautulli are queried independently, so a Tautulli failure keeps the inventory and reports the failing
///     source, and watch statistics that cannot be matched unambiguously stay unknown rather than zero.
/// </summary>
public interface IRadarrLibraryQueryService
{
    Task<RadarrLibraryOverview> GetLibraryAsync(CancellationToken cancellationToken = default);
}

/// <summary>
///     Default <see cref="IRadarrLibraryQueryService" />. Fetches Radarr directly on every call (rather than
///     through the per-scope memoized <see cref="IRadarrInventoryProvider" />) so an explicit page refresh
///     always observes the current inventory.
/// </summary>
public sealed partial class RadarrLibraryQueryService(
    IRadarrClient radarrClient,
    ITautulliClient tautulliClient,
    IClock clock
) : IRadarrLibraryQueryService
{
    public static readonly TimeSpan WatchWindow = TimeSpan.FromDays(365);

    public async Task<RadarrLibraryOverview> GetLibraryAsync(CancellationToken cancellationToken = default)
    {
        var asOfUtc = clock.UtcNow;
        var windowStartUtc = asOfUtc - WatchWindow;

        var inventoryTask = GetInventoryAsync(cancellationToken);
        var historyTask = GetHistoryAsync(windowStartUtc, asOfUtc, cancellationToken);

        await Task
            .WhenAll(inventoryTask, historyTask)
            .ConfigureAwait(false);

        var (movies, inventoryFailure) = await inventoryTask.ConfigureAwait(false);
        var (history, historyFailure) = await historyTask.ConfigureAwait(false);

        var failures = new List<RadarrLibrarySourceFailure>();

        if (inventoryFailure is not null)
            failures.Add(inventoryFailure);

        if (historyFailure is not null)
            failures.Add(historyFailure);

        return new()
        {
            Movies = movies is null
                ? []
                : BuildMovies(movies, history),
            InventoryAvailable = movies is not null,
            WatchHistoryAvailable = history is not null,
            Failures = failures,
            WatchWindowStartUtc = windowStartUtc,
            AsOfUtc = asOfUtc,
        };
    }

    private async Task<(IReadOnlyList<RadarrMovie>? Movies, RadarrLibrarySourceFailure? Failure)>
        GetInventoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            var movies = await radarrClient
                .GetMoviesAsync(cancellationToken)
                .ConfigureAwait(false);

            return (movies, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, Failure(RankingInputGatherer.SourceNames.Radarr, ex));
        }
    }

    private async Task<(IReadOnlyList<TautulliHistoryRecord>? History, RadarrLibrarySourceFailure? Failure)>
        GetHistoryAsync(DateTimeOffset windowStartUtc, DateTimeOffset asOfUtc, CancellationToken cancellationToken)
    {
        // Query one day past "now" so plays recorded earlier today are included regardless of the local/UTC
        // date boundary Tautulli applies to its inclusive range; exact instants are filtered afterwards.
        var after = DateOnly.FromDateTime(windowStartUtc.UtcDateTime);
        var before = DateOnly.FromDateTime(asOfUtc.UtcDateTime.AddDays(1));

        try
        {
            var history = await tautulliClient
                .GetMovieHistoryAsync(after, before, cancellationToken)
                .ConfigureAwait(false);

            var windowStart = windowStartUtc.ToUnixTimeSeconds();
            var windowEnd = asOfUtc.ToUnixTimeSeconds();

            return (history
                .Where(record => string.Equals(record.MediaType, "movie", StringComparison.OrdinalIgnoreCase) &&
                                 record.Date >= windowStart &&
                                 record.Date <= windowEnd)
                .ToList(), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, Failure(RankingInputGatherer.SourceNames.Tautulli, ex));
        }
    }

    private static List<RadarrLibraryMovie> BuildMovies(
        IReadOnlyList<RadarrMovie> movies,
        IReadOnlyList<TautulliHistoryRecord>? history)
    {
        // A title/year shared by more than one Radarr movie cannot be attributed to either of them.
        var radarrKeyCounts = movies
            .Select(movie => TryCreateKey(movie.Title, movie.Year))
            .OfType<TitleYearKey>()
            .CountBy(key => key)
            .ToDictionary();

        var playsByKey = history?
            .Select(record => (Key: TryCreateKey(record.Title, record.Year), Record: record))
            .Where(entry => entry.Key is not null)
            .GroupBy(entry => entry.Key!.Value, entry => entry.Record)
            .ToDictionary(group => group.Key, group => group.ToList());

        return
        [
            .. movies.Select(movie =>
            {
                var file = RadarrMovieMapper.MapFileState(movie);
                var key = TryCreateKey(movie.Title, movie.Year);

                var match = playsByKey is null
                    ? RadarrWatchMatch.HistoryUnavailable
                    : key is { } matchKey && radarrKeyCounts[matchKey] == 1
                        ? RadarrWatchMatch.Matched
                        : RadarrWatchMatch.Ambiguous;

                var plays = match == RadarrWatchMatch.Matched &&
                            playsByKey!.TryGetValue(key!.Value, out var records)
                    ? records
                    : [];

                return new RadarrLibraryMovie
                {
                    RadarrId = movie.Id,
                    TmdbId = movie.TmdbId > 0
                        ? movie.TmdbId
                        : null,
                    Title = movie.Title,
                    Year = movie.Year > 0
                        ? movie.Year
                        : null,
                    Monitored = movie.Monitored,
                    HasFile = file.HasFile,
                    FileSizeBytes = file.HasFile
                        ? file.FileSizeBytes
                        : null,
                    AddedUtc = file.AddedUtc,
                    WatchMatch = match,
                    PlaysInWindow = match == RadarrWatchMatch.Matched
                        ? plays.Count
                        : null,
                    LastWatchedUtc = plays.Count == 0
                        ? null
                        : DateTimeOffset.FromUnixTimeSeconds(plays.Max(record => record.Date)),
                };
            }),
        ];
    }

    private static TitleYearKey? TryCreateKey(string? title, int? year)
    {
        if (string.IsNullOrWhiteSpace(title) || year is not > 0)
            return null;

        var normalizedTitle = NonAlphanumericPattern()
            .Replace(title, string.Empty)
            .ToLowerInvariant();

        return normalizedTitle.Length == 0
            ? null
            : new TitleYearKey(normalizedTitle, year.Value);
    }

    private static RadarrLibrarySourceFailure Failure(string source, Exception ex) =>
        new()
        {
            Source = source,
            ErrorMessage = ex.Message is { Length: > 0 } message
                ? message
                : ex.GetType()
                    .Name,
        };

    [GeneratedRegex("[^a-zA-Z0-9]")]
    private static partial Regex NonAlphanumericPattern();

    private readonly record struct TitleYearKey(string Title, int Year);
}

/// <summary>The Radarr inventory with display-only Tautulli watch statistics.</summary>
public sealed record RadarrLibraryOverview
{
    public required IReadOnlyList<RadarrLibraryMovie> Movies { get; init; }

    /// <summary>False when Radarr could not be queried; <see cref="Movies" /> is then empty, not a real result.</summary>
    public required bool InventoryAvailable { get; init; }

    /// <summary>False when Tautulli could not be queried; every movie's watch statistics are then unknown.</summary>
    public required bool WatchHistoryAvailable { get; init; }

    public required IReadOnlyList<RadarrLibrarySourceFailure> Failures { get; init; }

    public required DateTimeOffset WatchWindowStartUtc { get; init; }

    public required DateTimeOffset AsOfUtc { get; init; }
}

/// <summary>One Radarr movie with its display-only watch statistics for the trailing year.</summary>
public sealed record RadarrLibraryMovie
{
    public required int RadarrId { get; init; }

    public int? TmdbId { get; init; }

    public required string Title { get; init; }

    public int? Year { get; init; }

    public required bool Monitored { get; init; }

    public required bool HasFile { get; init; }

    public long? FileSizeBytes { get; init; }

    public DateTimeOffset? AddedUtc { get; init; }

    public required RadarrWatchMatch WatchMatch { get; init; }

    /// <summary>
    ///     Plays matched by title and year inside the watch window. Zero means no matching plays in the
    ///     complete window; null means the plays are unknown (see <see cref="WatchMatch" />).
    /// </summary>
    public int? PlaysInWindow { get; init; }

    public DateTimeOffset? LastWatchedUtc { get; init; }
}

/// <summary>How a Radarr movie's display-only watch statistics were resolved.</summary>
public enum RadarrWatchMatch
{
    /// <summary>The movie's title and year identify it uniquely; its plays were counted.</summary>
    Matched,

    /// <summary>Tautulli history could not be retrieved, so plays are unknown.</summary>
    HistoryUnavailable,

    /// <summary>
    ///     The movie has no usable title/year, or shares it with another Radarr movie, so plays cannot be
    ///     attributed to it.
    /// </summary>
    Ambiguous,
}

/// <summary>A source that failed independently while building the Radarr inventory view.</summary>
public sealed record RadarrLibrarySourceFailure
{
    public required string Source { get; init; }

    public required string ErrorMessage { get; init; }
}
