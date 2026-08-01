using System.Text.RegularExpressions;

namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Removes anything credential-shaped from text that is about to be written to an artifact file.
///     The harness never captures request/response headers or cookies at all; this is the second line of
///     defence for URLs, console text, and page HTML, which can still embed a query-string API key.
/// </summary>
internal static partial class SecretRedactor
{
    /// <summary>The replacement written in place of any redacted value.</summary>
    public const string Placeholder = "[redacted]";

    private static readonly string[] SensitiveQueryKeys =
    [
        "apikey",
        "api_key",
        "api-key",
        "x-api-key",
        "key",
        "token",
        "access_token",
        "refresh_token",
        "auth",
        "authorization",
        "password",
        "pwd",
        "secret",
        "signature",
        "sig",
        "sessionid",
        "session",
        "x-plex-token",
        "plextoken",
        "__requestverificationtoken",
    ];

    /// <summary>Redacts sensitive query-string values and credential-shaped fragments in <paramref name="value" />.</summary>
    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var redacted = QueryParameterPattern()
            .Replace(value,
                match =>
                {
                    var key = match.Groups["key"].Value;

                    return IsSensitive(key)
                        ? $"{match.Groups["prefix"].Value}{key}={Placeholder}"
                        : match.Value;
                });

        redacted = BearerPattern()
            .Replace(redacted, $"Bearer {Placeholder}");

        redacted = BasicPattern()
            .Replace(redacted, $"Basic {Placeholder}");

        redacted = UserInfoPattern()
            .Replace(redacted, $"$1{Placeholder}@");

        return redacted;
    }

    /// <summary>Redacts a URL, keeping its scheme/host/path so failures stay diagnosable.</summary>
    public static string RedactUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return string.Empty;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return Redact(url);

        var builder = new UriBuilder(uri)
        {
            UserName = string.Empty,
            Password = string.Empty,
        };

        if (!string.IsNullOrEmpty(uri.Query))
            builder.Query = Redact(uri.Query)
                .TrimStart('?');

        return builder.Uri.ToString();
    }

    private static bool IsSensitive(string key) =>
        SensitiveQueryKeys.Contains(key
                .Trim()
                .ToLowerInvariant(),
            StringComparer.Ordinal);

    [GeneratedRegex(@"(?<prefix>[?&;]|\b)(?<key>[A-Za-z0-9_\-]{2,40})=(?<value>[^&\s""'<>]*)",
        RegexOptions.ExplicitCapture)]
    private static partial Regex QueryParameterPattern();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerPattern();

    [GeneratedRegex(@"Basic\s+[A-Za-z0-9+/]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BasicPattern();

    [GeneratedRegex(@"(\w+://)[^/\s:@]+:[^/\s@]+@")]
    private static partial Regex UserInfoPattern();
}
