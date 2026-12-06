namespace Cleanarr.Application.Requests;

/// <summary>
///     One requester of one item: the requester's Seerr user ID and the earliest and latest of that requester's counted
///     requests for the item (design 09 §4.1). User activity data held in memory for one ranking run: never log it,
///     persist it, or put it in a message. <see cref="ToString" /> prints nothing about it.
/// </summary>
/// <param name="RequesterId">The Seerr user ID, or null when Seerr did not supply one.</param>
/// <param name="EarliestRequestedUtc">The requester's earliest counted request for the item.</param>
/// <param name="LatestRequestedUtc">The requester's latest counted request for the item.</param>
public sealed record RequesterRequests(
    int? RequesterId,
    DateTimeOffset EarliestRequestedUtc,
    DateTimeOffset LatestRequestedUtc
)
{
    public override string ToString() => nameof(RequesterRequests);
}

/// <summary>Why a requester could not be matched to exactly one Tautulli user that keeps history (design 09 §4.2).</summary>
public enum RequesterMatchFailure
{
    /// <summary>The request carries no requester ID.</summary>
    NoRequesterId,

    /// <summary>The Seerr user list does not contain the requester.</summary>
    SeerrUserMissing,

    /// <summary>The Seerr user has no Plex account link. Local, Jellyfin and Emby users land here.</summary>
    NoPlexAccount,

    /// <summary>Another Seerr user has the same Plex account, so neither can be told apart.</summary>
    AmbiguousPlexAccount,

    /// <summary>No Tautulli user has that Plex account.</summary>
    NotInTautulli,

    /// <summary>The Tautulli user's history is not kept, so an absence of plays means nothing.</summary>
    HistoryNotKept,
}

/// <summary>
///     Matches Seerr requesters to Plex accounts through the two user lists of one ranking run (design 09 §4.2): by
///     Seerr's <c>plexId</c> against Tautulli's <c>user_id</c>, never by name or email. Holds per-user data in memory for
///     that run only; nothing it holds is ever logged or persisted.
/// </summary>
public sealed class RequesterAccountMatcher
{
    private readonly HashSet<long> _ambiguousAccounts = [];
    private readonly Dictionary<int, SeerrUser> _seerrUsers = [];
    private readonly Dictionary<long, bool> _tautulliKeepsHistory = [];

    /// <summary>Builds the matcher.</summary>
    /// <param name="seerrUsers">The complete Seerr user list.</param>
    /// <param name="tautulliUsers">The complete Tautulli user list.</param>
    public RequesterAccountMatcher(SeerrUserList seerrUsers, IReadOnlyList<TautulliUser> tautulliUsers)
    {
        ArgumentNullException.ThrowIfNull(seerrUsers);
        ArgumentNullException.ThrowIfNull(tautulliUsers);

        var accountOwners = new Dictionary<long, int>();
        var repeatedIds = new HashSet<int>();

        foreach (var user in seerrUsers.Users)
        {
            if (user.PlexAccountId is { } account && !accountOwners.TryAdd(account, user.Id))
                _ambiguousAccounts.Add(account);

            // The client guarantees unique IDs; a repeated ID, however often it repeats, is treated as a missing user
            // rather than trusted.
            if (repeatedIds.Contains(user.Id))
                continue;

            if (!_seerrUsers.TryAdd(user.Id, user))
            {
                _seerrUsers.Remove(user.Id);
                repeatedIds.Add(user.Id);
            }
        }

        var duplicateTautulliAccounts = new HashSet<long>();

        foreach (var user in tautulliUsers)
            if (!_tautulliKeepsHistory.TryAdd(user.PlexAccountId, user.KeepsHistory))
                duplicateTautulliAccounts.Add(user.PlexAccountId);

        // The client rejects repeats too; one that gets here cannot be told apart, so it matches nobody.
        _ambiguousAccounts.UnionWith(duplicateTautulliAccounts);
    }

