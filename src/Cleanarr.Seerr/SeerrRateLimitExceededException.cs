namespace Cleanarr.Seerr;

/// <summary>
///     Thrown when Seerr keeps responding with HTTP 429 (Too Many Requests) after the client's retry budget is spent.
/// </summary>
public sealed class SeerrRateLimitExceededException(TimeSpan? retryAfter) : HttpRequestException(
    "Seerr rate limit exceeded and the retry budget was exhausted.",
    null,
    HttpStatusCode.TooManyRequests)
{
    /// <summary>The delay Seerr most recently asked for, if it supplied one.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
