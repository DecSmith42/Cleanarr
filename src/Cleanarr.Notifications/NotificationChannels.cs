namespace Cleanarr.Notifications;

/// <summary>A notification channel kind.</summary>
public enum NotificationChannelKind
{
    Telegram,
    Webhook,
}

/// <summary>
///     The validated Telegram channel, pinned at startup (design 10 section 8.2). A sealed class, not a record, whose
///     <see cref="ToString" /> prints no value, so a debugger, log template or exception cannot show the token or chat ID.
/// </summary>
public sealed class TelegramNotificationChannel
{
    /// <summary>The only host the token is ever sent to (section 3.4). Requests are HTTPS only.</summary>
    public const string ApiHost = "api.telegram.org";

    /// <summary>The fixed base address. It holds no token.</summary>
    public static readonly Uri ApiBaseAddress = new($"https://{ApiHost}/", UriKind.Absolute);

    /// <summary>Refuses a token or chat ID that breaks the section 8.2 rules, with fixed text naming no value.</summary>
    public TelegramNotificationChannel(string botToken, long chatId)
    {
        if (!NotificationConfigurationRules.IsValidBotToken(botToken))
            throw new ArgumentException("The Telegram bot token does not meet the token rules.", nameof(botToken));

        if (chatId == 0)
            throw new ArgumentException("The Telegram chat ID must not be zero.", nameof(chatId));

        BotToken = botToken;
        ChatId = chatId;
    }

    internal string BotToken { get; }

    internal long ChatId { get; }

    /// <summary>Prints no value.</summary>
    public override string ToString() =>
        nameof(TelegramNotificationChannel);
}

/// <summary>
///     The validated webhook channel, pinned at startup. The whole URL and the header are secret; <see cref="ToString" />
///     prints neither.
/// </summary>
public sealed class WebhookNotificationChannel
{
    /// <summary>Refuses a URL or header that breaks the section 8.2 rules, with fixed text naming no value.</summary>
    public WebhookNotificationChannel(Uri url, string? authorizationHeader)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!NotificationConfigurationRules.TryParseWebhookUrl(url.OriginalString, out var parsed))
            throw new ArgumentException("The webhook URL does not meet the URL rules.", nameof(url));

        if (authorizationHeader is not null && !NotificationConfigurationRules.IsValidHeaderValue(authorizationHeader))
            throw new ArgumentException("The webhook authorization header does not meet the header rules.",
                nameof(authorizationHeader));

        Url = parsed!;
        AuthorizationHeader = authorizationHeader;
    }

    internal Uri Url { get; }

    internal string? AuthorizationHeader { get; }

    /// <summary>Whether the URL uses plain HTTP, so it and the header are readable on the network (O8).</summary>
    public bool UsesPlainHttp =>
        Url.Scheme == Uri.UriSchemeHttp;

    /// <summary>Prints no value.</summary>
    public override string ToString() =>
        nameof(WebhookNotificationChannel);
}

/// <summary>
///     The notification configuration as validated and pinned at startup. A configuration reload cannot change it; a
///     change needs a restart. Prints no value.
/// </summary>
public sealed class NotificationConfiguration
{
    public NotificationConfiguration(
        TelegramNotificationChannel? telegram,
        WebhookNotificationChannel? webhook,
        TimeSpan timeout,
        Uri? linkBaseUrl,
        bool allowTitles)
    {
        if (!NotificationConfigurationRules.IsValidTimeout(timeout))
            throw new ArgumentOutOfRangeException(nameof(timeout), "The notification timeout must be 1 to 20 seconds.");

        Telegram = telegram;
        Webhook = webhook;
        Timeout = timeout;
        LinkBaseUrl = linkBaseUrl;
        AllowTitles = allowTitles;
    }

    /// <summary>The Telegram channel, when configured.</summary>
    public TelegramNotificationChannel? Telegram { get; }

    /// <summary>The webhook channel, when configured.</summary>
    public WebhookNotificationChannel? Webhook { get; }

    public TimeSpan Timeout { get; }

    /// <summary>The address the admin types to reach Cleanarr, with a trailing slash; links are relative to it.</summary>
    public Uri? LinkBaseUrl { get; }

    /// <summary>The configuration half of the title opt-in (O3).</summary>
    public bool AllowTitles { get; }

    /// <summary>Whether any channel is configured.</summary>
    public bool AnyChannel =>
        Telegram is not null || Webhook is not null;

    /// <summary>Whether a channel kind is configured.</summary>
    public bool IsConfigured(NotificationChannelKind kind) =>
        kind switch
        {
            NotificationChannelKind.Telegram => Telegram is not null,
            NotificationChannelKind.Webhook => Webhook is not null,
            _ => false,
        };

    /// <summary>Prints no value.</summary>
    public override string ToString() =>
        nameof(NotificationConfiguration);
}
