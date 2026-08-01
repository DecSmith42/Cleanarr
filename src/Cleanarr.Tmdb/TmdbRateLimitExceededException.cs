namespace Cleanarr.Tmdb;

/// <summary>
///     Thrown when TMDb repeatedly responds with HTTP 429 (Too Many Requests) and the client's
///     retry budget for a safe GET request has been exhausted.
/// </summary>
public sealed class TmdbRateLimitExceededException(string message, TimeSpan? retryAfter) : HttpRequestException(message,
    null,
    HttpStatusCode.TooManyRequests)
{
    /// <summary>
    ///     The delay TMDb most recently requested before retrying, if it supplied one.
    /// </summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
