namespace Cleanarr.Seerr;

/// <summary>
///     Configuration for the optional Seerr client. Seerr is configured only when
///     <see cref="BaseUrl" /> or <see cref="ApiKey" /> is set; once either is set, both are required.
/// </summary>
public sealed class SeerrOptions
{
    /// <summary>The smallest accepted <see cref="PageSize" />.</summary>
    public const int MinPageSize = 1;

    /// <summary>The largest accepted <see cref="PageSize" />.</summary>
    public const int MaxPageSize = 500;

    /// <summary>The smallest accepted <see cref="MaxRequests" />.</summary>
    public const int MinMaxRequests = 1;

    /// <summary>The largest accepted <see cref="MaxRequests" />.</summary>
    public const int MaxMaxRequests = 1_000_000;

    /// <summary>The smallest accepted <see cref="MaxUsers" />.</summary>
    public const int MinMaxUsers = 1;

    /// <summary>The largest accepted <see cref="MaxUsers" />.</summary>
    public const int MaxMaxUsers = 1_000_000;

    /// <summary>The largest accepted <see cref="MaxRateLimitRetries" />.</summary>
    public const int MaxMaxRateLimitRetries = 5;

    /// <summary>The shortest accepted <see cref="Timeout" />.</summary>
    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1);

    /// <summary>The longest accepted <see cref="Timeout" />.</summary>
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     The absolute HTTP or HTTPS address of the Seerr server. A reverse-proxy path prefix is kept; a query or
    ///     fragment is rejected.
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    ///     The Seerr API key, sent in the <c>X-Api-Key</c> header. Never store it in source control; supply it through
    ///     user secrets or an environment variable.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    ///     Requests or users per page, always sent as <c>take</c> because the server default is 10.
    /// </summary>
    public int PageSize { get; set; } = 100;

    /// <summary>
    ///     A safety cap on the requests read in one fetch. More than this fails as truncated; the history is never
    ///     returned silently capped.
    /// </summary>
    public int MaxRequests { get; set; } = 50_000;

    /// <summary>
    ///     A safety cap on the users read from the Seerr user list. More than this fails the read; the list is never
    ///     returned silently capped.
    /// </summary>
    public int MaxUsers { get; set; } = 10_000;

    /// <summary>
    ///     Extra attempts of a read after an HTTP 429 response. Every read is a GET, so retrying is safe. The one write,
    ///     <see cref="ISeerrClient.DeleteMediaRecordAsync" />, is never retried.
    /// </summary>
    public int MaxRateLimitRetries { get; set; } = 2;

    /// <summary>The HttpClient timeout for each request.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}
