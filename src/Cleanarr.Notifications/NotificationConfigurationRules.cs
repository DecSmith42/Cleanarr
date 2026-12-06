namespace Cleanarr.Notifications;

/// <summary>
///     The value rules of design 10 section 8.2, shared by startup validation (which names the key) and the pinned
///     channel types (which refuse a value that skipped validation). None of them returns or formats the value.
/// </summary>
public static class NotificationConfigurationRules
{
    /// <summary>The longest bot token accepted (an assumed bound; Telegram states none).</summary>
    public const int MaximumBotTokenLength = 256;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan MinimumTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Below the host's default 30-second shutdown timeout, so a started send normally records its result.</summary>
    public static readonly TimeSpan MaximumTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    ///     1 to 256 characters, each an ASCII letter or digit, <c>:</c>, <c>_</c> or <c>-</c>, so the token can never
    ///     change the request path: no <c>/</c>, <c>?</c>, <c>#</c>, <c>%</c>, <c>.</c>, space or line break.
    /// </summary>
    public static bool IsValidBotToken(string? token) =>
        token is { Length: > 0 and <= MaximumBotTokenLength } &&
        token.All(static character => char.IsAsciiLetterOrDigit(character) || character is ':' or '_' or '-');

    /// <summary>
    ///     An optional leading <c>-</c> and 1 to 19 ASCII digits, a signed 64-bit integer that is not zero. No spaces,
    ///     <c>+</c> sign, decimal point, exponent or <c>@username</c>.
    /// </summary>
    public static bool TryParseChatId(string? value, out long chatId)
    {
        chatId = 0;

        if (string.IsNullOrEmpty(value))
            return false;

        var digits = value.StartsWith('-')
            ? value.AsSpan(1)
            : value.AsSpan();

        if (digits.Length is < 1 or > 19)
            return false;

        foreach (var character in digits)
            if (!char.IsAsciiDigit(character))
                return false;

        return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out chatId) &&
               chatId != 0;
    }

    /// <summary>An absolute HTTP or HTTPS URL with a host, no user info and no fragment. A path and a query are allowed.</summary>
    public static bool TryParseWebhookUrl(string? value, out Uri? url)
    {
        url = null;

        if (string.IsNullOrWhiteSpace(value) || ContainsLineBreakOrControl(value))
            return false;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(parsed.Host) ||
            !string.IsNullOrEmpty(parsed.UserInfo) ||
            !string.IsNullOrEmpty(parsed.Fragment) ||
            value.Contains('#'))
            return false;

        url = parsed;

        return true;
    }

    /// <summary>
    ///     An absolute HTTP or HTTPS URL with a host and no user info, query or fragment, normalized with a trailing
    ///     slash (section 7.3).
    /// </summary>
    public static bool TryParseLinkBaseUrl(string? value, out Uri? url)
    {
        url = null;

        if (string.IsNullOrWhiteSpace(value) || ContainsLineBreakOrControl(value))
            return false;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(parsed.Host) ||
            !string.IsNullOrEmpty(parsed.UserInfo) ||
            !string.IsNullOrEmpty(parsed.Query) ||
            !string.IsNullOrEmpty(parsed.Fragment) ||
            value.Contains('?') ||
            value.Contains('#'))
            return false;

        var builder = new UriBuilder(parsed);

        if (!builder.Path.EndsWith('/'))
            builder.Path += '/';

        url = builder.Uri;

        return true;
    }

    /// <summary>A header value with no carriage return, line feed or other control character.</summary>
    public static bool IsValidHeaderValue(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !ContainsLineBreakOrControl(value);

    /// <summary>A whole number of seconds from 1 to 20, or a <see cref="TimeSpan" /> in that range.</summary>
    public static bool TryParseTimeout(string? value, out TimeSpan timeout)
    {
        timeout = default;

        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();

        if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            timeout = TimeSpan.FromSeconds(seconds);
        else if (!TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out timeout))
            return false;

        return IsValidTimeout(timeout);
    }

    public static bool IsValidTimeout(TimeSpan timeout) =>
        timeout >= MinimumTimeout && timeout <= MaximumTimeout;

    private static bool ContainsLineBreakOrControl(string value) =>
        value.Any(char.IsControl);
}
