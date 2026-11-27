using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Net.Http.Headers;

namespace Cleanarr.Authentication;

/// <summary>
///     Blocks cross-site use of the Blazor hub, including from another port on the same host name, which
///     <c>SameSite</c> does not cover. A present Origin must match the request's host. An unparsable Origin, such as
///     <c>null</c> from a sandboxed frame, is a mismatch. A WebSocket upgrade without one is refused, while other
///     requests without one pass because same-origin GETs do not send it and the session cookie still applies.
/// </summary>
internal sealed class HubOriginGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/_blazor") && !IsAllowed(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;

            if (context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
                statusCodePages.Enabled = false;

            return;
        }

        await next(context);
    }

    private static bool IsAllowed(HttpRequest request)
    {
        if (!request.Headers.TryGetValue(HeaderNames.Origin, out var origins))
            return !IsWebSocketUpgrade(request);

        return origins.Count == 1 &&
               Uri.TryCreate(origins[0], UriKind.Absolute, out var origin) &&
               (origin.Scheme == Uri.UriSchemeHttp || origin.Scheme == Uri.UriSchemeHttps) &&
               string.Equals(origin.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    // HttpContext.WebSockets.IsWebSocketRequest is always false this early in the pipeline.
    private static bool IsWebSocketUpgrade(HttpRequest request) =>
        HttpMethods.IsConnect(request.Method) ||
        request.Headers.Upgrade.Any(value => value?.Contains("websocket", StringComparison.OrdinalIgnoreCase) == true);
}
