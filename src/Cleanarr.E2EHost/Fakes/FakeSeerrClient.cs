using System.Net;

namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     A deterministic, in-memory <see cref="ISeerrClient" /> used only by the E2E host. It never makes a network call.
///     It returns a fixed status and its own request list, filtered to requests at or after <c>since</c> and newest
///     first as the real client returns them, or throws the caller-supplied exception for status and for history
///     separately. Each history call is recorded with its <c>since</c> value. It also serves a synthetic user list,
///     empty until a test sets one. A test can add a request, make history
///     fail, or make the client unconfigured after the host has started; every mutation is thread safe and belongs to
///     this instance only. Media record DELETEs are recorded with their media ID; a successful one removes that
///     record's requests, so later history reads reflect it, and <see cref="SetMediaDeleteFault" /> makes them fail,
///     time out, or answer 403 instead (each still recorded as sent).
/// </summary>
public sealed class FakeSeerrClient : ISeerrClient
{
    private readonly TimeSpan _delay;
    private readonly Lock _gate = new();
    private readonly ConcurrentQueue<DateTimeOffset?> _historyCalls = new();
    private readonly ConcurrentQueue<int> _mediaDeletes = new();
    private readonly List<SeerrMediaRequest> _requests;
    private readonly SeerrServerStatus _status;
    private readonly Exception? _statusException;
    private readonly DateTimeOffset _utcNow;
    private bool _configured = true;
    private Exception? _historyException;
    private FakeSeerrMediaDeleteFault _mediaDeleteFault;
    private IReadOnlyList<SeerrUser> _users = [];
    private Exception? _usersException;

    public FakeSeerrClient(
        DateTimeOffset utcNow,
        SeerrServerStatus status,
        Exception? statusException = null,
        Exception? historyException = null,
        TimeSpan delay = default,
        IEnumerable<SeerrMediaRequest>? requests = null)
    {
        ArgumentNullException.ThrowIfNull(status);

        _utcNow = utcNow;
        _status = status;
        _statusException = statusException;
        _historyException = historyException;
        _delay = delay;
        _requests = requests?.ToList() ?? [];
    }

    /// <summary>The <c>since</c> value of every history call, in call order.</summary>
    public IReadOnlyList<DateTimeOffset?> HistoryCalls => _historyCalls.ToArray();

    /// <summary>The media ID of every media record DELETE, in call order, faulted ones included.</summary>
    public IReadOnlyList<int> MediaDeletes => _mediaDeletes.ToArray();

    /// <summary>Every request this client holds, unfiltered, in insertion order.</summary>
    public IReadOnlyList<SeerrMediaRequest> Requests
    {
        get
        {
            lock (_gate)
                return _requests.ToArray();
        }
    }

    public bool IsConfigured
    {
        get
        {
            lock (_gate)
                return _configured;
        }
    }

    public async Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfNotConfigured();

        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        if (_statusException is not null)
            throw _statusException;

