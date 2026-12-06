namespace Cleanarr.Notifications;

/// <summary>Sends notifications to one Telegram chat through the Bot API (design 10 sections 3.1 and 9).</summary>
public interface ITelegramNotificationClient
{
    /// <summary>
    ///     Sends one <c>sendMessage</c> request and never retries. Takes no cancellation token: the caller checks for
    ///     shutdown before calling, and the configured timeout bounds the send.
    /// </summary>
    Task<NotificationSendResult> SendAsync(NotificationMessage message);
}

/// <summary>
///     The Telegram Bot API client. The bot token goes only in the path of each request's URI, which is built per send
///     and kept nowhere else; the client's base address holds no token. Messages are plain text (no
///     <c>parse_mode</c> or <c>entities</c>), with link previews off.
/// </summary>
internal sealed class TelegramNotificationClient(
    HttpClient httpClient,
    TelegramNotificationChannel channel) : ITelegramNotificationClient
{
    public Task<NotificationSendResult> SendAsync(NotificationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return SendCoreAsync(message);
    }

    private async Task<NotificationSendResult> SendCoreAsync(NotificationMessage message)
    {
        var baseAddress = httpClient.BaseAddress;

        if (baseAddress is null || !NotificationConfigurationRules.IsValidBotToken(channel.BotToken))
            return NotificationSendResult.Failure(NotificationFailureCategory.InvalidConfiguration);

        var body = new TelegramSendMessageRequest(channel.ChatId,
            NotificationTextFormatter.Format(message),
            new(true),
            NotificationTextFormatter.IsSilent(message));

        // Built as one absolute URI: a relative "bot<digits>:<secret>/..." would parse as a URI with scheme "bot<digits>".
        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(baseAddress.AbsoluteUri + "bot" + channel.BotToken + "/sendMessage", UriKind.Absolute))
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, NotificationHttp.JsonOptions))
            {
                Headers = { ContentType = new("application/json") { CharSet = "utf-8" } },
            },
        };

        return await NotificationHttp
            .SendAsync(httpClient, request, ClassifySuccessAsync)
            .ConfigureAwait(false);
    }

    /// <summary>
    ///     A 2xx counts as sent only when the body's <c>ok</c> is true, read from at most 64 KiB with nothing else
    ///     parsed or kept, within what is left of the one client timeout. This is design 10 section 9's fallback,
    ///     because Telegram does not document that its HTTP status always matches <c>error_code</c>. Anything else is
    ///     <see cref="NotificationFailureCategory.Unknown" />, never retried.
    /// </summary>
    private static async Task<NotificationSendResult> ClassifySuccessAsync(HttpResponseMessage response, TimeSpan remaining)
    {
        var status = (int)response.StatusCode;

        return await NotificationHttp.ReadOkFlagAsync(response, remaining).ConfigureAwait(false) == true
            ? NotificationSendResult.Success(status)
            : NotificationSendResult.Failure(NotificationFailureCategory.Unknown, status);
    }

    private sealed record TelegramSendMessageRequest(
        [property: JsonPropertyName("chat_id")]
        long ChatId,
        [property: JsonPropertyName("text")]
        string Text,
        [property: JsonPropertyName("link_preview_options")]
        TelegramLinkPreviewOptions LinkPreviewOptions,
        [property: JsonPropertyName("disable_notification")]
        bool DisableNotification
    );

    private sealed record TelegramLinkPreviewOptions(
        [property: JsonPropertyName("is_disabled")]
        bool IsDisabled
    );
}
