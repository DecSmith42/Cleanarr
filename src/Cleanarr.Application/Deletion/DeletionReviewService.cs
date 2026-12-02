using Cleanarr.Application.Automation;
using Cleanarr.Sonarr;

namespace Cleanarr.Application.Deletion;

/// <summary>
///     What Cleanarr found when it looked up an unresolved attempt's target in Radarr or Sonarr. It is advice for the
///     admin only: Cleanarr never resolves an attempt on its own.
/// </summary>
public enum DeletionReviewHint
{
    /// <summary>The manager still has the record, with the same stable identity.</summary>
    RecordPresent,

    /// <summary>The manager has no record with that ID.</summary>
    RecordNotFound,

    /// <summary>The manager has a record with that ID, but for other media.</summary>
    RecordChanged,

    /// <summary>The manager could not be read.</summary>
    CouldNotCheck,
}

/// <summary>
///     The admin review flow for deletion attempts whose outcome is unknown or may be partial. Every reader of the
///     unresolved set goes through this service, because only it knows which Pending entries are still held by a live
///     attempt in this process.
/// </summary>
public interface IDeletionReviewService
{
    /// <summary>
    ///     Returns the unresolved attempts, oldest first, with no row limit: a Pending entry not held by a live attempt
    ///     in this process (whatever its age), or a Failed entry with the DELETE sent, with no review. A null
    ///     <paramref name="library" /> means every library.
    /// </summary>
    Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedAsync(
        AutomationLibrary? library = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Looks each attempt's target up in Radarr or Sonarr, reading each manager's catalog at most once. Any failure
    ///     gives <see cref="DeletionReviewHint.CouldNotCheck" />; nothing here throws for a source failure.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, DeletionReviewHint>> GetHintsAsync(
        IReadOnlyList<DeletionAuditEntry> entries,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Records the admin's review of one unresolved attempt. Throws <see cref="DeletionReviewRejectedException" />
    ///     when the attempt is still running in this process, needs no review, or was already reviewed.
    /// </summary>
    Task ReviewAsync(Guid auditId, DeletionAuditResolution resolution, CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IDeletionReviewService" />.</summary>
internal sealed class DeletionReviewService(
    IDeletionAuditStore store,
    ILiveDeletionAttempts liveAttempts,
    IRadarrClient radarr,
    ISonarrClient sonarr,
    IClock clock
) : IDeletionReviewService
{
    public async Task<IReadOnlyList<DeletionAuditEntry>> GetUnresolvedAsync(
        AutomationLibrary? library = null,
        CancellationToken cancellationToken = default)
    {
        var kinds = library is { } value
            ? DeletionAttemptResolution.KindsFor(value)
            : null;

        var entries = await store
            .GetUnresolvedSentAttemptsAsync(kinds, cancellationToken)
            .ConfigureAwait(false);

        // After the query: an attempt that registers after the snapshot wrote its pending entry after the query too,
        // so it cannot be in the result. One that ends between the two reads looks stuck for this read only, which
        // fails closed.
        var live = liveAttempts.Snapshot();

        return entries
            .Where(entry => entry.Outcome != DeletionAuditOutcome.Pending || !live.Contains(entry.Id))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, DeletionReviewHint>> GetHintsAsync(
        IReadOnlyList<DeletionAuditEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var hints = new Dictionary<Guid, DeletionReviewHint>();

        if (entries.Count == 0)
            return hints;

        var movies = entries.Any(entry => entry.MediaKind == DeletionMediaKind.Movie)
            ? await TryReadAsync(async () => (await radarr
                        .GetMoviesAsync(cancellationToken)
                        .ConfigureAwait(false))
                    .GroupBy(movie => movie.Id)
                    .ToDictionary(group => group.Key, group => group.ToList()),
                cancellationToken)
            : null;

        var series = entries.Any(entry => entry.MediaKind is DeletionMediaKind.Series or DeletionMediaKind.Season)
            ? await TryReadAsync(async () => (await sonarr
                        .GetSeriesAsync(cancellationToken)
                        .ConfigureAwait(false))
                    .GroupBy(item => item.Id)
                    .ToDictionary(group => group.Key, group => group.ToList()),
                cancellationToken)
            : null;

        foreach (var entry in entries)
            hints[entry.Id] = entry.MediaKind switch
            {
                DeletionMediaKind.Movie => HintForMovie(entry, movies),
                // A season entry's hint is about its series record; the page says to check the season's files.
                DeletionMediaKind.Series or DeletionMediaKind.Season => HintForSeries(entry, series),
                _ => DeletionReviewHint.CouldNotCheck,
            };

        return hints;
    }

    public async Task ReviewAsync(
        Guid auditId,
        DeletionAuditResolution resolution,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(resolution))
            throw new ArgumentOutOfRangeException(nameof(resolution), resolution, "Unknown review resolution.");

        // A live attempt has not finished, so there is nothing to review yet. A Pending entry that is not live is
        // accepted at once, whatever its age.
        if (liveAttempts
            .Snapshot()
            .Contains(auditId))
            throw new DeletionReviewRejectedException(
                "This deletion attempt is still running. Review it once it has finished.");

        await store
            .AddReviewAsync(new(auditId, resolution, clock.UtcNow), cancellationToken)
            .ConfigureAwait(false);
    }

    private static DeletionReviewHint HintForMovie(
        DeletionAuditEntry entry,
        Dictionary<int, List<RadarrMovie>>? movies)
    {
        if (movies is null)
            return DeletionReviewHint.CouldNotCheck;

        if (!movies.TryGetValue(entry.ManagerId, out var matches))
            return DeletionReviewHint.RecordNotFound;

        // Two records with one ID is a response Cleanarr cannot interpret, and Radarr reports a missing TMDb ID as 0.
        if (matches.Count != 1 || Known(entry.TmdbId) is not { } tmdbId || Known(matches[0].TmdbId) is not { } current)
            return DeletionReviewHint.CouldNotCheck;

        return current == tmdbId
            ? DeletionReviewHint.RecordPresent
            : DeletionReviewHint.RecordChanged;
    }

    /// <summary>A stable ID, or null when it is missing: Radarr and Sonarr report an unavailable ID as 0.</summary>
    private static int? Known(int? id) =>
        id is > 0
            ? id
            : null;

    private static DeletionReviewHint HintForSeries(
        DeletionAuditEntry entry,
        Dictionary<int, List<SonarrSeries>>? series)
    {
        if (series is null)
            return DeletionReviewHint.CouldNotCheck;

        if (!series.TryGetValue(entry.ManagerId, out var matches))
            return DeletionReviewHint.RecordNotFound;

        if (matches.Count != 1)
            return DeletionReviewHint.CouldNotCheck;

        // Only positive IDs on both sides are compared, as SeriesDeletionRevalidator does.
        var (tvdb, tmdb) = (Known(entry.TvdbId), Known(entry.TmdbId));
        var (currentTvdb, currentTmdb) = (Known(matches[0].TvdbId), Known(matches[0].TmdbId));

        // A stable ID known on both sides that differs means other media. A side with no ID says nothing.
        var tvdbDiffers = tvdb is not null && currentTvdb is not null && currentTvdb != tvdb;
        var tmdbDiffers = tmdb is not null && currentTmdb is not null && currentTmdb != tmdb;

        if (tvdbDiffers || tmdbDiffers)
            return DeletionReviewHint.RecordChanged;

        // With no known ID left to compare, Cleanarr cannot tell whether it is the same series.
        var anyMatch = (tvdb is not null && currentTvdb == tvdb) || (tmdb is not null && currentTmdb == tmdb);

        return anyMatch
            ? DeletionReviewHint.RecordPresent
            : DeletionReviewHint.CouldNotCheck;
    }

    private static async Task<T?> TryReadAsync<T>(Func<Task<T>> read, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await read()
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A hint is advice only; any failure reads as "could not check", with no source detail.
            return null;
        }
    }
}
