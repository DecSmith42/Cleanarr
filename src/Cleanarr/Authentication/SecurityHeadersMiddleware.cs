namespace Cleanarr.Authentication;

/// <summary>
///     Sets response headers from <c>OnStarting</c>, so they are the final values and stay idempotent when an error or
///     status page re-executes the pipeline. Only HTML is marked uncacheable: pages hold library data, while static
///     assets keep their own caching.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(static state =>
            {
                var response = (HttpResponse)state;
                var headers = response.Headers;

                headers.XFrameOptions = "DENY";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers.ContentSecurityPolicy = "frame-ancestors 'none'";

                if (response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
                    headers.CacheControl = "no-store";

                return Task.CompletedTask;
            },
            context.Response);

        return next(context);
    }
}