    /// <summary>
    ///     The Plex account of <paramref name="seerrUserId" />, or why there is none. Exactly one of the two results is
    ///     set.
    /// </summary>
    public (long? PlexAccountId, RequesterMatchFailure? Failure) Match(int? seerrUserId)
    {
        if (seerrUserId is not { } id)
            return (null, RequesterMatchFailure.NoRequesterId);

        if (!_seerrUsers.TryGetValue(id, out var user))
            return (null, RequesterMatchFailure.SeerrUserMissing);

        if (user.PlexAccountId is not { } account)
            return (null, RequesterMatchFailure.NoPlexAccount);

        if (_ambiguousAccounts.Contains(account))
            return (null, RequesterMatchFailure.AmbiguousPlexAccount);

        if (!_tautulliKeepsHistory.TryGetValue(account, out var keepsHistory))
            return (null, RequesterMatchFailure.NotInTautulli);

        return keepsHistory
            ? (account, null)
            : (null, RequesterMatchFailure.HistoryNotKept);
    }

    public override string ToString() => nameof(RequesterAccountMatcher);
}

/// <summary>
///     The run-wide counts the gatherers log at debug level (design 09 §6.4): requesters, matched, and unmatched by
///     reason. Counts only; it never holds an ID, a title or an item's watch state.
/// </summary>
public sealed class RequesterWatchTally
{
    private readonly Dictionary<RequesterMatchFailure, int> _unmatched = [];

    /// <summary>Every requester counted, once per item it requested.</summary>
    public int Requesters { get; private set; }

    /// <summary>Requesters matched to a Plex account.</summary>
    public int Matched { get; private set; }

    /// <summary>Unmatched requesters with <paramref name="reason" />.</summary>
    public int Unmatched(RequesterMatchFailure reason) =>
        _unmatched.GetValueOrDefault(reason);

    internal void Add(RequesterMatchFailure? failure)
    {
        Requesters++;

        if (failure is { } reason)
            _unmatched[reason] = Unmatched(reason) + 1;
        else
            Matched++;
    }
}

/// <summary>
///     Turns one item's requesters, the run's matcher and the item's viewing accounts into a
///     <see cref="RequesterWatchSummary" /> (design 09 §4.6). Each requester falls into the first bucket that applies:
///     <c>Unmatched</c>, <c>Watched</c> (a play in the lookback window), <c>TooRecent</c> (latest counted request newer
///     than the minimum request age, a future-dated one included), <c>RequestBeforeLookback</c> (earliest counted request
///     before the window start), otherwise <c>NotWatched</c>.
/// </summary>
public static class RequesterWatchSummaryBuilder
{
    /// <summary>Builds the summary of one item whose requests, user lists and watch data are all available.</summary>
    /// <param name="requesters">The item's requesters.</param>
    /// <param name="matcher">The run's matcher.</param>
    /// <param name="viewerAccounts">The Plex accounts with at least one play of the item in the lookback window.</param>
    /// <param name="windowStartUtc">The watch lookback window's start.</param>
    /// <param name="asOfUtc">The run's pinned instant.</param>
    /// <param name="minimumRequestAge">The policy's minimum request age.</param>
    /// <param name="tally">Run-wide counts for the debug log, or null.</param>
    public static RequesterWatchSummary Build(
        IReadOnlyList<RequesterRequests> requesters,
        RequesterAccountMatcher matcher,
        IReadOnlySet<long> viewerAccounts,
        DateTimeOffset windowStartUtc,
        DateTimeOffset asOfUtc,
        TimeSpan minimumRequestAge,
        RequesterWatchTally? tally = null)
    {
        ArgumentNullException.ThrowIfNull(requesters);
        ArgumentNullException.ThrowIfNull(matcher);
        ArgumentNullException.ThrowIfNull(viewerAccounts);

        int notWatched = 0, watched = 0, tooRecent = 0, beforeLookback = 0, unmatched = 0;

        foreach (var requester in requesters)
        {
            var (account, failure) = matcher.Match(requester.RequesterId);
            tally?.Add(failure);

            if (account is not { } plexAccountId)
                unmatched++;
            else if (viewerAccounts.Contains(plexAccountId))
                watched++;
            else if (asOfUtc - requester.LatestRequestedUtc < minimumRequestAge ||
                     requester.LatestRequestedUtc > asOfUtc)
                tooRecent++;
            else if (requester.EarliestRequestedUtc < windowStartUtc)
                beforeLookback++;
            else
                notWatched++;
        }

        return new()
        {
            Requesters = requesters.Count,
            NotWatched = notWatched,
            Watched = watched,
            TooRecent = tooRecent,
            RequestBeforeLookback = beforeLookback,
            Unmatched = unmatched,
        };
    }
}

