namespace Cleanarr.Notifications;

/// <summary>Why a send failed (design 10 section 6.4). A fixed category, never response or exception text.</summary>
public enum NotificationFailureCategory
{
    /// <summary>DNS or connection failure before any request byte was sent. Retryable.</summary>
    Unreachable,

    /// <summary>TLS handshake failure before any request byte was sent. Retryable.</summary>
    Tls,

    /// <summary>HTTP 429. Final.</summary>
    RateLimited,

    /// <summary>Any other 4xx. Final.</summary>
    Rejected,

    /// <summary>Any 5xx. Final.</summary>
    ServerError,

    /// <summary>A 3xx, or an answer to a request other than the one sent. Final.</summary>
    Redirected,

    /// <summary>Anything that cannot be placed, including a timeout after the request may have been sent. Final.</summary>
    Unknown,

    /// <summary>The channel's configuration was refused at send time. Final.</summary>
    InvalidConfiguration,
}

/// <summary>
///     The outcome of one send: exactly one HTTP request, never retried inside the client. It carries no exception, URI,
///     header or response text, only the category, the HTTP status and the exception's type name for a log line.
/// </summary>
public sealed record NotificationSendResult
{
    private NotificationSendResult() { }

    /// <summary>Whether the receiver accepted the message.</summary>
    public bool Sent { get; private init; }

    /// <summary>Set when <see cref="Sent" /> is false.</summary>
    public NotificationFailureCategory? FailureCategory { get; private init; }

    /// <summary>The HTTP status, when an answer arrived.</summary>
    public int? HttpStatus { get; private init; }

    /// <summary>
    ///     Whether the dispatcher may send again: only <see cref="NotificationFailureCategory.Unreachable" /> and
    ///     <see cref="NotificationFailureCategory.Tls" />, where no request byte left Cleanarr.
    /// </summary>
    public bool Retryable =>
        FailureCategory is NotificationFailureCategory.Unreachable or NotificationFailureCategory.Tls;

    /// <summary>The type name of the exception that ended the send, if any. Never its message.</summary>
    public string? ExceptionType { get; private init; }

    public static NotificationSendResult Success(int httpStatus) =>
        new()
        {
            Sent = true,
            HttpStatus = httpStatus,
        };

    public static NotificationSendResult Failure(
        NotificationFailureCategory category,
        int? httpStatus = null,
        string? exceptionType = null) =>
        new()
        {
            FailureCategory = category,
            HttpStatus = httpStatus,
            ExceptionType = exceptionType,
        };
}
