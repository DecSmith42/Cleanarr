namespace Cleanarr.Seerr;

/// <summary>
///     The Seerr client. Every read is a GET, so a 429 retry of a read is always safe. The one write,
///     <see cref="DeleteMediaRecordAsync" />, is sent exactly once and never retried, not even after a 429. No exception
///     message contains the base URL, the API key, a query string, a response body, a requester, a user, or a title; the
///     client has no logger.
/// </summary>
public sealed class SeerrClient : ISeerrClient
{
    // ADMIN (2) implies every permission; MANAGE_REQUESTS (16) and REQUEST_VIEW (16384) each let a caller see every
    // request. Without one, Seerr silently returns only the caller's own requests.
    private const long ViewAllRequestsPermissions = 2 | 16 | 16384;

    // ADMIN (2) or MANAGE_USERS (8). Without one, Seerr silently leaves plexId out of every user it lists.
    private const long ReadUserPlexLinksPermissions = 2 | 8;

    // ADMIN (2) or MANAGE_REQUESTS (16), which Seerr requires for DELETE media/{id}.
    private const long ManageRequestsPermissions = 2 | 16;

    private const string RedirectedWrite = "Seerr redirected the request, so its outcome is unknown.";

    private const string ViewAllRequestsRequired =
        "The Seerr API key cannot view every request, so request history would be incomplete.";

    private const string ReadUserPlexLinksRequired = SeerrMessages.CannotReadUserPlexAccounts;

    private const string CurrentUserPath = "api/v1/auth/me";
    private const string StatusPath = "api/v1/status";

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset EarliestRequestUtc = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly HttpClient _httpClient;
    private readonly int _maxRateLimitRetries;
    private readonly int _maxRequests;
    private readonly int _maxUsers;
    private readonly int _pageSize;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _timeProvider;

    public SeerrClient(HttpClient httpClient, IOptions<SeerrOptions> options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);

        var value = options.Value;

        _httpClient = httpClient;
        _pageSize = Math.Clamp(value.PageSize, SeerrOptions.MinPageSize, SeerrOptions.MaxPageSize);
        _maxRequests = Math.Clamp(value.MaxRequests, SeerrOptions.MinMaxRequests, SeerrOptions.MaxMaxRequests);
        _maxUsers = Math.Clamp(value.MaxUsers, SeerrOptions.MinMaxUsers, SeerrOptions.MaxMaxUsers);
        _maxRateLimitRetries = Math.Clamp(value.MaxRateLimitRetries, 0, SeerrOptions.MaxMaxRateLimitRetries);
        _timeout = value.Timeout >= SeerrOptions.MinTimeout && value.Timeout <= SeerrOptions.MaxTimeout
            ? value.Timeout
            : SeerrOptions.MaxTimeout;

        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsConfigured => true;