        return _status;
    }

    public async Task<SeerrRequestHistory> GetRequestHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default)
    {
        _historyCalls.Enqueue(since);
        ThrowIfNotConfigured();

        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<SeerrMediaRequest> requests;

        lock (_gate)
        {
            if (_historyException is not null)
                throw _historyException;

            requests = _requests
                .Where(request => since is null || request.RequestedUtc >= since.Value)
                .OrderByDescending(request => request.RequestedUtc)
                .ThenByDescending(request => request.RequestId)
                .ToArray();
        }

        return new(requests, _utcNow, since?.ToUniversalTime());
    }

    /// <summary>
    ///     Returns the configured synthetic users in ascending ID order, as the real client does, or throws the
    ///     configured exception. Gathering reads it only while a library's requester rule is on (design 09).
    /// </summary>
    public async Task<SeerrUserList> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfNotConfigured();

        await DelayAsync(cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<SeerrUser> users;

        lock (_gate)
        {
            if (_usersException is not null)
                throw _usersException;

            users = _users
                .OrderBy(static user => user.Id)
                .ToArray();
        }

        return new(users, _utcNow);
    }

    /// <summary>
    ///     Records one media record DELETE. With no fault it answers as Seerr does, 204 whether or not the record exists,
    ///     and removes every request on that record; a fault answers 500 or 403 or times out, and changes nothing.
    /// </summary>
    public Task<SeerrMediaRecordDeleteResult> DeleteMediaRecordAsync(
        int mediaId,
        CancellationToken cancellationToken = default)
    {
        // Faulted tasks, never a synchronous throw, as the real client's async method returns them.
        if (mediaId <= 0)
            return Task.FromException<SeerrMediaRecordDeleteResult>(
                new ArgumentOutOfRangeException(nameof(mediaId), mediaId, "A media ID must be positive."));

        if (!IsConfigured)
            return Task.FromException<SeerrMediaRecordDeleteResult>(new SeerrNotConfiguredException());

        // The real client never sends with an already-cancelled token, so nothing is recorded or removed.
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<SeerrMediaRecordDeleteResult>(cancellationToken);

        _mediaDeletes.Enqueue(mediaId);

        lock (_gate)
        {
            switch (_mediaDeleteFault)
            {
                case FakeSeerrMediaDeleteFault.Fail:
                    return Task.FromException<SeerrMediaRecordDeleteResult>(new HttpRequestException(
                        "Seerr returned HTTP status 500.",
                        null,
                        HttpStatusCode.InternalServerError));
                case FakeSeerrMediaDeleteFault.Forbidden:
                    return Task.FromException<SeerrMediaRecordDeleteResult>(new HttpRequestException(
                        "Seerr returned HTTP status 403.",
                        null,
                        HttpStatusCode.Forbidden));
                case FakeSeerrMediaDeleteFault.TimeOut:
                    return Task.FromException<SeerrMediaRecordDeleteResult>(
                        new HttpRequestException("The Seerr request timed out.", new TimeoutException()));
            }

            _requests.RemoveAll(request => request.MediaId == mediaId);
        }

        return Task.FromResult(SeerrMediaRecordDeleteResult.Deleted);
    }

    /// <summary>Makes every later media record DELETE fail in the given way, or succeed again with <c>None</c>.</summary>
    public void SetMediaDeleteFault(FakeSeerrMediaDeleteFault fault)
    {
        if (!Enum.IsDefined(fault))
            throw new ArgumentOutOfRangeException(nameof(fault), fault, "Unknown fault.");

        lock (_gate)
            _mediaDeleteFault = fault;
    }

    /// <summary>Replaces the synthetic Seerr users. There are none until a test sets them.</summary>
    public void SetUsers(IEnumerable<SeerrUser> users)
    {
        ArgumentNullException.ThrowIfNull(users);

        var list = users.ToArray();

        if (list
                .Select(static user => user.Id)
                .Distinct()
                .Count() !=
            list.Length)
            throw new ArgumentException("Seerr user IDs must be unique.", nameof(users));

        lock (_gate)
            _users = list;
    }

    /// <summary>Makes every later user-list call throw <paramref name="exception" />, or succeed again when null.</summary>
    public void SetUsersException(Exception? exception)
    {
        lock (_gate)
            _usersException = exception;
    }

    /// <summary>Adds a request, as if someone requested the item in Seerr after the host started.</summary>
    public void AddRequest(SeerrMediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            if (_requests.Any(existing => existing.RequestId == request.RequestId))
                throw new ArgumentException("A request with this ID already exists.", nameof(request));

            _requests.Add(request);
        }
    }

    /// <summary>Makes every later history call throw <paramref name="exception" />, or succeed again when null.</summary>
    public void SetHistoryException(Exception? exception)
    {
        lock (_gate)
            _historyException = exception;
    }

    /// <summary>
    ///     Makes the client behave like <see cref="UnconfiguredSeerrClient" /> (<see cref="IsConfigured" /> false and
    ///     every call throws <see cref="SeerrNotConfiguredException" />), or configured again.
    /// </summary>
    public void SetConfigured(bool configured)
    {
        lock (_gate)
            _configured = configured;
    }

    private void ThrowIfNotConfigured()
    {
        if (!IsConfigured)
            throw new SeerrNotConfiguredException();
    }

    private async Task DelayAsync(CancellationToken cancellationToken)
    {
        if (_delay > TimeSpan.Zero)
            await Task
                .Delay(_delay, cancellationToken)
                .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
    }
}
