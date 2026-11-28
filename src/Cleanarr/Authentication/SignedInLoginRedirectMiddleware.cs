namespace Cleanarr.Authentication;

/// <summary>
///     Sends a signed-in visitor who opens <c>/login</c> to the sanitized return URL with a path-relative
///     <c>Location</c>. The page cannot do this itself: <c>NavigationManager.NavigateTo</c> during static rendering
///     redirects to an absolute URI built from the scheme the app sees, which is <c>http</c> behind a TLS proxy.
///     Runs after authentication, which has already rejected an ended session.
/// </summary>
internal sealed class SignedInLoginRedirectMiddleware(RequestDelegate next)
{
    private static readonly PathString LoginPath = new("/login");

    public Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;

        if ((!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)) ||
            !IsLoginPath(request.Path) ||
            context.User.Identity?.IsAuthenticated != true)
            return next(context);

        var returnUrl = request.Query["returnUrl"];

        context.Response.Redirect(AccountEndpoints.SafeReturnUrl(returnUrl.Count > 0
            ? returnUrl[0]
            : null));

        return Task.CompletedTask;
    }

    // The page route matches "/login" and "/login/", case-insensitively, like PathString comparison.
    private static bool IsLoginPath(PathString path) =>
        path.Equals(LoginPath) || path.Equals(LoginPath.Add("/"));
}
