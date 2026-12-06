namespace Cleanarr.Tautulli;

public sealed class TautulliClient : ITautulliClient
{
    private const int HistoryPageSize = 1000;
    private const long LocalUserId = 0;
    private readonly string _apiKey;
    private readonly HttpClient _httpClient;

    public TautulliClient(HttpClient httpClient, IOptions<TautulliOptions> options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);

        _httpClient = httpClient;
        _apiKey = options.Value.ApiKey;
    }

    public async Task<TautulliInfo> GetTautulliInfoAsync(CancellationToken cancellationToken = default)
    {
        var requestUri = string.Concat("api/v2?cmd=",
            Uri.EscapeDataString("get_tautulli_info"),
            "&out_type=",
            Uri.EscapeDataString("json"),
            "&apikey=",
            Uri.EscapeDataString(_apiKey));

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new("application/json"));

        HttpResponseMessage response;

        try
        {
            response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException("The Tautulli request failed before a response was received.",
                null,
                exception.StatusCode);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Tautulli returned HTTP status {(int)response.StatusCode} ({response.StatusCode}).",
                    null,
                    response.StatusCode);

            var envelope = await response
                .Content
                .ReadFromJsonAsync<TautulliEnvelope<TautulliInfo>>(cancellationToken)
                .ConfigureAwait(false);

            if (envelope?.Response is null)
                throw new InvalidOperationException("Tautulli returned an invalid response envelope.");

            if (!string.Equals(envelope.Response.Result, "success", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Tautulli reported that the request failed.");

            var info = envelope.Response.Data;

            if (info is null)
                throw new InvalidOperationException("Tautulli returned no server information.");

            if (string.IsNullOrWhiteSpace(info.TautulliVersion))
                throw new InvalidOperationException("Tautulli returned server information without a version.");

            return info;
        }
    }

    public async Task<IReadOnlyList<TautulliHistoryRecord>> GetMovieHistoryAsync(
        DateOnly after,
        DateOnly before,
        CancellationToken cancellationToken = default)
    {
        if (after > before)
            throw new ArgumentException("The history start date must not be after the end date.", nameof(after));

        var records = new List<TautulliHistoryRecord>();
        var start = 0;
        var recordsTotal = 0;

        do
        {
            var requestUri = string.Concat("api/v2?cmd=get_history",
                "&out_type=json",
                "&media_type=movie",
                "&grouping=0",
                "&after=",
                Uri.EscapeDataString(after.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                "&before=",
                Uri.EscapeDataString(before.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                "&order_column=date",
                "&order_dir=desc",
                "&start=",
                start,
                "&length=",
                HistoryPageSize,
                "&apikey=",
                Uri.EscapeDataString(_apiKey));

            var page = await SendAsync<TautulliHistoryPage>(requestUri, cancellationToken)
                .ConfigureAwait(false);

            if (page is null)
                throw new InvalidOperationException("Tautulli returned no watch history.");

            recordsTotal = page.RecordsTotal;
            records.AddRange(page.Records);

            if (page.Records.Count == 0 || records.Count >= recordsTotal)
                break;

            start += page.Records.Count;
        } while (start < recordsTotal);

        return records;
    }

    public async Task<TautulliMovieMetadata> GetMovieMetadataAsync(
        int ratingKey,
        CancellationToken cancellationToken = default)
    {
        if (ratingKey <= 0)
            throw new ArgumentOutOfRangeException(nameof(ratingKey),
                ratingKey,
                "The rating key must be a positive value.");

        var requestUri = string.Concat("api/v2?cmd=get_metadata",
            "&out_type=json",
            "&rating_key=",
            ratingKey,
            "&apikey=",
            Uri.EscapeDataString(_apiKey));

        var metadata = await SendAsync<TautulliMovieMetadata>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        if (metadata is null)
            throw new InvalidOperationException("Tautulli returned no metadata for the requested item.");

        if (metadata.RatingKey is not { } returnedRatingKey || returnedRatingKey != ratingKey)
            throw new InvalidOperationException(
                "Tautulli returned metadata for a different rating key than requested.");

        if (!string.Equals(metadata.MediaType, "movie", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Tautulli returned metadata for a non-movie item.");

        return metadata;
    }

    public async Task<IReadOnlyList<TautulliEpisodeHistoryRecord>> GetEpisodeHistoryAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        if (since.Offset != TimeSpan.Zero)
            throw new ArgumentException("The history start must be UTC.", nameof(since));

        var until = DateTimeOffset.UtcNow;

        if (since > until || since.Date == DateTime.MinValue.Date)
            throw new ArgumentOutOfRangeException(nameof(since));

        var records = new Dictionary<long, TautulliEpisodeHistoryRecord>();
        var start = 0;
        int? filtered = null;
        int? total = null;
        long? previousDate = null;

        do
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The API filters calendar dates; request boundary days and enforce the exact UTC window locally.
            var requestUri = string.Concat("api/v2?cmd=get_history&out_type=json&media_type=episode",
                "&grouping=0&include_activity=0&after=",
                since
                    .AddDays(-1)
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                "&before=",
                until
                    .AddDays(1)
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                "&order_column=date&order_dir=desc&start=",
                start.ToString(CultureInfo.InvariantCulture),
                "&length=",
                HistoryPageSize.ToString(CultureInfo.InvariantCulture),
                "&apikey=",
                Uri.EscapeDataString(_apiKey));

            var page = await SendTvAsync<TautulliEpisodeHistoryPage>(requestUri, cancellationToken)
                .ConfigureAwait(false);

            if (page is null ||
                page.Records is null ||
                page.RecordsFiltered < 0 ||
                page.RecordsTotal < page.RecordsFiltered ||
                (filtered.HasValue && filtered != page.RecordsFiltered) ||
                (total.HasValue && total != page.RecordsTotal))
                throw new InvalidDataException("Tautulli returned incomplete or changing episode history.");

            filtered = page.RecordsFiltered;
            total = page.RecordsTotal;

            foreach (var record in page.Records)
            {
                if (record is null ||
                    record.RowId <= 0 ||
                    record.Date <= 0 ||
                    record.Date > 253402300799 ||
                    record.Started is < 0 or > 253402300799 ||
                    record.Stopped is < 0 or > 253402300799 ||
                    record.Started > record.Stopped ||
                    !string.Equals(record.MediaType, "episode", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Tautulli returned an invalid episode history row.");

                if (records.TryGetValue(record.RowId, out var existing))
                {
                    if (existing != record)
                        throw new InvalidDataException("Tautulli returned conflicting episode history rows.");

                    continue;
                }

                if (previousDate < record.Date)
                    throw new InvalidDataException("Tautulli returned unstable episode history ordering.");

                previousDate = record.Date;
                records.Add(record.RowId, record);
            }

            if (records.Count > filtered)
                throw new InvalidDataException("Tautulli returned inconsistent episode history counts.");

            if (page.Records.Count == 0 && records.Count < filtered)
                throw new InvalidDataException("Tautulli episode history was truncated.");

            start = checked(start + page.Records.Count);
        } while (start < filtered);

        if (records.Count != filtered)
            throw new InvalidDataException("Tautulli episode history was truncated or changed during pagination.");

        return records
            .Values
            .Where(record => DateTimeOffset.FromUnixTimeSeconds(record.Date) >= since &&
                             DateTimeOffset.FromUnixTimeSeconds(record.Date) <= until)
            .ToArray();
    }

    public async Task<IReadOnlyList<TautulliActivitySession>> GetActivityAsync(
        CancellationToken cancellationToken = default)
    {
        var requestUri = string.Concat("api/v2?cmd=get_activity&out_type=json&apikey=", Uri.EscapeDataString(_apiKey));

        var activity = await SendTvAsync<TautulliActivity>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        if (activity?.Sessions is not { } sessions ||
            activity.StreamCount != sessions.Count ||
            sessions.Any(session => session is null || string.IsNullOrWhiteSpace(session.MediaType)))
            throw new InvalidDataException("Tautulli returned incomplete or invalid activity.");

        return sessions;
    }

    public async Task<TautulliShowMetadata> GetShowMetadataAsync(
        int ratingKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ratingKey);

        var requestUri = string.Concat("api/v2?cmd=get_metadata&out_type=json&rating_key=",
            ratingKey.ToString(CultureInfo.InvariantCulture),
            "&apikey=",
            Uri.EscapeDataString(_apiKey));

        var metadata = await SendTvAsync<TautulliShowMetadata>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        if (metadata is null ||
            metadata.RatingKey != ratingKey ||
            !string.Equals(metadata.MediaType, "show", StringComparison.OrdinalIgnoreCase) ||
            metadata.Guids is null ||
            metadata.Guids.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Tautulli returned incomplete or mismatched show metadata.");

        return metadata;
    }

    public async Task<IReadOnlyList<TautulliChildMetadata>> GetChildrenMetadataAsync(
        int ratingKey,
        TautulliChildrenParent parent,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ratingKey);

        var (mediaType, childType) = parent switch
        {
            TautulliChildrenParent.Show => ("show", "season"),
            TautulliChildrenParent.Season => ("season", "episode"),
            _ => throw new ArgumentOutOfRangeException(nameof(parent)),
        };

        var requestUri = string.Concat("api/v2?cmd=get_children_metadata&out_type=json&rating_key=",
            ratingKey.ToString(CultureInfo.InvariantCulture),
            "&media_type=",
            mediaType,
            "&apikey=",
            Uri.EscapeDataString(_apiKey));

        var response = await SendTvAsync<TautulliChildrenResponse>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        // An empty container is indistinguishable from a failed read, so it fails closed like truncation.
        if (response?.Children is null ||
            response.ChildrenCount is not { } count ||
            count <= 0 ||
            count != response.Children.Count)
            throw new InvalidDataException("Tautulli returned incomplete or truncated children metadata.");

        var children = new List<TautulliChildMetadata>(count);
        var keys = new HashSet<int>();
        int? seasonIndex = null;
        var skippedAllEpisodes = false;

        foreach (var child in response.Children)
        {
            // Plex can list an "All episodes" entry among a show's seasons, with no rating key and no type, and
            // Tautulli passes it through. Skip at most one such entry. Skipping can only make the season set smaller,
            // which a numbering check fails rather than passes.
            if (parent == TautulliChildrenParent.Show &&
                !skippedAllEpisodes &&
                child is { RatingKey: null, ParentMediaIndex: null } &&
                string.IsNullOrEmpty(child.MediaType))
            {
                skippedAllEpisodes = true;

                continue;
            }

            if (child?.RatingKey is not { } childKey ||
                childKey <= 0 ||
                !keys.Add(childKey) ||
                child.ParentRatingKey != ratingKey ||
                child.MediaIndex is not { } mediaIndex ||
                mediaIndex < 0 ||
                !string.Equals(child.MediaType, childType, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Tautulli returned invalid or mismatched children metadata.");

            int? parentIndex = null;

            if (parent == TautulliChildrenParent.Season)
            {
                if (child.ParentMediaIndex is not { } episodeSeason ||
                    episodeSeason < 0 ||
                    (seasonIndex.HasValue && seasonIndex != episodeSeason))
                    throw new InvalidDataException("Tautulli returned invalid or mismatched children metadata.");

                seasonIndex = episodeSeason;
                parentIndex = episodeSeason;
            }

            children.Add(new(childKey, ratingKey, mediaIndex, parentIndex));
        }

        if (children.Count == 0)
            throw new InvalidDataException("Tautulli returned incomplete or truncated children metadata.");

        return children;
    }

    public async Task<IReadOnlyList<TautulliUser>> GetUsersAsync(CancellationToken cancellationToken = default)
    {
        var requestUri = string.Concat("api/v2?cmd=get_users&out_type=json&apikey=", Uri.EscapeDataString(_apiKey));

        var rows = await SendTvAsync<IReadOnlyList<TautulliUserRecord?>>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        // Tautulli answers [] when its database query fails, so an empty list is a failed read, never "no users".
        if (rows is null || rows.Count == 0)
            throw new InvalidDataException("Tautulli returned an empty user list.");

        var users = new List<TautulliUser>(rows.Count);
        var ids = new HashSet<long>();

        // Messages are fixed and name no user.
        foreach (var row in rows)
        {
            if (row is null || row.UserId < 0)
                throw new InvalidDataException("Tautulli returned a user without a valid ID.");

            // Tautulli adds a built-in "Local" user with ID 0 for unauthenticated sessions. It is no plex.tv account,
            // so no Seerr user can match it, and it is skipped.
            if (row.UserId == LocalUserId)
                continue;

            if (row.KeepHistory is not (0 or 1))
                throw new InvalidDataException("Tautulli returned a user with an invalid history setting.");

            if (!ids.Add(row.UserId))
                throw new InvalidDataException("Tautulli returned the same user more than once.");

            users.Add(new(row.UserId, row.KeepHistory == 1));
        }

        // The server owner is always listed, so a list holding only the Local user is a failed read too.
        if (users.Count == 0)
            throw new InvalidDataException("Tautulli returned an empty user list.");

        return users;
    }

    private async Task<T?> SendTvAsync<T>(string requestUri, CancellationToken cancellationToken)
    {
        try
        {
            return await SendAsync<T>(requestUri, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException("The Tautulli request failed.", null, exception.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The Tautulli request was canceled.", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new HttpRequestException("The Tautulli request timed out.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Tautulli returned an invalid response.");
        }
        catch (IOException)
        {
            throw new InvalidDataException("Tautulli returned an incomplete response.");
        }
    }

    private async Task<T?> SendAsync<T>(string requestUri, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new("application/json"));

        HttpResponseMessage response;

        try
        {
            response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new HttpRequestException("The Tautulli request failed before a response was received.",
                null,
                exception.StatusCode);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Tautulli returned HTTP status {(int)response.StatusCode} ({response.StatusCode}).",
                    null,
                    response.StatusCode);

            var envelope = await response
                .Content
                .ReadFromJsonAsync<TautulliEnvelope<T>>(cancellationToken)
                .ConfigureAwait(false);

            if (envelope?.Response is null)
                throw new InvalidOperationException("Tautulli returned an invalid response envelope.");

            if (!string.Equals(envelope.Response.Result, "success", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Tautulli reported that the request failed.");

            return envelope.Response.Data;
        }
    }
}
