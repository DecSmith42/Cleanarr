using Microsoft.AspNetCore.HttpOverrides;

namespace Cleanarr.Authentication;

/// <summary>
///     Runs just before the framework's forwarded-headers middleware and removes <c>X-Forwarded-Proto</c> where that
///     middleware would wrongly apply it. On ASP.NET Core 11 it applies forwarded headers from a peer with no address,
///     such as a Unix socket or named pipe, even when the trust lists are set; that rule can go once ASP.NET Core 12 fixes
///     it. It also accepts any scheme, such as <c>ftp</c>, so a rightmost value other than <c>http</c> or <c>https</c> is
///     removed too.
/// </summary>
internal sealed class ForwardedProtoGuardMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Request.Headers;

        if (headers.TryGetValue(ForwardedHeadersDefaults.XForwardedProtoHeaderName, out var values) &&
            (context.Connection.RemoteIpAddress is null || !IsHttpOrHttps(Rightmost(values))))
            headers.Remove(ForwardedHeadersDefaults.XForwardedProtoHeaderName);

        return next(context);
    }

    // The framework reads every header line, split on commas, and with ForwardLimit 1 applies only the last entry.
    private static string Rightmost(Microsoft.Extensions.Primitives.StringValues values)
    {
        var last = values.Count == 0 ? null : values[^1];

        if (last is null)
            return "";

        var comma = last.LastIndexOf(',');

        return last[(comma + 1)..].Trim();
    }

    private static bool IsHttpOrHttps(string scheme) =>
        string.Equals(scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}
