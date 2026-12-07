namespace Cleanarr.Tmdb;

public sealed class TmdbClient : ITmdbClient
{
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private readonly string? _apiKey;

    private readonly HttpClient _httpClient;
    private readonly string _language;
    private readonly int _maxRateLimitRetries;

    public TmdbClient(HttpClient httpClient, IOptions<TmdbOptions> options)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);

        _httpClient = httpClient;

        _apiKey = string.IsNullOrWhiteSpace(options.Value.ApiKey)
            ? null
            : options.Value.ApiKey;

        _language = options.Value.Language;
        _maxRateLimitRetries = Math.Max(0, options.Value.MaxRateLimitRetries);
    }

    public Task<TmdbMovieSearchResult> SearchMoviesAsync(
        string query,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new ArgumentException("The TMDb search query must not be blank.", nameof(query));

        if (page < 1)
            throw new ArgumentOutOfRangeException(nameof(page), page, "The results page must be at least 1.");

        var requestUri = BuildRequestUri("search/movie",
            ("query", query),
            ("page", page.ToString(CultureInfo.InvariantCulture)),
            ("include_adult", "false"));

        return GetAsync<TmdbMovieSearchResult>(requestUri, cancellationToken);
    }

    public async Task<TmdbMovieDetails> GetMovieDetailsAsync(int movieId, CancellationToken cancellationToken = default)
    {
        if (movieId <= 0)
            throw new ArgumentOutOfRangeException(nameof(movieId),
                movieId,
                "The TMDb movie ID must be a positive number.");

        var requestUri = BuildRequestUri($"movie/{movieId}");

        var details = await GetAsync<TmdbMovieDetails>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        if (details.Id <= 0 || string.IsNullOrWhiteSpace(details.Title))
            throw new InvalidDataException("TMDb returned incomplete movie details.");

        return details;
    }

    public async Task<TmdbMovieCredits> GetMovieCreditsAsync(int movieId, CancellationToken cancellationToken = default)
    {
        if (movieId <= 0)
            throw new ArgumentOutOfRangeException(nameof(movieId),
                movieId,
                "The TMDb movie ID must be a positive number.");

        var requestUri = BuildRequestUri($"movie/{movieId}/credits");

        var credits = await GetAsync<TmdbMovieCredits>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        if (credits.Id <= 0)
            throw new InvalidDataException("TMDb returned incomplete movie credits.");

        return credits;
    }

    public async Task<TmdbProductionCompany> GetProductionCompanyAsync(
        int companyId,
        CancellationToken cancellationToken = default)
    {
        if (companyId <= 0)
            throw new ArgumentOutOfRangeException(nameof(companyId),
                companyId,
                "The TMDb production-company ID must be a positive number.");

        var requestUri = BuildRequestUri($"company/{companyId}");

        var company = await GetAsync<TmdbProductionCompany>(requestUri, cancellationToken)
            .ConfigureAwait(false);

        if (company.Id <= 0 || string.IsNullOrWhiteSpace(company.Name))
            throw new InvalidDataException("TMDb returned an incomplete production company.");

        return company;
    }

    public async Task<TmdbTvDetails> GetTvDetailsAsync(int tvId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tvId);

        var details = await GetTvAsync<TmdbTvDetails>(BuildRequestUri($"tv/{tvId}"), cancellationToken)
            .ConfigureAwait(false);

        if (details.Id != tvId ||
            string.IsNullOrWhiteSpace(details.Name) ||
            details.VoteAverage is < 0 or > 10 ||
            details.VoteCount < 0 ||
            details.ProductionCompanies is null ||
            details.CreatedBy is null ||
            details.ProductionCompanies.Any(static company =>
                company is null || company.Id <= 0 || string.IsNullOrWhiteSpace(company.Name)) ||
            details.CreatedBy.Any(static person =>
                person is null || person.Id <= 0 || string.IsNullOrWhiteSpace(person.Name)))
            throw new InvalidDataException("TMDb returned incomplete or mismatched TV details.");

        return details;
    }

    public async Task<TmdbTvExternalIds> GetTvExternalIdsAsync(int tvId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tvId);

        var ids = await GetTvAsync<TmdbTvExternalIds>(BuildRequestUri($"tv/{tvId}/external_ids"), cancellationToken)
            .ConfigureAwait(false);

        if (ids.Id != tvId ||
            ids.TvdbId is <= 0 ||
            (!string.IsNullOrEmpty(ids.ImdbId) &&
             (!ids.ImdbId.StartsWith("tt", StringComparison.Ordinal) ||
              ids.ImdbId.Length <= 2 ||
              ids
                  .ImdbId
                  .AsSpan(2)
                  .ContainsAnyExceptInRange('0', '9'))))
            throw new InvalidDataException("TMDb returned invalid or mismatched TV external identifiers.");

        return ids;
    }

    public async Task<TmdbTvAggregateCredits> GetTvAggregateCreditsAsync(
        int tvId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tvId);

        var credits = await GetTvAsync<TmdbTvAggregateCredits>(
                BuildRequestUri($"tv/{tvId}/aggregate_credits"),
                cancellationToken)
            .ConfigureAwait(false);

        if (credits.Id != tvId ||
            credits.Cast is null ||
            credits.Crew is null ||
            credits.Cast.Any(static person => person is null ||
                                              person.Id <= 0 ||
                                              string.IsNullOrWhiteSpace(person.Name) ||
                                              person.Order < 0 ||
                                              person.Roles is null ||
                                              person.Roles.Count == 0 ||
                                              person.Roles.Any(static role => role is null || role.EpisodeCount < 0)) ||
            credits.Crew.Any(static person => person is null ||
                                              person.Id <= 0 ||
                                              string.IsNullOrWhiteSpace(person.Name) ||
                                              person.Jobs is null ||
                                              person.Jobs.Count == 0 ||
                                              person.Jobs.Any(static job =>
                                                  job is null ||
                                                  string.IsNullOrWhiteSpace(job.Job) ||
                                                  job.EpisodeCount < 0)))
            throw new InvalidDataException("TMDb returned incomplete or mismatched TV aggregate credits.");

        return credits;
    }

    public async Task<IReadOnlyList<TmdbTvSearchItem>> FindTvByTvdbIdAsync(
        int tvdbId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tvdbId);

        var result = await GetTvAsync<TmdbTvFindResult>(
                BuildRequestUri($"find/{tvdbId}", ("external_source", "tvdb_id")),
                cancellationToken)
            .ConfigureAwait(false);

        var ids = new HashSet<int>();

        if (result.TvResults is null ||
            result.TvResults.Any(item =>
                item is null || item.Id <= 0 || !ids.Add(item.Id) || string.IsNullOrWhiteSpace(item.Name)))
            throw new InvalidDataException("TMDb returned incomplete TV external-ID search results.");

        return result.TvResults;
    }

    private string BuildRequestUri(string path, params (string Key, string Value)[] queryParameters)
    {
        var builder = new StringBuilder(path);
        var hasQuery = false;

        void Append(string key, string value)
        {
            builder.Append(hasQuery
                ? '&'
                : '?');

            hasQuery = true;

            builder
                .Append(Uri.EscapeDataString(key))
                .Append('=')
                .Append(Uri.EscapeDataString(value));
        }

        foreach (var (key, value) in queryParameters)
            Append(key, value);

        if (_apiKey is not null)
            Append("api_key", _apiKey);

        if (!string.IsNullOrWhiteSpace(_language))
            Append("language", _language);

        return builder.ToString();
    }

    private async Task<T> GetTvAsync<T>(string requestUri, CancellationToken cancellationToken)
    {
        try
        {
            return await GetAsync<T>(requestUri, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception is not TmdbRateLimitExceededException)
        {
            throw new HttpRequestException("The TMDb request failed.", null, exception.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("The TMDb request was canceled.", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new HttpRequestException("The TMDb request timed out.", new TimeoutException());
        }
        catch (JsonException)
        {
            throw new InvalidDataException("TMDb returned an invalid TV response.");
        }
        catch (IOException)
        {
            throw new InvalidDataException("TMDb returned an incomplete TV response.");
        }
    }

    private async Task<T> GetAsync<T>(string requestUri, CancellationToken cancellationToken)
    {
        var attempt = 0;

        while (true)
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
                throw new HttpRequestException("The TMDb request failed before a response was received.",
                    null,
                    exception.StatusCode);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var retryAfter = GetRetryDelay(response, attempt);

                    if (attempt >= _maxRateLimitRetries)
                        throw new TmdbRateLimitExceededException(
                            "TMDb rate limit exceeded and the retry budget was exhausted.",
                            retryAfter);

                    attempt++;

                    await Task
                        .Delay(retryAfter, cancellationToken)
                        .ConfigureAwait(false);

                    continue;
                }

                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException(
                        $"TMDb returned HTTP status {(int)response.StatusCode} ({response.StatusCode}).",
                        null,
                        response.StatusCode);

                var result = await response
                    .Content
                    .ReadFromJsonAsync<T>(cancellationToken)
                    .ConfigureAwait(false);

                return result ?? throw new InvalidDataException("TMDb returned an empty response.");
            }
        }
    }

    private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;

        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta > MaxRetryDelay
                ? MaxRetryDelay
                : delta;

        if (retryAfter?.Date is { } date)
        {
            var delay = date - DateTimeOffset.UtcNow;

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