    public async Task<SeerrServerStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var status = await GetAsync<SeerrStatus>(StatusPath, cancellationToken)
            .ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(status.Version))
            throw new InvalidDataException("Seerr returned a status response without a version.");

        var user = await GetAsync<SeerrCurrentUser>(CurrentUserPath, cancellationToken)
            .ConfigureAwait(false);

        return new(status.Version.Trim(),
            CanViewAllRequests(user),
            CanReadUserPlexAccounts(user),
            (user.Permissions & ManageRequestsPermissions) != 0);
    }

    public async Task<SeerrMediaRecordDeleteResult> DeleteMediaRecordAsync(
        int mediaId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mediaId);

        // The record route only, never media/{id}/file, which deletes the media in Radarr or Sonarr.
        var path = string.Concat("api/v1/media/", mediaId.ToString(CultureInfo.InvariantCulture));

        // One request, never retried: unlike GetAsync, nothing here loops, so a 429 is a plain error status.
        return await SendWriteAsync(async token =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Delete, path);

                    using var response = await _httpClient
                        .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                        .ConfigureAwait(false);

                    // Before the status checks: a redirect says nothing about what Seerr did.
                    ThrowIfRedirected(response, path);

                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException(
                            $"Seerr returned HTTP status {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}.",
                            null,
                            response.StatusCode);

                    return response.StatusCode == HttpStatusCode.NoContent
                        ? SeerrMediaRecordDeleteResult.Deleted
                        : SeerrMediaRecordDeleteResult.UnexpectedSuccess;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     Fails a write whose answer is a redirect, or came from another request than the one this client sent. The
    ///     registered handler never follows redirects, so a 3xx arrives here; it says nothing about what Seerr did, so it
    ///     reads as unknown, never success or a plain error. The final-request check guards a handler that does follow
    ///     them, where a 303 turns the DELETE into a GET that can answer 200. The message names neither the address nor
    ///     the <c>Location</c> header.
    /// </summary>
    private void ThrowIfRedirected(HttpResponseMessage response, string path)
    {
        if ((int)response.StatusCode is >= 300 and <= 399)
            throw new InvalidDataException(RedirectedWrite);

        // A handler that follows redirects attaches the final request; with none attached, nothing was redirected.
        if (response.RequestMessage is not { } request)
            return;

        var expected = _httpClient.BaseAddress is { } baseAddress
            ? new Uri(baseAddress, path)
            : new Uri(path, UriKind.RelativeOrAbsolute);

        if (request.Method != HttpMethod.Delete || request.RequestUri != expected)
            throw new InvalidDataException(RedirectedWrite);
    }

    /// <summary>
    ///     Sends one write and translates its failures without exposing the URI or response text. An unsuccessful status
    ///     keeps its <see cref="HttpRequestException.StatusCode" />; a transport failure or timeout has none, because Seerr
    ///     may or may not have applied the request. A timeout also carries a <see cref="TimeoutException" /> with no
    ///     message as its inner exception, so a caller can record it as one.
    /// </summary>
    private static async Task<T> SendWriteAsync<T>(
        Func<CancellationToken, Task<T>> send,
        CancellationToken cancellationToken)
    {
        try
        {
            return await send(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException(exception.StatusCode is { } status
                    ? $"Seerr returned HTTP status {((int)status).ToString(CultureInfo.InvariantCulture)}."
                    : "The Seerr request failed.",
                null,
                exception.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The Seerr request was canceled.", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new HttpRequestException("The Seerr request timed out.", new TimeoutException());
        }
        catch (IOException)
        {
            throw new InvalidDataException("Seerr returned an incomplete response.");
        }
    }

    public async Task<SeerrRequestHistory> GetRequestHistoryAsync(
        DateTimeOffset? since,
        CancellationToken cancellationToken = default)
    {
        var retrievedUtc = _timeProvider.GetUtcNow();
        var sinceUtc = since?.ToUniversalTime();

        await RequirePermissionAsync(ViewAllRequestsPermissions, ViewAllRequestsRequired, cancellationToken)
            .ConfigureAwait(false);

        var requests = new List<SeerrMediaRequest>();
        var byId = new Dictionary<int, SeerrMediaRequest>();

        // Raw rows received: the offset for the next page and the count compared with Seerr's total. The returned
        // list is deduplicated, so it can be shorter than this.
        var seen = 0;
        int? total = null;
        DateTimeOffset? previousUtc = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var page = await GetAsync<SeerrRequestPage>(BuildRequestPageUri(seen), cancellationToken)
                .ConfigureAwait(false);

            if (page.PageInfo is null || page.Results is null || page.PageInfo.Results < 0)
                throw new InvalidDataException("Seerr returned an incomplete request page.");

            // Any change in the total means a request was added or removed mid-paging, so offset paging may have
            // skipped or repeated a row. The caller retries on its next run.
            if (total.HasValue && total.Value != page.PageInfo.Results)
                throw new InvalidDataException("Seerr request history changed during paging.");

            total = page.PageInfo.Results;

            if (sinceUtc is null && total.Value > _maxRequests)
                throw new InvalidDataException("Seerr request history exceeds MaxRequests and would be truncated.");

            if (page.Results.Count > _pageSize)
                throw new InvalidDataException("Seerr returned more requests than the page size.");

            foreach (var row in page.Results)
            {
                var request = Map(row);

                // An identical duplicate is ignored, as design 03 specifies. Offset paging can only repeat a row when
                // the total changes, which already fails the fetch above.
                if (byId.TryGetValue(request.RequestId, out var existing))
                {
                    if (existing != request)
                        throw new InvalidDataException("Seerr returned conflicting copies of a request.");

                    continue;
                }

                if (previousUtc < request.RequestedUtc)
                    throw new InvalidDataException("Seerr returned unstable request ordering.");

                previousUtc = request.RequestedUtc;
                byId.Add(request.RequestId, request);
                requests.Add(request);
            }

            seen = checked(seen + page.Results.Count);

            if (seen > _maxRequests)
                throw new InvalidDataException("Seerr request history exceeds MaxRequests and would be truncated.");

            if (seen > total.Value)
                throw new InvalidDataException("Seerr returned more requests than its reported total.");

            // Rows arrive newest first, so once a page reaches past since, every row at or after since has been seen.
            if (sinceUtc is { } windowStart && previousUtc < windowStart)
                return new(requests
                        .Where(request => request.RequestedUtc >= windowStart)
                        .ToArray(),
                    retrievedUtc,
                    windowStart);

            if (seen == total.Value)
                return new(requests.ToArray(), retrievedUtc, sinceUtc);

            if (page.Results.Count < _pageSize)
                throw new InvalidDataException("Seerr request history was truncated.");
        }
    }

    public async Task<SeerrUserList> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        var retrievedUtc = _timeProvider.GetUtcNow();

        var caller = await RequirePermissionAsync(ReadUserPlexLinksPermissions, ReadUserPlexLinksRequired, cancellationToken)
            .ConfigureAwait(false);

        var users = new List<SeerrUser>();
        int? total = null;
        int? previousId = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var page = await GetAsync<SeerrUserPage>(BuildUserPageUri(users.Count), cancellationToken)
                .ConfigureAwait(false);

            if (page.PageInfo is null || page.Results is null || page.PageInfo.Results < 0)
                throw new InvalidDataException("Seerr returned an incomplete user page.");

            // Any change in the total means a user was added or removed mid-paging, so offset paging may have skipped
            // or repeated a user. The caller retries on its next run.
            if (total.HasValue && total.Value != page.PageInfo.Results)
                throw new InvalidDataException("Seerr user list changed during paging.");

            total = page.PageInfo.Results;

            if (total.Value > _maxUsers)
                throw new InvalidDataException("Seerr user list exceeds MaxUsers and would be truncated.");

            if (page.Results.Count > _pageSize)
                throw new InvalidDataException("Seerr returned more users than the page size.");

            foreach (var row in page.Results)
            {
                var user = MapUser(row);

                // The list is ordered by ID, so strictly increasing IDs also rule out a repeated user. Unlike request
                // history, an identical repeat is not tolerated: the order is the completeness check.
                if (previousId >= user.Id)
                    throw new InvalidDataException("Seerr returned users out of order or repeated.");

                previousId = user.Id;
                users.Add(user);
            }

            if (users.Count > total.Value)
                throw new InvalidDataException("Seerr returned more users than its reported total.");

            if (users.Count == total.Value)
            {
                // The key's own user is always listed, so a list without it (an empty one included) is incomplete.
                if (!users.Exists(user => user.Id == caller.Id))
                    throw new InvalidDataException("Seerr user list does not include the API key's own user.");

                return new(users.ToArray(), retrievedUtc);
            }

            if (page.Results.Count < _pageSize)
                throw new InvalidDataException("Seerr user list was truncated.");
        }
    }

    private string BuildUserPageUri(int skip) =>
        string.Concat("api/v1/user?take=",
            _pageSize.ToString(CultureInfo.InvariantCulture),
            "&skip=",
            skip.ToString(CultureInfo.InvariantCulture),
            "&sortDirection=asc");

    private static SeerrUser MapUser(SeerrUserDto? row)
    {
        // Messages are fixed and name no user.
        if (row is null || row.Id <= 0)
            throw new InvalidDataException("Seerr returned a user without a valid ID.");

        if (row.PlexId is <= 0)
            throw new InvalidDataException("Seerr returned a user with an invalid Plex account ID.");

        var kind = row.UserType is >= (int)SeerrUserKind.Plex and <= (int)SeerrUserKind.Emby
            ? (SeerrUserKind)row.UserType
            : SeerrUserKind.Unknown;

        return new(row.Id, kind, row.PlexId);
    }

    private async Task<SeerrCurrentUser> RequirePermissionAsync(
        long permissions,
        string failureMessage,
        CancellationToken cancellationToken)
    {
        var user = await GetAsync<SeerrCurrentUser>(CurrentUserPath, cancellationToken)
            .ConfigureAwait(false);

        if ((user.Permissions & permissions) == 0)
            throw new InvalidDataException(failureMessage);

        return user;
    }

    private string BuildRequestPageUri(int skip) =>
        string.Concat("api/v1/request?take=",
            _pageSize.ToString(CultureInfo.InvariantCulture),
            "&skip=",
            skip.ToString(CultureInfo.InvariantCulture),
            "&filter=all&sort=added&sortDirection=desc&mediaType=all");

    private static bool CanViewAllRequests(SeerrCurrentUser user) =>
        (user.Permissions & ViewAllRequestsPermissions) != 0;

    private static bool CanReadUserPlexAccounts(SeerrCurrentUser user) =>
        (user.Permissions & ReadUserPlexLinksPermissions) != 0;

    private static SeerrMediaRequest Map(SeerrRequest? row)
    {
        // Strict: only what correlation and the request window need. Messages are fixed and name no request.
        if (row?.Id is not > 0)
            throw new InvalidDataException("Seerr returned a request without a valid ID.");

        var kind = row.Type switch
        {
            "movie" => SeerrMediaKind.Movie,
            "tv" => SeerrMediaKind.Tv,
            _ => throw new InvalidDataException("Seerr returned a request with an unknown media type."),
        };

        if (row.Media is null || !string.Equals(row.Media.MediaType, row.Type, StringComparison.Ordinal))
            throw new InvalidDataException("Seerr returned a request whose type does not match its media.");

        if (row.Media.TmdbId is not > 0)
            throw new InvalidDataException("Seerr returned a request without a valid TMDb ID.");

        if (row.CreatedAt is not { } createdUtc || createdUtc < EarliestRequestUtc)
            throw new InvalidDataException("Seerr returned a request without a valid creation time.");

        // Lenient: detail that never fails a fetch. An absent TVDb ID can only make a series unverifiable.
        var tvdbId = kind == SeerrMediaKind.Tv && row.Media.TvdbId is > 0
            ? row.Media.TvdbId
            : null;

        var requesterId = row.RequestedBy?.Id is > 0
            ? row.RequestedBy.Id
            : null;

        var displayName = requesterId is null
            ? null
            : UsableDisplayName(row.RequestedBy?.DisplayName);

        var state = row.Status is >= (int)SeerrRequestState.Pending and <= (int)SeerrRequestState.Completed
            ? (SeerrRequestState)row.Status.Value
            : SeerrRequestState.Unknown;

        // Lenient too: only clearing a record reads these, and a missing value there stops the clear.
        var mediaId = row.Media.Id is > 0
            ? row.Media.Id
            : null;

        SeerrMediaStatus? status4k = row.Media.Status4k is { } raw && Enum.IsDefined((SeerrMediaStatus)raw)
            ? (SeerrMediaStatus)raw
            : null;

        return new(row.Id.Value,
            kind,
            row.Media.TmdbId.Value,
            tvdbId,
            state,
            row.Is4k ?? false,
            row.IsAutoRequest ?? false,
            createdUtc,
            requesterId,
            displayName)
        {
            MediaId = mediaId,
            MediaStatus4k = status4k,
        };
    }

    // Seerr falls back to the email address when a user has no other name, so anything email-shaped is dropped.
    private static string? UsableDisplayName(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Contains('@', StringComparison.Ordinal)
            ? null
            : value.Trim();

    private async Task<T> GetAsync<T>(string requestUri, CancellationToken cancellationToken)
        where T : class
    {
        var attempt = 0;

        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            using var response = await SendAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var delay = GetRetryDelay(response, attempt);

                if (attempt >= _maxRateLimitRetries)
                    throw new SeerrRateLimitExceededException(response.Headers.RetryAfter is null
                        ? null
                        : delay);

                attempt++;

                // A retry fetches the same URI again, so a page is re-read with the same offset.
                await Translate(() => Task.Delay(delay, _timeProvider, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);

                continue;
            }

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Seerr returned HTTP status {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}.",
                    null,
                    response.StatusCode);

            // HttpClient.Timeout stops at the response headers, so the body read gets its own deadline. Its
            // cancellation is not the caller's, so Translate reports it as a timeout.
            using var bodyDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bodyDeadline.CancelAfter(_timeout);

            var result = await Translate(() => response.Content.ReadFromJsonAsync<T>(bodyDeadline.Token),
                    cancellationToken)
                .ConfigureAwait(false);

            return result ?? throw new InvalidDataException("Seerr returned an empty response.");
        }
    }

    private Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Translate(() => _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            cancellationToken);

    private static async Task<TResult> Translate<TResult>(Func<Task<TResult>> operation, CancellationToken cancellationToken)
    {
        try
        {
            return await operation()
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException("The Seerr request failed.", null, exception.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The Seerr request was canceled.", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The inner exception lets a caller tell a timeout from a transport failure; it has no message.
            throw new HttpRequestException("The Seerr request timed out.", new TimeoutException());
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Seerr returned an invalid response.");
        }
        catch (NotSupportedException)
        {
            throw new InvalidDataException("Seerr returned an invalid response.");
        }
        catch (IOException)
        {
            throw new InvalidDataException("Seerr returned an incomplete response.");
        }
    }

    private static async Task Translate(Func<Task> operation, CancellationToken cancellationToken) =>
        await Translate(async () =>
            {
                await operation()
                    .ConfigureAwait(false);

                return true;
            },
            cancellationToken)
            .ConfigureAwait(false);

    private TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;

        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta > MaxRetryDelay
                ? MaxRetryDelay
                : delta;

        if (retryAfter?.Date is { } date)
        {
            var delay = date - _timeProvider.GetUtcNow();

            if (delay > TimeSpan.Zero)
                return delay > MaxRetryDelay
                    ? MaxRetryDelay
                    : delay;
        }

        var backoff = TimeSpan.FromSeconds(Math.Pow(2, attempt));

        return backoff > MaxRetryDelay
            ? MaxRetryDelay
            : backoff;
    }
}
