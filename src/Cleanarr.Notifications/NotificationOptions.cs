namespace Cleanarr.Notifications;

/// <summary>
///     The raw <c>Notifications</c> keys (design 10 section 8.1), as strings so binding never fails on a bad value and
///     never echoes one. Startup validation turns them into the pinned <see cref="NotificationConfiguration" />.
/// </summary>
public sealed class NotificationOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Notifications";

    /// <summary>Seconds (1 to 20) or a time span; 10 seconds when unset.</summary>
    public string? Timeout { get; set; }

    public string? LinkBaseUrl { get; set; }

    /// <summary><c>true</c> or <c>false</c>.</summary>
    public string? AllowTitles { get; set; }

    /// <summary>Prints no value.</summary>
    public override string ToString() =>
        nameof(NotificationOptions);
}

/// <summary>The raw <c>Notifications:Telegram</c> keys. Both are secret and never logged, persisted or shown.</summary>
public sealed class TelegramNotificationOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Notifications:Telegram";

    /// <summary>The bot token. It goes in the URL path of every request.</summary>
    public string? BotToken { get; set; }

    /// <summary>The numeric chat ID.</summary>
    public string? ChatId { get; set; }

    /// <summary>Prints no value.</summary>
    public override string ToString() =>
        nameof(TelegramNotificationOptions);
}

/// <summary>The raw <c>Notifications:Webhook</c> keys. Both are secret and never logged, persisted or shown.</summary>
public sealed class WebhookNotificationOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Notifications:Webhook";

    /// <summary>The whole URL is secret: it may carry a token in its path or query.</summary>
    public string? Url { get; set; }

    /// <summary>Sent verbatim as <c>Authorization</c>.</summary>
    public string? AuthorizationHeader { get; set; }

    /// <summary>Prints no value.</summary>
    public override string ToString() =>
        nameof(WebhookNotificationOptions);
}