/// <summary>
///     The requester watch signal's run failures (design 09 §6.3). Each source name is defined once here and is also the
///     movie snapshots' source-timestamp key (README X8). Texts are fixed; an exception message is never persisted.
///     Every failure is <c>Blocking</c>, because each source is read only while that library's requester rule is on.
/// </summary>
public static class RequesterWatchFailures
{
    /// <summary>The Seerr user-list failure source and source-timestamp key.</summary>
    public const string SeerrUsersSource = "SeerrUsers";

    /// <summary>The Tautulli user-list failure source and source-timestamp key.</summary>
    public const string TautulliUsersSource = "TautulliUsers";

    public const string SeerrUsersUnavailableText = "Seerr user list unavailable.";

    public const string SeerrUsersPermissionText =
        "Seerr API key cannot read users' Plex accounts; it needs the Admin or Manage Users permission.";

    public const string TautulliUsersUnavailableText = "Tautulli user list unavailable.";

    public const string SeerrNotConfiguredText =
        "Seerr is not configured, so the requester watch signal cannot be computed.";

    /// <summary>A failed Seerr user-list read, a missing permission included.</summary>
    public static RankingRunSourceFailure SeerrUsersFailed(Exception exception, DateTimeOffset occurredUtc) =>
        new()
        {
            Source = SeerrUsersSource,
            ErrorMessage = exception is InvalidDataException
            {
                Message: SeerrMessages.CannotReadUserPlexAccounts,
            }
                ? SeerrUsersPermissionText
                : SeerrUsersUnavailableText,
            OccurredUtc = occurredUtc,
            Severity = SourceFailureSeverity.Blocking,
        };

    /// <summary>A failed Tautulli user-list read.</summary>
    public static RankingRunSourceFailure TautulliUsersFailed(DateTimeOffset occurredUtc) =>
        new()
        {
            Source = TautulliUsersSource,
            ErrorMessage = TautulliUsersUnavailableText,
            OccurredUtc = occurredUtc,
            Severity = SourceFailureSeverity.Blocking,
        };

    /// <summary>
    ///     Requested items with a Tautulli play in the window that carries no Plex account (no <c>user_id</c>, or
    ///     Tautulli's built-in Local user 0), so whether a requester played them is unknown and their summaries are
    ///     unavailable. Fixed text with a count only, under the <c>TautulliUsers</c> source; on movie snapshots its
    ///     timestamp key is null on exactly those movies.
    /// </summary>
    /// <param name="itemCount">The number of requested items affected.</param>
    /// <param name="items">The fixed item noun: <c>movie(s)</c> or <c>series</c>.</param>
    /// <param name="occurredUtc">The run instant.</param>
    public static RankingRunSourceFailure UnattributedPlays(int itemCount, string items, DateTimeOffset occurredUtc) =>
        new()
        {
            Source = TautulliUsersSource,
            ErrorMessage = string.Concat(
                "Some Tautulli plays carry no user, so the requester rule has insufficient data for ",
                itemCount.ToString(CultureInfo.InvariantCulture),
                " requested ",
                items,
                "."),
            OccurredUtc = occurredUtc,
            Severity = SourceFailureSeverity.Blocking,
        };

    /// <summary>Seerr is not configured while the requester rule is on, under the existing <c>Seerr</c> source.</summary>
    public static RankingRunSourceFailure SeerrNotConfigured(DateTimeOffset occurredUtc) =>
        new()
        {
            Source = SeerrRequestFailures.Source,
            ErrorMessage = SeerrNotConfiguredText,
            OccurredUtc = occurredUtc,
            Severity = SourceFailureSeverity.Blocking,
        };
}

