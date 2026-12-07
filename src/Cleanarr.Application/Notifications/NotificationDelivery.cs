using Cleanarr.Notifications;

namespace Cleanarr.Application.Notifications;

/// <summary>
///     The one request of a send and the write of its result, shared by the dispatcher and the settings tab's test send
///     (design 10 sections 6.4 and 11.2), so both go through the same client, log line, metrics and send record.
/// </summary>
internal static class NotificationDelivery
{
    /// <summary>
    ///     Sends <paramref name="message" /> through the channel's client and writes the result to the Pending
    ///     <paramref name="send" />. The client takes no cancellation token and its timeout bounds the send; the result
    ///     write is not cancelled. A client that throws counts as Unknown, and an unregistered client as
    ///     InvalidConfiguration. Only a failure before any request byte left Cleanarr gets a next attempt, and only when
    ///     <paramref name="allowRetry" /> is true.
    /// </summary>
    public static async Task<NotificationSendResult> SendAndRecordAsync(
        IServiceProvider services,
        INotificationStore store,
        NotificationSendRecord send,
        NotificationMessage message,
        IClock clock,
        ILogger logger,
        bool allowRetry = true)
    {
        NotificationSendResult result;

        try
        {
            result = send.Channel switch
            {
                NotificationChannelKind.Telegram when services.GetService<ITelegramNotificationClient>() is { } telegram
                    => await telegram
                        .SendAsync(message)
                        .ConfigureAwait(false),
                NotificationChannelKind.Webhook when services.GetService<IWebhookNotificationClient>() is { } webhook
                    => await webhook
                        .SendAsync(message)
                        .ConfigureAwait(false),
                _ => NotificationSendResult.Failure(NotificationFailureCategory.InvalidConfiguration),
            };
        }
        catch (Exception exception)
        {
            result = NotificationSendResult.Failure(NotificationFailureCategory.Unknown,
                exceptionType: exception
                    .GetType()
                    .Name);
        }

        var now = clock.UtcNow;
        var channelName = send.Channel.ToString();
        var kindName = send.Kind.ToString();

        if (result.Sent)
        {
            CleanarrTelemetry.NotificationsSent.Add(1,
                new("channel", channelName),
                new("kind", kindName),
                new("category", "none"));

            await store
                .CompleteSendAsync(send.Id,
                    new(NotificationSendStatus.Sent, null, result.HttpStatus, null),
                    CancellationToken.None)
                .ConfigureAwait(false);

            return result;
        }

        var category = result.FailureCategory ?? NotificationFailureCategory.Unknown;

        // Only a failure before any request byte left Cleanarr is sent again: at most three attempts, at least a minute
        // apart, and never past the maximum event age (section 6.4).
        var nextAttempt = NextAttempt(send, allowRetry && result.Retryable, now);

        CleanarrTelemetry.NotificationsFailed.Add(1,
            new("channel", channelName),
            new("kind", kindName),
            new("category", category.ToString()));

        logger.LogWarning(
            "A {Channel} notification ({Kind}) failed: {Category}, HTTP status {HttpStatus}, {ExceptionType}.",
            channelName,
            kindName,
            category,
            result.HttpStatus,
            result.ExceptionType ?? "no exception");

        await store
            .CompleteSendAsync(send.Id,
                new(NotificationSendStatus.Failed, category, result.HttpStatus, nextAttempt),
                CancellationToken.None)
            .ConfigureAwait(false);

        return result;
    }

    /// <summary>
    ///     When a failed send may be tried again: a minute from <paramref name="now" />, only when the failure is
    ///     retryable, the send has attempts left, and that time is within the maximum event age of its creation.
    /// </summary>
    public static DateTimeOffset? NextAttempt(NotificationSendRecord send, bool retryable, DateTimeOffset now)
    {
        var next = now + NotificationLimits.RetryDelay;

        return retryable &&
               send.Attempts < NotificationLimits.MaxAttempts &&
               next <= send.CreatedUtc + NotificationLimits.MaxEventAge
            ? next
            : null;
    }
}
