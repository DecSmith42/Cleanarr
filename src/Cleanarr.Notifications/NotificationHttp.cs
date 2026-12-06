using System.Buffers;
using System.Diagnostics;
using System.Security.Authentication;

namespace Cleanarr.Notifications;

/// <summary>
///     Sends exactly one request and classifies its outcome (design 10 sections 6.4 and 9). It never logs, formats or
///     keeps the request, the response, a URI or an exception: the result carries a category, a status and an exception
///     type name only.
/// </summary>
internal static class NotificationHttp
{
    /// <summary>The most of a response body ever read, where a body is read at all.</summary>
    internal const int MaximumBodyBytes = 64 * 1024;

    private static readonly TimeSpan MinimumBodyReadTime = TimeSpan.FromMilliseconds(100);

    private static readonly TimeSpan MaximumBodyReadTime = TimeSpan.FromSeconds(20);

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    ///     Sends <paramref name="request" /> once. The send takes no cancellation token: <c>HttpClient.SendAsync</c> has
    ///     no point after the request is written at which a token could be swapped, so the caller checks for shutdown
    ///     before calling, and the client timeout bounds the send (section 9). Only the response headers are awaited.
    /// </summary>
    internal static async Task<NotificationSendResult> SendAsync(
        HttpClient httpClient,
        HttpRequestMessage request,
        Func<HttpResponseMessage, TimeSpan, Task<NotificationSendResult>>? classifySuccess = null)
    {
        var started = Stopwatch.StartNew();
        var sentMethod = request.Method;
        var sentUri = request.RequestUri;

        HttpResponseMessage response;

        try
        {
            response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ClassifyException(exception);
        }

        using (response)
        {
            var status = (int)response.StatusCode;

            // A handler that follows redirects attaches the final request; one other than the request sent means the
            // answer is to another request. With none attached (a test handler), nothing was redirected.
            if (response.RequestMessage is { } answered &&
                (answered.Method != sentMethod || answered.RequestUri != sentUri))
                return NotificationSendResult.Failure(NotificationFailureCategory.Redirected, status);

            return status switch
            {
                >= 200 and <= 299 => classifySuccess is null
                    ? NotificationSendResult.Success(status)
                    : await classifySuccess(response, Remaining(httpClient.Timeout, started.Elapsed)).ConfigureAwait(false),
                >= 300 and <= 399 => NotificationSendResult.Failure(NotificationFailureCategory.Redirected, status),
                429 => NotificationSendResult.Failure(NotificationFailureCategory.RateLimited, status),
                >= 400 and <= 499 => NotificationSendResult.Failure(NotificationFailureCategory.Rejected, status),
                >= 500 and <= 599 => NotificationSendResult.Failure(NotificationFailureCategory.ServerError, status),
                _ => NotificationSendResult.Failure(NotificationFailureCategory.Unknown, status),
            };
        }
    }

    /// <summary>
    ///     What is left of the client timeout for reading a body, so headers and body together stay within one timeout
    ///     (which is capped below the host shutdown timeout). Never less than <see cref="MinimumBodyReadTime" />.
    /// </summary>
    internal static TimeSpan Remaining(TimeSpan timeout, TimeSpan elapsed)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
            return MaximumBodyReadTime;

        var remaining = timeout - elapsed;

        return remaining < MinimumBodyReadTime
            ? MinimumBodyReadTime
            : remaining;
    }

    /// <summary>
    ///     Only a failure that shows the connection or handshake never completed is retryable (section 6.4): a name
    ///     resolution or connection failure, or a TLS failure. A timeout, or anything else, may have reached the receiver.
    /// </summary>
    internal static NotificationSendResult ClassifyException(Exception exception)
    {
        var type = exception.GetType().Name;

        if (exception is HttpRequestException httpException)
        {
            if (httpException.HttpRequestError == HttpRequestError.SecureConnectionError ||
                HasInner<AuthenticationException>(httpException))
                return NotificationSendResult.Failure(NotificationFailureCategory.Tls, exceptionType: type);

            if (httpException.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
                return NotificationSendResult.Failure(NotificationFailureCategory.Unreachable, exceptionType: type);
        }

        return NotificationSendResult.Failure(NotificationFailureCategory.Unknown, exceptionType: type);
    }

    /// <summary>
    ///     Reads at most <see cref="MaximumBodyBytes" /> of a JSON body and returns its top-level <c>ok</c> boolean, or
    ///     null when the body is longer, not JSON, or has no boolean <c>ok</c>. Nothing else in the body is read or kept.
    /// </summary>
    internal static async Task<bool?> ReadOkFlagAsync(HttpResponseMessage response, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellation.Token).ConfigureAwait(false);

            var buffer = ArrayPool<byte>.Shared.Rent(MaximumBodyBytes + 1);

            try
            {
                var length = 0;

                while (length <= MaximumBodyBytes)
                {
                    var read = await stream
                        .ReadAsync(buffer.AsMemory(length, MaximumBodyBytes + 1 - length), cancellation.Token)
                        .ConfigureAwait(false);

                    if (read == 0)
                        break;

                    length += read;
                }

                if (length > MaximumBodyBytes)
                    return null;

                using var document = JsonDocument.Parse(buffer.AsMemory(0, length));

                return document.RootElement.ValueKind == JsonValueKind.Object &&
                       document.RootElement.TryGetProperty("ok", out var ok) &&
                       ok.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? ok.GetBoolean()
                    : null;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, true);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Anything that stops the read leaves the outcome unknown; no exception or its text leaves the client.
            return null;
        }
    }

    private static bool HasInner<TException>(Exception exception)
        where TException : Exception
    {
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
            if (inner is TException)
                return true;

        return false;
    }
}