/// <summary>
///     Reads the two user lists the requester watch signal needs. Each read is its own failure boundary in the
///     gatherers, and each runs at most once per ranking run, only while that library's requester rule is on.
/// </summary>
public interface IRequesterAccountSource
{
    /// <summary>Reads every Seerr user with its Plex account link. Throws rather than return an incomplete list.</summary>
    Task<SeerrUserList> GetSeerrUsersAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads every Tautulli user. Throws rather than return an incomplete or empty list.</summary>
    Task<IReadOnlyList<TautulliUser>> GetTautulliUsersAsync(CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IRequesterAccountSource" />: a pass-through to the two clients.</summary>
public sealed class RequesterAccountSource(ISeerrClient seerr, ITautulliClient tautulli) : IRequesterAccountSource
{
    public Task<SeerrUserList> GetSeerrUsersAsync(CancellationToken cancellationToken = default) =>
        seerr.GetUsersAsync(cancellationToken);

    public Task<IReadOnlyList<TautulliUser>> GetTautulliUsersAsync(CancellationToken cancellationToken = default) =>
        tautulli.GetUsersAsync(cancellationToken);
}

/// <summary>
///     The user lists of one ranking run, read only while the requester rule is on and the Seerr history is available.
///     Either list failing leaves <see cref="Matcher" /> null, and each failure is recorded once under its own source.
/// </summary>
internal sealed record RequesterAccounts(RequesterAccountMatcher? Matcher, bool SeerrUsersFailed, bool TautulliUsersFailed)
{
    /// <summary>
    ///     Reads both lists, each in its own failure boundary, records any failure, and builds the matcher when both
    ///     succeed. Only the caller's cancellation propagates.
    /// </summary>
    public static async Task<RequesterAccounts> ReadAsync(
        IRequesterAccountSource? source,
        DateTimeOffset asOfUtc,
        List<RankingRunSourceFailure> failures,
        CancellationToken cancellationToken)
    {
        SeerrUserList? seerrUsers = null;
        IReadOnlyList<TautulliUser>? tautulliUsers = null;

        try
        {
            seerrUsers = source is null
                ? throw new InvalidOperationException("No requester account source is registered.")
                : await source
                    .GetSeerrUsersAsync(cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            failures.Add(RequesterWatchFailures.SeerrUsersFailed(ex, asOfUtc));
        }

        try
        {
            tautulliUsers = source is null
                ? throw new InvalidOperationException("No requester account source is registered.")
                : await source
                    .GetTautulliUsersAsync(cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            failures.Add(RequesterWatchFailures.TautulliUsersFailed(asOfUtc));
        }

        return new(seerrUsers is not null && tautulliUsers is not null
                ? new RequesterAccountMatcher(seerrUsers, tautulliUsers)
                : null,
            seerrUsers is null,
            tautulliUsers is null);
    }

    /// <summary>
    ///     Logs the run's counts at debug level only: requesters, matched, and unmatched by reason. Never an ID, a title
    ///     or an item's watch state.
    /// </summary>
    public static void LogCounts(ILogger? logger, string library, RequesterWatchTally tally)
    {
        if (logger is null || !logger.IsEnabled(LogLevel.Debug))
            return;

        logger.LogDebug(
            "Requester watch ({Library}): {Requesters} requesters, {Matched} matched; unmatched: {NoRequesterId} " +
            "without an ID, {SeerrUserMissing} not in Seerr, {NoPlexAccount} without a Plex account, " +
            "{AmbiguousPlexAccount} sharing a Plex account, {NotInTautulli} not in Tautulli, {HistoryNotKept} " +
            "without kept history.",
            library,
            tally.Requesters,
            tally.Matched,
            tally.Unmatched(RequesterMatchFailure.NoRequesterId),
            tally.Unmatched(RequesterMatchFailure.SeerrUserMissing),
            tally.Unmatched(RequesterMatchFailure.NoPlexAccount),
            tally.Unmatched(RequesterMatchFailure.AmbiguousPlexAccount),
            tally.Unmatched(RequesterMatchFailure.NotInTautulli),
            tally.Unmatched(RequesterMatchFailure.HistoryNotKept));
    }
}
