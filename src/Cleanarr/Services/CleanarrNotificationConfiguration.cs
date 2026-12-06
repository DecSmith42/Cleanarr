using Cleanarr.Application.Notifications;
using Cleanarr.Notifications;
using Microsoft.Extensions.Primitives;

namespace Cleanarr.Services;

/// <summary>
///     Validates the <c>Notifications</c> keys before the host is built and registers the pinned result (design 10
///     section 8.2), like <see cref="CleanarrAuthConfiguration.Validate" /> and the storage configuration, so each
///     failure names the configuration key and never its value. A channel is configured when any of its keys is set to a
///     non-blank value; once it is, every required key of that channel must be valid. A configuration reload cannot
///     change the result; a change needs a restart.
/// </summary>
public static class CleanarrNotificationConfiguration
{
    public const string TimeoutKey = "Notifications:Timeout";
    public const string LinkBaseUrlKey = "Notifications:LinkBaseUrl";
    public const string AllowTitlesKey = "Notifications:AllowTitles";
    public const string TelegramBotTokenKey = "Notifications:Telegram:BotToken";
    public const string TelegramChatIdKey = "Notifications:Telegram:ChatId";
    public const string WebhookUrlKey = "Notifications:Webhook:Url";
    public const string WebhookAuthorizationHeaderKey = "Notifications:Webhook:AuthorizationHeader";

    private const string Prefix = "Cleanarr will not start: ";

    /// <summary>
    ///     Validates and registers the pinned configuration, a client for each configured channel and, when any channel
    ///     is configured, the notification dispatcher. Returns the startup warnings to log once the host is built (a
    ///     webhook over plain HTTP). <c>Program.cs</c> calls this before the host is built, so the dispatcher's process
    ///     start time is captured before any hosted service starts.
    /// </summary>
    public static IReadOnlyList<string> AddCleanarrNotifications(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var pinned = Validate(configuration, out var warnings);
        services.AddNotificationClients(pinned);
        services.AddCleanarrNotificationDispatcher(pinned, DateTimeOffset.UtcNow);

        return warnings;
    }

    /// <summary>Throws <see cref="InvalidOperationException" />, naming the key, unless the configuration is valid.</summary>
    public static NotificationConfiguration Validate(IConfiguration configuration, out IReadOnlyList<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var timeout = ReadTimeout(configuration);
        var linkBaseUrl = ReadLinkBaseUrl(configuration);
        var allowTitles = ReadAllowTitles(configuration);
        var telegram = ReadTelegram(configuration);
        var webhook = ReadWebhook(configuration);

        warnings = webhook?.UsesPlainHttp == true
            ?
            [
                $"{WebhookUrlKey} uses plain HTTP, so the webhook URL and any {WebhookAuthorizationHeaderKey} are " +
                "readable on the network. Use HTTPS where the receiver supports it.",
            ]
            : [];

        return new(telegram, webhook, timeout, linkBaseUrl, allowTitles);
    }

    private static TimeSpan ReadTimeout(IConfiguration configuration)
    {
        var value = configuration[TimeoutKey];

        if (string.IsNullOrWhiteSpace(value))
            return NotificationConfigurationRules.DefaultTimeout;

        return NotificationConfigurationRules.TryParseTimeout(value, out var timeout)
            ? timeout
            : throw Fail($"{TimeoutKey} must be 1 to 20 seconds, as a whole number of seconds or a time span such as 00:00:10.");
    }

    private static Uri? ReadLinkBaseUrl(IConfiguration configuration)
    {
        var value = configuration[LinkBaseUrlKey];

        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (!NotificationConfigurationRules.TryParseLinkBaseUrl(value.Trim(), out var url))
            throw Fail($"{LinkBaseUrlKey} must be an absolute HTTP or HTTPS URL with no user info, query or fragment.");

        // The host filter's own matching, which accepts subdomain wildcards such as *.home.example.
        var allowedHosts = (configuration[CleanarrAuthConfiguration.AllowedHostsKey] ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static host => new StringSegment(host))
            .ToList();

        if (!HostString.MatchesAny(new(url!.Host), allowedHosts))
            throw Fail($"{LinkBaseUrlKey} must use a host listed in {CleanarrAuthConfiguration.AllowedHostsKey}.");

        return url;
    }

    private static bool ReadAllowTitles(IConfiguration configuration)
    {
        var value = configuration[AllowTitlesKey];

        if (string.IsNullOrWhiteSpace(value))
            return false;

        return bool.TryParse(value.Trim(), out var allowed)
            ? allowed
            : throw Fail($"{AllowTitlesKey} must be true or false.");
    }

    private static TelegramNotificationChannel? ReadTelegram(IConfiguration configuration)
    {
        var token = configuration[TelegramBotTokenKey];
        var chatId = configuration[TelegramChatIdKey];

        if (string.IsNullOrWhiteSpace(token) && string.IsNullOrWhiteSpace(chatId))
            return null;

        if (string.IsNullOrWhiteSpace(token))
            throw Fail($"{TelegramBotTokenKey} is not set. Set it with {TelegramChatIdKey}, or remove both.");

        if (string.IsNullOrWhiteSpace(chatId))
            throw Fail($"{TelegramChatIdKey} is not set. Set it with {TelegramBotTokenKey}, or remove both.");

        if (!NotificationConfigurationRules.IsValidBotToken(token))
            throw Fail($"{TelegramBotTokenKey} must be the bot token alone: 1 to " +
                       $"{NotificationConfigurationRules.MaximumBotTokenLength} letters, digits, ':', '_' or '-'. " +
                       "A Shoutrrr telegram:// URL or an api.telegram.org URL is not accepted.");

        if (!NotificationConfigurationRules.TryParseChatId(chatId, out var parsedChatId))
            throw Fail($"{TelegramChatIdKey} must be a non-zero whole number, the numeric chat ID. " +
                       "A @username is not accepted.");

        return new(token, parsedChatId);
    }

    private static WebhookNotificationChannel? ReadWebhook(IConfiguration configuration)
    {
        var url = configuration[WebhookUrlKey];
        var authorization = configuration[WebhookAuthorizationHeaderKey];

        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(authorization))
            return null;

        if (string.IsNullOrWhiteSpace(url))
            throw Fail($"{WebhookUrlKey} is not set. It is required once {WebhookAuthorizationHeaderKey} is set.");

        if (!NotificationConfigurationRules.TryParseWebhookUrl(url, out var parsedUrl))
            throw Fail($"{WebhookUrlKey} must be an absolute HTTP or HTTPS URL with no user info or fragment.");

        if (string.IsNullOrWhiteSpace(authorization))
            authorization = null;
        else if (!NotificationConfigurationRules.IsValidHeaderValue(authorization))
            throw Fail($"{WebhookAuthorizationHeaderKey} must not contain line breaks or other control characters.");

        return new(parsedUrl!, authorization);
    }

    private static InvalidOperationException Fail(string message) =>
        new(Prefix + message);
}
